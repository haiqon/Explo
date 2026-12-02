// Explo, MIT License. See LICENSE.
// Interface translations: every language has a catalog, every catalog translates every key found in the source,
// placeholders survive translation and counted text has the plural forms its language needs.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Explo.Core;
using Xunit;

namespace Explo.Tests;

public class LocalizationTests
{
    const string Lit = "\"((?:[^\"\\\\\\n]|\\\\.)*)\"";
    static readonly Regex Plain = new(@"\bL\.[TF]\(\s*" + Lit), Counted = new(@"\bL\.P\([^"";]*?,\s*" + Lit);

    static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "src", "Explo.Core", "L.cs"))) return d.FullName;
        throw new InvalidOperationException("repository root not found");
    }

    static string Unescape(string s)
    {
        var b = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { b.Append(s[i]); continue; }
            char n = s[++i];
            if (n == 'u') { b.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; continue; }
            b.Append(n switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '0' => '\0', _ => n });
        }
        return b.ToString();
    }

    /// <summary>Every key in the source (the same search as scripts/l10n_keys.py), and whether it is counted text.</summary>
    static Dictionary<string, bool> Keys()
    {
        var keys = new Dictionary<string, bool>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            if (Path.GetFileName(f) == "L.cs") continue;
            string text = File.ReadAllText(f);
            foreach (Match m in Plain.Matches(text)) keys.TryAdd(Unescape(m.Groups[1].Value), false);
            foreach (Match m in Counted.Matches(text)) keys[Unescape(m.Groups[1].Value)] = true;
        }
        return keys;
    }

    static SortedSet<int> Holes(string s) => new(Regex.Matches(s.Replace("{{", "").Replace("}}", ""), @"\{(\d+)[^}]*\}").Select(m => int.Parse(m.Groups[1].Value)));

    [Fact]
    public void The_source_has_interface_text_to_translate()
    {
        var k = Keys();
        Assert.True(k.Count > 300, $"only {k.Count} keys found");
        Assert.Contains("Language", k.Keys);
        Assert.Contains(k, kv => kv.Value);   // some counted text
    }

    [Fact]
    public void Every_language_has_a_catalog()
    {
        var have = L.Catalogs().ToHashSet();
        foreach (var l in L.Languages.Where(l => l.Code != "en")) Assert.Contains(l.Code, have);
    }

    [Fact]
    public void Every_catalog_translates_every_key()
    {
        var keys = Keys();
        var problems = new List<string>();
        foreach (var l in L.Languages.Where(l => l.Code != "en"))
        {
            var cat = L.Load(l.Code);
            var missing = keys.Keys.Where(k => !cat.ContainsKey(k)).ToList();
            if (missing.Count > 0) problems.Add($"{l.Code}: {missing.Count} missing, e.g. \"{missing[0]}\"");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Translations_keep_their_placeholders_and_plural_forms()
    {
        var keys = Keys();
        var problems = new List<string>();
        foreach (var l in L.Languages.Where(l => l.Code != "en"))
        {
            var cat = L.Load(l.Code);
            foreach (var (key, counted) in keys)
            {
                if (!cat.TryGetValue(key, out var tr)) continue;
                if (counted)
                {
                    var forms = tr.Split('|');
                    if (forms.Length != L.PluralForms(l.Code)) { problems.Add($"{l.Code}: \"{key}\" has {forms.Length} forms, wants {L.PluralForms(l.Code)}"); continue; }
                    // Each form may leave out the count ("one file"), but no form may invent a placeholder.
                    var allowed = new SortedSet<int>(key.Split('|').SelectMany(Holes));
                    foreach (var f in forms)
                        if (!Holes(f).IsSubsetOf(allowed)) problems.Add($"{l.Code}: \"{key}\" form \"{f}\" has placeholders the English does not");
                    var extra = new SortedSet<int>(allowed.Where(i => i > 0));
                    if (!extra.IsSubsetOf(new SortedSet<int>(forms.SelectMany(Holes)))) problems.Add($"{l.Code}: \"{key}\" drops an argument");
                }
                else if (!Holes(tr).SetEquals(Holes(key))) problems.Add($"{l.Code}: \"{key}\" → \"{tr}\" changes the placeholders");
                try { string.Format(CultureInfo.InvariantCulture, tr.Replace("|", " "), new object[] { 1, "a", "b", "c", "d", "e" }); }
                catch (FormatException) { problems.Add($"{l.Code}: \"{tr}\" is not a valid format string"); }
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems.Take(40)));
    }

    [Fact]
    public void No_catalog_keeps_keys_the_source_no_longer_has()
    {
        var keys = Keys();
        foreach (var l in L.Languages.Where(l => l.Code != "en"))
        {
            var stale = L.Load(l.Code).Keys.Where(k => !keys.ContainsKey(k)).ToList();
            Assert.True(stale.Count == 0, $"{l.Code}: {stale.Count} unused, e.g. \"{stale.FirstOrDefault()}\"");
        }
    }

    [Theory]
    [InlineData("ru-RU", "ru")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-Hant-HK", "zh-Hant")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("de-AT", "de")]
    [InlineData("xx-YY", "en")]
    [InlineData("", "en")]
    public void Culture_names_resolve_to_a_supported_language(string name, string code) => Assert.Equal(code, L.Resolve(name));

    [Theory]
    [InlineData("ru", 1, 0)] [InlineData("ru", 2, 1)] [InlineData("ru", 4, 1)] [InlineData("ru", 5, 2)] [InlineData("ru", 11, 2)]
    [InlineData("ru", 12, 2)] [InlineData("ru", 21, 0)] [InlineData("ru", 22, 1)] [InlineData("ru", 111, 2)] [InlineData("ru", 0, 2)]
    [InlineData("pl", 1, 0)] [InlineData("pl", 21, 2)] [InlineData("pl", 22, 1)] [InlineData("cs", 3, 1)] [InlineData("cs", 5, 2)]
    [InlineData("fr", 0, 0)] [InlineData("fr", 2, 1)] [InlineData("de", 0, 1)] [InlineData("de", 1, 0)] [InlineData("ja", 7, 0)]
    public void Plural_rules_follow_CLDR(string code, long n, int form) => Assert.Equal(form, L.PluralIndex(code, n));

    [Fact]
    public void Every_language_names_itself()
    {
        Assert.Equal("en", L.Languages[0].Code);
        Assert.Equal(L.Languages.Count, L.Languages.Select(l => l.Code).Distinct().Count());
        Assert.All(L.Languages, l => Assert.False(string.IsNullOrWhiteSpace(l.Native)));
    }
}
