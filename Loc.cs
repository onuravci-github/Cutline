using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Markup;

namespace VideoEditor;

/// EN/TR texts: Localization\Strings.{en,tr}.txt (embedded resources, one key=value per line, \n = new line, # = comment).
public static class Loc
{
    static Dictionary<string, string> _cur = new(), _en = new();
    public static string Lang { get; private set; } = "en";
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public static bool IsTr => Lang == "tr";

    static Loc() => Init(null);

    /// lang: "en", "tr", or empty/null = by the Windows language (tr if Turkish, otherwise en). CREAPS_LANG overrides it.
    public static void Init(string lang)
    {
        if (string.IsNullOrWhiteSpace(lang) || lang == "auto")
            lang = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "tr" || CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? "tr" : "en";
        var env = Environment.GetEnvironmentVariable("CREAPS_LANG");
        if (env is "en" or "tr") lang = env;
        Lang = lang == "tr" ? "tr" : "en";
        Culture = CultureInfo.GetCultureInfo(Lang == "tr" ? "tr-TR" : "en-US");
        _en = Load("en");
        _cur = Lang == "en" ? _en : Load(Lang);
    }

    static Dictionary<string, string> Load(string lang)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Strings." + lang + ".txt");
            if (s == null) return d;
            using var r = new StreamReader(s, Encoding.UTF8);
            string line;
            while ((line = r.ReadLine()) != null)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                d[line[..i].Trim()] = line[(i + 1)..].Replace("\\n", "\n").Replace("\\t", "\t");
            }
        }
        catch { }
#if MAC
        // shortcuts in the texts: "Ctrl+Z" → "⌘Z", "Alt+click" → "⌥+click"
        foreach (var k in d.Keys.ToList())
        {
            var v = d[k];
            if (v.Contains("Ctrl") || v.Contains("Alt") || v.Contains("Shift"))
                d[k] = System.Text.RegularExpressions.Regex.Replace(v, @"\b(Ctrl|Alt(?=\s*\+|:| basılı| is held)|Shift)\b(\+(?=(Shift\+)?[A-Z0-9←→]\b?))?", m => m.Groups[1].Value switch { "Ctrl" => "⌘", "Alt" => "⌥", _ => "⇧" });
            if (v.Contains("Delete"))   // the key, not the verb
                d[k] = System.Text.RegularExpressions.Regex.Replace(d[k], lang == "tr" ? @"\bDelete\b" : @"(?<=\(|press |with )Delete\b|Delete(?=: )", "⌫");
        }
        if (!lang.StartsWith("mac.")) foreach (var (k, v) in Load("mac." + lang)) d[k] = v;   // Mac\Strings.mac.<lang>.txt on top
#endif
        return d;
    }

    /// Text; falls back to English, then to the key itself
    public static string T(string key) =>
        key != null && (_cur.TryGetValue(key, out var v) || _en.TryGetValue(key, out v)) ? v : key;

    /// Formatted text: {0}, {1}… (numbers use the selected culture)
    public static string F(string key, params object[] args)
    {
        try { return string.Format(Culture, T(key), args); } catch { return T(key); }
    }

    public static bool Has(string key) => key != null && (_cur.ContainsKey(key) || _en.ContainsKey(key));

    /// Upper/lower case with the selected culture (Turkish dotted/dotless i)
    public static string Upper(string s) => s?.ToUpper(Culture);
    public static string Lower(string s) => s?.ToLower(Culture);
}

/// XAML: Text="{l:T menu.file}"
#if !MAC
[MarkupExtensionReturnType(typeof(string))]
#endif
public sealed class TExtension : MarkupExtension
{
    public string Key { get; set; }
    public TExtension() { }
    public TExtension(string key) => Key = key;
    public override object ProvideValue(IServiceProvider sp) => Loc.T(Key);
}
