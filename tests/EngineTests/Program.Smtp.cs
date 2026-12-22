using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilesBackup.Models;
using FilesBackup.Services;
using SmtpSecurity = FilesBackup.Services.AlertService.SmtpSecurity;

namespace EngineTests;

// SMTP の確認は、この PC の中（127.0.0.1）の偽のサーバーだけを相手にする
internal static partial class Program
{
    private const string SmtpTestPassword = "p@ss-ワード-123";

    private static void SmtpImplicitTls()
    {
        // ---- 方式の判定 ----
        static SmtpSecurity? Mode(int port, bool ssl)
        {
            try { return AlertService.ResolveSecurity(new AlertConfig { SmtpPort = port, SmtpUseSsl = ssl }); }
            catch (InvalidOperationException) { return null; }
        }
        Check(Mode(465, true) == SmtpSecurity.ImplicitTls, "ポート 465 は最初から TLS で接続する");
        Check(Mode(587, true) == SmtpSecurity.StartTls && Mode(25, true) == SmtpSecurity.StartTls && Mode(2525, true) == SmtpSecurity.StartTls, "465 以外で暗号化するなら STARTTLS");
        Check(Mode(587, false) == SmtpSecurity.None && Mode(25, false) == SmtpSecurity.None, "465 以外で暗号化がオフなら平文（従来どおり）");
        Check(Mode(465, false) == null && Mode(0, true) == null && Mode(65536, true) == null, "ポート 465 で暗号化オフ・範囲外のポートはエラー");

        using var cert = SmtpTestCertificate("127.0.0.1");
        using var otherCert = SmtpTestCertificate("192.0.2.1");

        AlertConfig C(FakeSmtpServer s, Action<AlertConfig>? edit = null)
        {
            var c = new AlertConfig
            {
                SmtpHost = "127.0.0.1", SmtpPort = s.Port, SmtpUser = "user@example.com",
                SmtpPasswordProtected = Secrets.Protect(SmtpTestPassword),
                MailFrom = "from@example.com", MailTo = "to@example.com",
            };
            edit?.Invoke(c);
            return c;
        }
        static X509ChainPolicy Trust(X509Certificate2 root)
        {
            var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
            policy.CustomTrustStore.Add(root);
            return policy;
        }
        static Exception? Try(Action action)
        {
            try { action(); return null; }
            catch (Exception ex) { return ex; }
        }
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        static string HeaderOf(string data) => data[..data.IndexOf("\r\n\r\n", StringComparison.Ordinal)];
        static string BodyOf(string data) =>
            Encoding.UTF8.GetString(Convert.FromBase64String(data[data.IndexOf("\r\n\r\n", StringComparison.Ordinal)..]));
        static string DecodeWords(string header) => string.Concat(
            System.Text.RegularExpressions.Regex.Matches(header, @"=\?utf-8\?B\?([^?]*)\?=", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                .Select(m => Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value))));

