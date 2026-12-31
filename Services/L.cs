using System.Globalization;

namespace FilesBackup.Services
{
    /// <summary>
    /// 画面・通知・結果の文言の翻訳（日本語 / English）。
    /// 文言は日本語をそのまま鍵にして、英語の対応表（Strings.*.cs）から引く。対応表に無ければ日本語のまま。
    ///  - L.T("保存しました")                       … 固定の文言
    ///  - L.F("{0:N0} 件をコピーしました", count)   … 値を埋め込む文言（string.Format の書式）
    /// 履歴に残す状態（"完了" "延期" など）は判定にも使うので日本語のまま保存し、表示するときに L.T で訳す。
    /// </summary>
    public static partial class L
    {
        public const string Auto = "auto";
        public const string Japanese = "ja";
        public const string English = "en";

        private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal);

        /// <summary>英語で表示するか</summary>
        public static bool IsEnglish { get; private set; }

        static L()
        {
            RegisterForm1(En);
            RegisterForm1Second(En);
            RegisterFeatures(En);
            RegisterServices(En);
            RegisterSchedules(En);
            RegisterCommon(En);
        }

        // 対応表（ファイルごとに分ける。同じ日本語が複数のファイルにあっても上書きするだけで問題ない）
        static partial void RegisterForm1(Dictionary<string, string> d);
        static partial void RegisterForm1Second(Dictionary<string, string> d);
        static partial void RegisterFeatures(Dictionary<string, string> d);
        static partial void RegisterServices(Dictionary<string, string> d);
        static partial void RegisterSchedules(Dictionary<string, string> d);
        static partial void RegisterCommon(Dictionary<string, string> d);

        /// <summary>言語を決める。setting は "auto"（Windows の表示言語に合わせる）・"ja"・"en"</summary>
        public static void Init(string? setting)
        {
            IsEnglish = setting switch
            {
                English => true,
                Japanese => false,
                _ => !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ja", StringComparison.OrdinalIgnoreCase),
            };
        }

        /// <summary>英語にするか日本語にするかを直接決める（テスト用）</summary>
        public static void Set(bool english) => IsEnglish = english;

        /// <summary>文言を訳す</summary>
        public static string T(string ja) =>
            IsEnglish && En.TryGetValue(ja, out var en) ? en : ja;

        /// <summary>値を埋め込む文言を訳す（書式は string.Format）</summary>
        public static string F(string jaFormat, params object?[] args)
        {
            string format = T(jaFormat);
            try { return string.Format(CultureInfo.CurrentCulture, format, args); }
            catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, jaFormat, args); }
        }

        /// <summary>対応表に英語がある文言の数（テスト用）</summary>
        public static int Count => En.Count;

        /// <summary>対応表の英語が、日本語と同じ数の埋め込み（{0} など）を持つか確かめる（テスト用）。食い違う日本語の一覧</summary>
        public static List<string> FindPlaceholderMismatches()
        {
            static int MaxIndex(string s)
            {
                int max = -1;
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(s, @"(?<!\{)\{(\d+)"))
                    max = Math.Max(max, int.Parse(m.Groups[1].Value));
                return max;
            }
            return En.Where(kv => MaxIndex(kv.Key) != MaxIndex(kv.Value)).Select(kv => kv.Key).ToList();
        }
    }
}
