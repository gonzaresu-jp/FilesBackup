using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace FilesBackup.Services
{
    /// <summary>
    /// 接続の最初から TLS で話す SMTP（ポート 465。RFC 8314 の Implicit TLS）で、テキストのメールを1通送る。
    /// .NET の SmtpClient は STARTTLS にしか対応していないため、通知メールに必要な範囲だけを実装している
    /// （認証は PLAIN / LOGIN、本文は UTF-8 のテキストだけ。添付や HTML には対応しない）。
    /// サーバーの証明書は、Windows の信頼済みルートとサーバー名で必ず検証する。
    /// </summary>
    internal sealed class ImplicitTlsSmtpClient
    {
        private const int MaxReplyLineBytes = 4096;
        private const int MaxReplyLines = 100;

        private readonly string _host;
        private readonly int _port;
        private readonly TimeSpan _timeout;
        private readonly X509ChainPolicy? _chainPolicy;

        private Stream _stream = Stream.Null;
        private readonly byte[] _buffer = new byte[4096];
        private int _bufferPos, _bufferLen;

        /// <summary>応答に含まれていたら伏せる認証情報（認証を始めるときに作る）</summary>
        private Regex? _secrets;

        /// <param name="timeout">接続から送信の完了までの制限時間</param>
        /// <param name="chainPolicy">証明書の検証に使う信頼の設定。null なら Windows の信頼済みルート（テストで専用のルートを使うため）</param>
        public ImplicitTlsSmtpClient(string host, int port, TimeSpan timeout, X509ChainPolicy? chainPolicy = null)
        {
            _host = host;
            _port = port;
            _timeout = timeout;
            _chainPolicy = chainPolicy;
        }

        /// <summary>メールを送る。credentials が null なら認証しない</summary>
        public void Send(MailMessage message, NetworkCredential? credentials)
        {
            // 画面のスレッドから呼ばれても待ち合わせで固まらないよう、スレッドプールで動かす
            Task.Run(() => SendAsync(message, credentials)).GetAwaiter().GetResult();
        }

        private async Task SendAsync(MailMessage message, NetworkCredential? credentials)
        {
            // 接続する前に組み立てて、送れないアドレスを先に見つける
            string from = AsciiAddress(message.From!);
            var recipients = message.To.Select(AsciiAddress).ToList();
            string data = BuildData(message);

            using var cts = new CancellationTokenSource(_timeout);
            var ct = cts.Token;
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(_host, _port, ct);
                using var tls = new SslStream(tcp.GetStream());
                await AuthenticateTlsAsync(tls, ct);
                _stream = tls;

                Expect(await ReadReplyAsync(ct), 220);
                var hello = await CommandAsync($"EHLO {AddressLiteral(tcp)}", ct);
                Expect(hello, 250);
                if (credentials != null)
                    await LoginAsync(hello, credentials, ct);

                Expect(await CommandAsync($"MAIL FROM:<{from}>", ct), 250);

                // 一部の宛先だけ拒否されたら、残りには送ってからエラーにする（SmtpClient と同じ）
                var rejected = new List<string>();
                foreach (var to in recipients)
                {
                    var reply = await CommandAsync($"RCPT TO:<{to}>", ct);
                    if (reply.Code is not (250 or 251)) rejected.Add($"{to} ({reply})");
                }
                if (rejected.Count < recipients.Count)
                {
                    Expect(await CommandAsync("DATA", ct), 354);
                    await WriteAsync(data + "\r\n.\r\n", ct);
                    Expect(await ReadReplyAsync(ct), 250);
                }

                await QuitAsync(ct);
                if (rejected.Count > 0)
                    throw new SmtpException(L.F("SMTP サーバーが宛先を拒否しました: {0}", string.Join(", ", rejected)));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                throw new TimeoutException(L.F("SMTP サーバー（{0}:{1}）が時間内に応答しませんでした。サーバー名とポートを確認してください", _host, _port));
            }
        }

        private async Task AuthenticateTlsAsync(SslStream tls, CancellationToken ct)
        {
            var options = new SslClientAuthenticationOptions { TargetHost = _host };
            if (_chainPolicy != null) options.CertificateChainPolicy = _chainPolicy;
            try
            {
                await tls.AuthenticateAsClientAsync(options, ct);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException)
            {
                // 画面には一番内側の例外のメッセージを出すので、内側の例外は付けずに文言へ含める
                throw new AuthenticationException(L.F("SMTP サーバー（{0}:{1}）と SSL/TLS で安全に接続できませんでした。サーバー名・ポートと、サーバーの証明書を確認してください: {2}",
                    _host, _port, ex.GetBaseException().Message));
            }
        }

        // ---- 認証 ----

        private async Task LoginAsync(Reply hello, NetworkCredential credentials, CancellationToken ct)
        {
            static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

            var methods = hello.Lines
                .Where(l => l.StartsWith("AUTH ", StringComparison.OrdinalIgnoreCase) || l.StartsWith("AUTH=", StringComparison.OrdinalIgnoreCase))
                .SelectMany(l => l[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            string user = B64(credentials.UserName), password = B64(credentials.Password);
            string plain = B64($"\0{credentials.UserName}\0{credentials.Password}");

            // 送った内容をそのまま返すサーバーがあっても、画面やログに出さない。これ以降のすべての応答に効く
            _secrets = SecretPattern(plain, password, user, credentials.Password);

            Reply reply;
            if (methods.Contains("PLAIN"))
            {
                reply = await CommandAsync($"AUTH PLAIN {plain}", ct);
            }
            else if (methods.Contains("LOGIN"))
            {
                reply = await CommandAsync("AUTH LOGIN", ct);
                if (reply.Code == 334) reply = await CommandAsync(user, ct);
                if (reply.Code == 334) reply = await CommandAsync(password, ct);
            }
            else
            {
                throw new SmtpException(L.T("SMTP サーバーが、対応している認証方式（PLAIN・LOGIN）を受け付けていません"));
            }

            if (reply.Code != 235)
                throw new SmtpException(L.F("SMTP サーバーの認証に失敗しました。ユーザー名とパスワードを確認してください: {0}", reply));
        }

        /// <summary>伏せる文字列のどれかに一致する式。大文字小文字の違いと、Base64 の末尾の = の有無は区別しない</summary>
        private static Regex? SecretPattern(params string[] secrets)
        {
            // 短いものが長いものの一部に先に一致して残りが見えないよう、長い順に並べる
            var parts = secrets.SelectMany(s => new[] { s, s.TrimEnd('=') })
                .Where(s => s.Length > 0).Distinct().OrderByDescending(s => s.Length).Select(Regex.Escape).ToList();
            return parts.Count == 0 ? null : new Regex(string.Join("|", parts), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        // ---- コマンドと応答 ----

        private sealed record Reply(int Code, IReadOnlyList<string> Lines)
        {
            public override string ToString()
            {
                string text = string.Concat(string.Join(" ", Lines).Select(c => char.IsControl(c) ? ' ' : c));
                return $"{Code} {(text.Length <= 500 ? text : text[..500] + "…")}";
            }
        }

        private static void Expect(Reply reply, int code)
        {
            if (reply.Code != code)
                throw new SmtpException(L.F("SMTP サーバーがエラーを返しました: {0}", reply));
        }

        private async Task<Reply> CommandAsync(string command, CancellationToken ct)
        {
            // 改行が混ざると別のコマンドとして解釈される。アドレスは検証済みだが、念のためここでも止める
            if (command.AsSpan().IndexOfAny('\r', '\n') >= 0)
                throw new InvalidOperationException("SMTP command contains a line break");
            await WriteAsync(command + "\r\n", ct);
            return await ReadReplyAsync(ct);
        }

        private async Task WriteAsync(string text, CancellationToken ct)
        {
            await _stream.WriteAsync(Encoding.ASCII.GetBytes(text), ct);
            await _stream.FlushAsync(ct);
        }

        /// <summary>応答を読む（"250-..." が続き、"250 ..." で終わる）</summary>
        private async Task<Reply> ReadReplyAsync(CancellationToken ct)
        {
            var lines = new List<string>();
            while (lines.Count < MaxReplyLines)
            {
                string line = await ReadLineAsync(ct);
                if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int code) ||
                    (line.Length > 3 && line[3] is not (' ' or '-')))
                    break;
                // 読んだ時点で伏せる（後で長さを切り詰めるときに、認証情報の途中までが残らないように）
                string text = line.Length > 4 ? line[4..] : "";
                lines.Add(_secrets?.Replace(text, "***") ?? text);
                if (line.Length == 3 || line[3] == ' ')
                    return new Reply(code, lines);
            }
            throw InvalidReply();
        }

        private async Task<string> ReadLineAsync(CancellationToken ct)
        {
            var line = new List<byte>();
            while (line.Count < MaxReplyLineBytes)
            {
                if (_bufferPos == _bufferLen)
                {
                    _bufferPos = 0;
                    _bufferLen = await _stream.ReadAsync(_buffer, ct);
                    if (_bufferLen == 0)
                        throw new IOException(L.T("SMTP サーバーが接続を切りました"));
                }
                byte b = _buffer[_bufferPos++];
                if (b == '\n')
                    return Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r');
                line.Add(b);
            }
            throw InvalidReply();
        }

        private static SmtpException InvalidReply() => new(L.T("SMTP サーバーの応答を解釈できませんでした"));

        /// <summary>接続を終える。メールは受け付けられた後なので、ここでの失敗は送信の失敗にしない（同じメールを再送しないように）</summary>
        private async Task QuitAsync(CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            try { await CommandAsync("QUIT", cts.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SmtpException) { }
        }

        /// <summary>EHLO で名乗る名前。PC 名は使えない文字を含むことがあるので、接続元の IP アドレスにする</summary>
        private static string AddressLiteral(TcpClient tcp)
        {
            var ip = ((IPEndPoint)tcp.Client.LocalEndPoint!).Address;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily == AddressFamily.InterNetwork) return $"[{ip}]";
            return $"[IPv6:{new IPAddress(ip.GetAddressBytes())}]";   // スコープ ID（%12 など）を除く
        }

        // ---- メールの組み立て ----

        /// <summary>SMTP で送れる形のアドレス。日本語のドメインは Punycode にする。@ より前が ASCII 以外なら送れない</summary>
        private static string AsciiAddress(MailAddress address)
        {
            string host = address.Host;
            try { if (!Ascii.IsValid(host)) host = new IdnMapping().GetAscii(host); }
            catch (ArgumentException) { }
            string result = $"{address.User}@{host}";
            if (!Ascii.IsValid(result))
                throw new InvalidOperationException(L.F("英数字以外の文字を含むメールアドレスには対応していません: {0}", address.Address));
            return result;
        }

        internal static string BuildData(MailMessage message)
        {
            var sb = new StringBuilder();
            void Header(string name, string value) => sb.Append(name).Append(": ").Append(value).Append("\r\n");

            var now = DateTimeOffset.Now;
            string zone = now.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "");
            Header("From", HeaderAddress(message.From!));
            Header("To", string.Join(",\r\n ", message.To.Select(HeaderAddress)));
            Header("Subject", EncodedWords(message.Subject));
            Header("Date", now.ToString("ddd, dd MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + zone);
            Header("Message-ID", $"<{Guid.NewGuid():N}@{AsciiAddress(message.From!).Split('@')[^1]}>");
            Header("MIME-Version", "1.0");
            Header("Content-Type", "text/plain; charset=utf-8");
            Header("Content-Transfer-Encoding", "base64");
            sb.Append("\r\n");

            // Base64 にすると、行の長さの上限と行頭のピリオド（本文の終わりの印）を気にしなくてよい
            string body = message.Body.ReplaceLineEndings("\r\n");
            sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(body), Base64FormattingOptions.InsertLineBreaks));
            return sb.ToString();
        }

        private static string HeaderAddress(MailAddress address)
        {
            string ascii = AsciiAddress(address);
            return string.IsNullOrEmpty(address.DisplayName) ? ascii : $"{EncodedWords(address.DisplayName)}\r\n <{ascii}>";
        }

        /// <summary>ヘッダーの文字列を RFC 2047 の形にする。文字の途中で切らず、1行が 76 文字に収まるように分ける</summary>
        private static string EncodedWords(string text)
        {
            const int maxBytes = 39;
            var words = new List<string>();
            var chunk = new List<byte>();
            void Flush()
            {
                if (chunk.Count == 0) return;
                words.Add($"=?utf-8?B?{Convert.ToBase64String(chunk.ToArray())}?=");
                chunk.Clear();
            }
            foreach (var rune in text.EnumerateRunes())
            {
                if (chunk.Count + rune.Utf8SequenceLength > maxBytes) Flush();
                chunk.AddRange(Encoding.UTF8.GetBytes(rune.ToString()));
            }
            Flush();
            return string.Join("\r\n ", words);
        }
    }
}
