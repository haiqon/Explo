// Explo, MIT License. See LICENSE.
// Translations of Explo's own interface. The English text in the code is the key; each language is a JSON
// catalog (Lang/<code>.json, embedded) mapping that text to its translation. A missing entry shows English.
//
//   L.T("Rescan")                                  plain text
//   L.F("Moved {0} to {1}", what, where)           text with placeholders ({0}, {1:N0}... as string.Format)
//   L.P(n, "{0:N0} item|{0:N0} items")             counted text: English gives one|other; a catalog gives the
//                                                  forms its language needs (PluralForms), separated by |
//
// Only plain string literals go into T, F and P, so scripts/l10n_keys.py can list every key.
using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Explo.Core;

public static class L
{
    /// <summary>A language Explo is translated into: its code, its name in itself, and in English.</summary>
    public sealed record Language(string Code, string Native, string English);

    /// <summary>Every interface language, English first. Codes are BCP 47 tags.</summary>
    public static IReadOnlyList<Language> Languages { get; } = new Language[]
    {
        new("en", "English", "English"),
        new("ru", "Русский", "Russian"),
        new("uk", "Українська", "Ukrainian"),
        new("be", "Беларуская", "Belarusian"),
        new("kk", "Қазақ тілі", "Kazakh"),
        new("de", "Deutsch", "German"),
        new("fr", "Français", "French"),
        new("es", "Español", "Spanish"),
        new("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
        new("it", "Italiano", "Italian"),
        new("nl", "Nederlands", "Dutch"),
        new("pl", "Polski", "Polish"),
        new("cs", "Čeština", "Czech"),
        new("sv", "Svenska", "Swedish"),
        new("fi", "Suomi", "Finnish"),
        new("tr", "Türkçe", "Turkish"),
        new("ja", "日本語", "Japanese"),
        new("zh-Hans", "简体中文", "Chinese (Simplified)"),
        new("zh-Hant", "繁體中文", "Chinese (Traditional)"),
        new("ko", "한국어", "Korean"),
        new("vi", "Tiếng Việt", "Vietnamese"),
        new("id", "Bahasa Indonesia", "Indonesian"),
    };

    static FrozenDictionary<string, string> table = FrozenDictionary<string, string>.Empty;

    /// <summary>The language in use (a code from <see cref="Languages"/>).</summary>
    public static string Current { get; private set; } = "en";
    /// <summary>The language in use as BCP 47 tags, for picking fallback fonts (Japanese and Chinese glyphs differ).</summary>
    public static string[] Bcp47 { get; private set; } = { "en" };
    /// <summary>Raised after the language changes (cached text should be dropped).</summary>
    public static event Action? Changed;
    /// <summary>Bumped on every change: code that caches translated text compares it.</summary>
    public static int Version { get; private set; }

    /// <summary>Switches the interface language. Empty or unknown: the system's language when Explo has it, else English.</summary>
    public static void Use(string? code)
    {
        string c = Resolve(string.IsNullOrWhiteSpace(code) ? CultureInfo.CurrentUICulture.Name : code);
        if (c == Current && Version > 0) return;
        table = c == "en" ? FrozenDictionary<string, string>.Empty : Load(c);
        Current = c;
        Bcp47 = new[] { c };
        Version++;
        Changed?.Invoke();
    }

    /// <summary>The supported code for a culture name ("ru-RU" → "ru", "zh-TW" → "zh-Hant"), or "en".</summary>
    public static string Resolve(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "en";
        foreach (var l in Languages) if (l.Code.Equals(name, StringComparison.OrdinalIgnoreCase)) return l.Code;
        string n = name.ToLowerInvariant();
        if (n.StartsWith("zh")) return n.Contains("hant") || n.EndsWith("-tw") || n.EndsWith("-hk") || n.EndsWith("-mo") ? "zh-Hant" : "zh-Hans";
        if (n.StartsWith("pt")) return "pt-BR";
        string two = n.Split('-', '_')[0];
        foreach (var l in Languages) if (l.Code.Equals(two, StringComparison.OrdinalIgnoreCase)) return l.Code;
        return "en";
    }

    /// <summary>The catalog of a language, read from the embedded Lang/&lt;code&gt;.json (empty if there is none).</summary>
    public static FrozenDictionary<string, string> Load(string code)
    {
        using var s = typeof(L).Assembly.GetManifestResourceStream($"Explo.Lang.{code}.json");
        if (s == null) return FrozenDictionary<string, string>.Empty;
        var d = JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
        return d.Where(kv => !string.IsNullOrEmpty(kv.Value)).ToFrozenDictionary(kv => kv.Key, kv => kv.Value);
    }

    /// <summary>Codes of the languages that have a catalog embedded (tests).</summary>
    public static IEnumerable<string> Catalogs() =>
        typeof(L).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("Explo.Lang.") && n.EndsWith(".json"))
            .Select(n => n["Explo.Lang.".Length..^".json".Length]);

    /// <summary>The translation of <paramref name="english"/>, or the English itself.</summary>
    public static string T(string english) => table.TryGetValue(english, out var t) ? t : english;

    /// <summary>Translated and formatted: placeholders as in string.Format.</summary>
    public static string F(string english, params object?[] args)
    {
        try { return string.Format(CultureInfo.CurrentCulture, T(english), args); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, english, args); }   // a broken catalog entry
    }

    /// <summary>Counted text: <paramref name="forms"/> is "one|other" in English; {0} is the count, {1}... are <paramref name="args"/>.</summary>
    public static string P(long n, string forms, params object?[] args)
    {
        string tr = T(forms);
        var parts = tr.Split('|');
        int i = Math.Min(PluralIndex(Current, n), parts.Length - 1);
        if (ReferenceEquals(tr, forms) || tr == forms) i = Math.Min(n == 1 ? 0 : 1, parts.Length - 1);   // English
        var all = new object?[args.Length + 1];
        all[0] = n; Array.Copy(args, 0, all, 1, args.Length);
        try { return string.Format(CultureInfo.CurrentCulture, parts[i], all); }
        catch (FormatException) { var en = forms.Split('|'); return string.Format(CultureInfo.CurrentCulture, en[Math.Min(n == 1 ? 0 : 1, en.Length - 1)], all); }
    }

    /// <summary>How many plural forms a language's catalog gives, in order (CLDR cardinal categories).</summary>
    public static int PluralForms(string code) => code switch
    {
        "ja" or "zh-Hans" or "zh-Hant" or "ko" or "vi" or "id" => 1,                  // other
        "ru" or "uk" or "be" or "pl" or "cs" => 3,                                   // one, few, many/other
        _ => 2,                                                                      // one, other
    };

    /// <summary>Which form of a counted text to use for <paramref name="n"/>.</summary>
    public static int PluralIndex(string code, long n)
    {
        n = Math.Abs(n);
        long d = n % 10, h = n % 100;
        switch (code)
        {
            case "ja" or "zh-Hans" or "zh-Hant" or "ko" or "vi" or "id": return 0;
            case "ru" or "uk" or "be":
                if (d == 1 && h != 11) return 0;
                if (d is >= 2 and <= 4 && h is < 12 or > 14) return 1;
                return 2;
            case "pl":
                if (n == 1) return 0;
                if (d is >= 2 and <= 4 && h is < 12 or > 14) return 1;
                return 2;
            case "cs": return n == 1 ? 0 : n is >= 2 and <= 4 ? 1 : 2;
            case "fr" or "pt-BR": return n is 0 or 1 ? 0 : 1;
            default: return n == 1 ? 0 : 1;
        }
    }
}