        // ---- 最初から TLS：送信の成功 ----
        string subject = "[FilesBackup] " + string.Concat(Enumerable.Repeat("バックアップ失敗😀", 8));
        string body = "1行目\n.\n.ピリオドで始まる行\n" + new string('長', 500);
        using (var s = new FakeSmtpServer(cert, "SIZE 1000", "AUTH LOGIN PLAIN"))
        {
            var ex = Try(() => AlertService.SendEmail(C(s, c => c.MailTo = "a@example.com; 受信 <b@例え.jp>"), subject, body, SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex == null && s.Tls, "最初から TLS で接続して送れる" + (ex == null ? "" : $"（{ex.Message}）"));
            Check(s.Commands.FirstOrDefault() == "EHLO [127.0.0.1]" && !s.Commands.Contains("STARTTLS"), "TLS の中で EHLO から始め、STARTTLS は使わない");
            Check(s.Commands.Contains("AUTH PLAIN " + B64($"\0user@example.com\0{SmtpTestPassword}")), "AUTH PLAIN で認証する");
            Check(s.Commands.Contains("MAIL FROM:<from@example.com>") && s.Commands.Contains("RCPT TO:<a@example.com>") &&
                  s.Commands.Contains("RCPT TO:<b@xn--r8jz45g.jp>") && s.Commands[^1] == "QUIT", "送信元と、すべての宛先（日本語ドメインは Punycode）を伝える");
            string header = HeaderOf(s.Data);
            string subjectHeader = header[header.IndexOf("Subject:", StringComparison.Ordinal)..header.IndexOf("Date:", StringComparison.Ordinal)];
            Check(DecodeWords(subjectHeader) == subject && BodyOf(s.Data) == body.ReplaceLineEndings("\r\n"), "件名と本文（日本語・絵文字・ピリオドの行）が元どおり読める");
            Check(s.Data.Split("\r\n").All(l => l.Length <= 78) && s.Data.All(char.IsAscii), "行の長さと文字が SMTP の制限に収まる");
            Check(header.Contains("\r\nMessage-ID: <") && header.Contains("From: from@example.com\r\n") &&
                  DateTimeOffset.TryParse(header.Split("\r\nDate: ")[1].Split("\r\n")[0], System.Globalization.CultureInfo.InvariantCulture, out var date) &&
                  (DateTimeOffset.Now - date).Duration() < TimeSpan.FromMinutes(5), "必要なヘッダー（From・Date・Message-ID）がある");
        }
        using (var s = new FakeSmtpServer(cert, "AUTH LOGIN"))
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            int i = s.Commands.IndexOf("AUTH LOGIN");
            Check(ex == null && i >= 0 && s.Commands[i + 1] == B64("user@example.com") && s.Commands[i + 2] == B64(SmtpTestPassword), "PLAIN が使えなければ AUTH LOGIN で認証する");
        }
        using (var s = new FakeSmtpServer(cert))
        {
            var ex = Try(() => AlertService.SendEmail(C(s, c => c.SmtpUser = ""), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex == null && !s.Commands.Any(c => c.StartsWith("AUTH")) && s.Data != "", "ユーザー名が空なら認証せずに送る");
        }

        // ---- 証明書の検証 ----
        using (var s = new FakeSmtpServer(cert, "AUTH PLAIN"))
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls));
            s.Finish();
            Check(ex is AuthenticationException && ex.GetBaseException().Message.Contains("証明書") && s.Commands.Count == 0, "信頼されていない証明書のサーバーには、認証情報もメールも送らない");
        }
        using (var s = new FakeSmtpServer(otherCert, "AUTH PLAIN"))
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(otherCert)));
            s.Finish();
            Check(ex is AuthenticationException && s.Commands.Count == 0, "証明書の名前がサーバー名と違えば接続しない");
        }
        using (var s = new FakeSmtpServer(null, "AUTH PLAIN"))
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex is AuthenticationException && !s.Commands.Any(c => c.StartsWith("AUTH") || c.StartsWith("MAIL")), "TLS に対応していないポートなら、平文に切り替えずエラーにする");
        }

        // ---- サーバーのエラー ----
        using (var s = new FakeSmtpServer(cert, "AUTH PLAIN") { Respond = c => c.StartsWith("AUTH") ? $"535 5.7.8 bad login {c} {SmtpTestPassword}" : null })
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            string text = ex?.ToString() ?? "";
            Check(text.Contains("認証に失敗") && text.Contains("535 5.7.8"), "認証の失敗は、サーバーの応答とともに分かるエラーにする");
            Check(ex != null && !text.Contains(SmtpTestPassword) && !text.Contains(B64($"\0user@example.com\0{SmtpTestPassword}")), "サーバーが送り返してきても、エラーに認証情報を含めない");
            Check(!s.Commands.Any(c => c.StartsWith("MAIL")), "認証に失敗したらメールを送らない");
        }
        // 認証情報が返ってくる形：平文・PLAIN の Base64・LOGIN の Base64（ユーザー名とパスワード）・末尾の = なし・小文字
        string[] secrets =
        {
            SmtpTestPassword, B64($"\0user@example.com\0{SmtpTestPassword}"), B64("user@example.com"), B64(SmtpTestPassword),
        };
        string echo = string.Join(" ", secrets.Concat(secrets.Select(x => x.TrimEnd('='))).Concat(secrets.Select(x => x.ToLowerInvariant())));
        // 途中まで残っていないかも見るため、先頭の 6 文字で確かめる
        bool Leaks(string text) => secrets.Any(x => text.Contains(x[..6], StringComparison.OrdinalIgnoreCase));
        foreach (var (stage, prefix, method) in new[]
        {
            ("AUTH PLAIN", "AUTH", "PLAIN"), ("AUTH LOGIN のパスワード", B64(SmtpTestPassword), "LOGIN"),
            ("MAIL FROM", "MAIL", "PLAIN"), ("RCPT TO", "RCPT", "LOGIN"), ("DATA", "DATA", "PLAIN"), ("本文の後", ".", "LOGIN"),
        })
        {
            using var s = new FakeSmtpServer(cert, "AUTH " + method) { Respond = c => c.StartsWith(prefix) ? $"550-first {echo}\r\n550 rejected {echo}" : null };
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex?.Message.Contains("550 first ***") == true && ex.Message.Contains("rejected ***") && !Leaks(ex.ToString()), $"{stage} への応答に認証情報が含まれても、すべての形を伏せる");
        }
        foreach (var prefix in new[] { "AUTH", "MAIL", "RCPT" })
        {
            // 切り詰める 500 文字目を、それぞれの認証情報の途中にする
            bool safe = true;
            foreach (var secret in secrets)
            {
                using var s = new FakeSmtpServer(cert, "AUTH PLAIN") { Respond = c => c.StartsWith(prefix) ? $"550 {new string('.', 492)}{secret} end" : null };
                var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
                s.Finish();
                safe &= ex?.Message.Contains("..***") == true && !Leaks(ex.ToString());
            }
            Check(safe, $"{prefix} への応答で、認証情報が 500 文字の切り詰めをまたいでも途中まで残らない");
        }
        using (var s = new FakeSmtpServer(cert, "AUTH XOAUTH2"))
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex?.Message.Contains("認証方式") == true && !s.Commands.Any(c => c.StartsWith("AUTH")), "対応する認証方式がなければ、分かるエラーにする");
        }
        using (var s = new FakeSmtpServer(cert) { Respond = c => c == "RCPT TO:<bad@example.com>" ? "550 no such user" : null })
        {
            var ex = Try(() => AlertService.SendEmail(C(s, c => { c.SmtpUser = ""; c.MailTo = "bad@example.com, ok@example.com"; }), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex?.Message.Contains("bad@example.com") == true && !ex.Message.Contains("ok@example.com") && s.Data != "", "一部の宛先が拒否されたら、残りには送り、拒否された宛先を知らせる");
        }
        using (var s = new FakeSmtpServer(cert) { Respond = c => c.StartsWith("RCPT") ? "550 no such user" : null })
        {
            var ex = Try(() => AlertService.SendEmail(C(s, c => c.SmtpUser = ""), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex != null && !s.Commands.Contains("DATA"), "すべての宛先が拒否されたら、本文を送らずエラーにする");
        }
        using (var s = new FakeSmtpServer(cert) { Respond = c => c == "." ? "554 rejected" : null })
        {
            var ex = Try(() => AlertService.SendEmail(C(s, c => c.SmtpUser = ""), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex?.Message.Contains("554 rejected") == true, "本文を送った後の拒否も、送信の失敗にする");
        }
        using (var s = new FakeSmtpServer(cert) { Respond = c => c == "QUIT" ? "" : null })
        {
            var ex = Try(() => AlertService.SendEmail(C(s, c => c.SmtpUser = ""), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert)));
            s.Finish();
            Check(ex == null && s.Data != "", "受け付けられた後に切断されても、送信の失敗にしない（再送で重複させない）");
        }
        using (var s = new FakeSmtpServer(cert) { Silent = true })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b", SmtpSecurity.ImplicitTls, Trust(cert), TimeSpan.FromSeconds(1)));
            Check(ex is TimeoutException && watch.Elapsed < TimeSpan.FromSeconds(10), "サーバーが応答しなければ、制限時間でエラーにする");
        }

        // ---- 従来の経路（SmtpClient）の回帰 ----
        using (var s = new FakeSmtpServer(null))
        {
            var ex = Try(() => AlertService.SendEmail(C(s, c => { c.SmtpUser = ""; c.SmtpUseSsl = false; }), "s", "本文"));
            s.Finish();
            Check(ex == null && !s.Tls && !s.Commands.Contains("STARTTLS") && BodyOf(s.Data).TrimEnd() == "本文", "暗号化がオフなら、従来どおり平文で送る");
        }
        using (var s = new FakeSmtpServer(null, "STARTTLS", "AUTH LOGIN") { StartTlsCertificate = cert })
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b"));
            s.Finish();
            Check(ex != null && s.Commands.Contains("STARTTLS") && !s.Commands.Any(c => c.StartsWith("AUTH") || c.StartsWith("MAIL")),
                "465 以外では STARTTLS を使い、信頼されていない証明書なら認証情報を送らない");
        }
        using (var s = new FakeSmtpServer(null, "AUTH LOGIN"))
        {
            var ex = Try(() => AlertService.SendEmail(C(s), "s", "b"));
            s.Finish();
            Check(ex != null && !s.Commands.Any(c => c.StartsWith("AUTH") || c.StartsWith("MAIL")), "サーバーが STARTTLS に対応していなければ、平文で送らずエラーにする");
        }

        // ---- 文言 ----
        try
        {
            L.Set(english: true);
            var ex = Try(() => AlertService.ResolveSecurity(new AlertConfig { SmtpPort = 465, SmtpUseSsl = false }));
            Check(ex?.Message.StartsWith("Port 465") == true, "組み合わせの誤りは英語でも表示する");
        }
        finally { L.Set(english: false); }
    }

    private static X509Certificate2 SmtpTestCertificate(string ip)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FilesBackup SMTP test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Parse(ip));
        request.CertificateExtensions.Add(names.Build());
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows の TLS サーバーは、メモリ上だけの鍵を使えないので読み込み直す（証明書ストアには入れない）
        return new X509Certificate2(created.Export(X509ContentType.Pfx));
    }

    /// <summary>1回の接続だけを受け付ける、テスト用の SMTP サーバー</summary>
    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2? _certificate;
        private readonly string[] _capabilities;
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(30));
        private readonly Task _task;

        /// <summary>STARTTLS を受けたときに使う証明書</summary>
        public X509Certificate2? StartTlsCertificate { get; init; }
        /// <summary>コマンド（本文の終わりは "."）への応答を差し替える。null なら既定の応答、空なら応答せずに切断</summary>
        public Func<string, string?>? Respond { get; init; }
        /// <summary>接続だけ受けて、何も応答しない</summary>
        public bool Silent { get; init; }

        public int Port { get; }
        public bool Tls { get; private set; }
        public List<string> Commands { get; } = new();
        public string Data { get; private set; } = "";

        /// <param name="certificate">最初から TLS で話すときの証明書。null なら平文</param>
        public FakeSmtpServer(X509Certificate2? certificate, params string[] capabilities)
        {
            _certificate = certificate;
            _capabilities = capabilities;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _task = Task.Run(RunAsync);
        }

        /// <summary>接続の処理が終わるのを待つ（この後で記録を確かめる）</summary>
        public void Finish()
        {
            if (!_task.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("偽の SMTP サーバーが終わりません");
        }

        private async Task RunAsync()
        {
            var ct = _stop.Token;
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(ct);
                Stream stream = client.GetStream();
                if (Silent) { await Task.Delay(Timeout.Infinite, ct); return; }
                if (_certificate != null) stream = await UpgradeAsync(stream, _certificate, ct);
                var reader = new StreamReader(stream, Encoding.UTF8);

                async Task<bool> Reply(string command, string normal)
                {
                    string text = Respond?.Invoke(command) ?? normal;
                    if (text == "") return false;
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n"), ct);
                    return true;
                }

                await Reply("", "220 fake ESMTP");
                int loginSteps = 0;
                while (await reader.ReadLineAsync(ct) is { } line)
                {
                    Commands.Add(line);
                    string normal = "250 OK";
                    if (loginSteps > 0) normal = --loginSteps == 0 ? "235 OK" : "334 UGFzc3dvcmQ6";
                    else if (line.StartsWith("EHLO"))
                    {
                        var lines = _capabilities.Prepend("fake").ToArray();
                        normal = string.Join("\r\n", lines.Select((l, i) => $"250{(i == lines.Length - 1 ? ' ' : '-')}{l}"));
                    }
                    else if (line == "AUTH LOGIN") { loginSteps = 2; normal = "334 VXNlcm5hbWU6"; }
                    else if (line.StartsWith("AUTH LOGIN ")) { loginSteps = 1; normal = "334 UGFzc3dvcmQ6"; }
                    else if (line.StartsWith("AUTH PLAIN ")) normal = "235 OK";
                    else if (line == "DATA") normal = "354 go";
                    else if (line == "QUIT") normal = "221 bye";
                    else if (line == "STARTTLS") normal = "220 ready";

                    if (!await Reply(line, normal)) return;
                    if (line == "QUIT") return;
                    if (line == "STARTTLS")
                    {
                        stream = await UpgradeAsync(stream, StartTlsCertificate!, ct);
                        reader = new StreamReader(stream, Encoding.UTF8);
                    }
                    if (line == "DATA")
                    {
                        var data = new StringBuilder();
                        while (await reader.ReadLineAsync(ct) is { } dataLine && dataLine != ".")
                            data.Append(dataLine).Append("\r\n");
                        Data = data.ToString();
                        if (!await Reply(".", "250 accepted")) return;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException or SocketException)
            {
                // クライアントが接続をやめた（証明書を拒否したときなど）
            }
        }

        private async Task<Stream> UpgradeAsync(Stream stream, X509Certificate2 certificate, CancellationToken ct)
        {
            var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, ct);
            Tls = true;
            return tls;
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try { _task.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            _stop.Dispose();
        }
    }
}
