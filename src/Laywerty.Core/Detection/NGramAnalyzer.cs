using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Detection;

public static class NGramAnalyzer
{
    private static readonly HashSet<string> ForbiddenRussian =
    [
        "ьъ", "ъь", "ъъ", "ыъ", "ъы", "эъ", "ъэ", "юъ", "ъю", "яъ", "ъя",
        "ьь", "ыь", "ъё", "ёъ", "жщ", "щж", "шщ", "щш", "цщ", "щц",
        "гщ", "щг", "фщ", "щф", "ыы", "ыэ", "эы", "ьы", "ъй",
        "йъ", "ьй", "щы", "ыщ", "щэ", "эщ", "шы", "ышь", "чщ", "щч"
    ];

    private static readonly HashSet<string> ForbiddenEnglish =
    [
        "qx", "xq", "qz", "zq", "jx", "xj", "jq", "qj", "vq", "qv",
        "zx", "xz", "bx", "xb", "kx", "xk", "wx", "xw", "vx", "xv",
        "jz", "zj", "fq", "qf", "gx", "xg", "hx", "xh", "mx", "xm",
        "px", "xp", "bq", "qb", "wq", "qw", "vj", "jv", "zg", "gz"
    ];

    private static readonly Dictionary<string, int> CommonRussian = new(StringComparer.Ordinal)
    {
        ["ст"] = 9, ["но"] = 9, ["то"] = 9, ["на"] = 8, ["ен"] = 8, ["ни"] = 8, ["ов"] = 8, ["ко"] = 8,
        ["ро"] = 8, ["ра"] = 8, ["по"] = 8, ["ал"] = 8, ["ор"] = 8, ["пр"] = 8, ["ер"] = 8, ["ре"] = 8,
        ["не"] = 8, ["об"] = 7, ["ос"] = 7, ["ол"] = 7, ["от"] = 7, ["ли"] = 7, ["ка"] = 7, ["ом"] = 7,
        ["ел"] = 7, ["ан"] = 7, ["ти"] = 7, ["ри"] = 7, ["ве"] = 7, ["ой"] = 7, ["да"] = 7, ["ат"] = 7,
        ["ит"] = 7, ["ло"] = 7, ["го"] = 7, ["ва"] = 6, ["ле"] = 6, ["та"] = 6, ["ет"] = 6, ["ки"] = 6
    };

    private static readonly Dictionary<string, int> CommonEnglish = new(StringComparer.Ordinal)
    {
        ["th"] = 9, ["he"] = 9, ["in"] = 8, ["er"] = 8, ["an"] = 8, ["re"] = 8, ["on"] = 8, ["at"] = 8,
        ["en"] = 8, ["nd"] = 8, ["ti"] = 7, ["es"] = 7, ["or"] = 7, ["te"] = 7, ["of"] = 7, ["ed"] = 7,
        ["is"] = 7, ["it"] = 7, ["al"] = 7, ["ar"] = 7, ["st"] = 7, ["to"] = 7, ["nt"] = 7, ["ng"] = 7,
        ["se"] = 7, ["ha"] = 6, ["as"] = 6, ["ou"] = 6, ["io"] = 6, ["le"] = 6, ["ve"] = 6, ["co"] = 6,
        ["me"] = 6, ["de"] = 6, ["hi"] = 6, ["ri"] = 6, ["ro"] = 6, ["ic"] = 6, ["ne"] = 6, ["ea"] = 6
    };

    public static int Score(string word, Language language)
    {
        var forbidden = language == Language.Russian ? ForbiddenRussian : ForbiddenEnglish;
        var common = language == Language.Russian ? CommonRussian : CommonEnglish;
        int count = 0;
        int matches = 0;
        int totalScore = 0;
        foreach (string bigram in BigramTables.Enumerate(word.ToLowerInvariant()))
        {
            if (forbidden.Contains(bigram))
                return -50;

            count++;
            if (common.TryGetValue(bigram, out int weight))
            {
                matches++;
                totalScore += weight;
            }
        }

        return count == 0 ? 0 : (int)((double)matches / count * Math.Min(totalScore, 40));
    }
}
