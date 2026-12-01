using System.Globalization;

namespace NYCDEPChatbot.Core.Localization;

/// <summary>Language normalisation, display names, right-to-left detection, and a script-based fallback detector.</summary>
public static class LanguageInfo
{
    private static readonly HashSet<string> RightToLeft = new(StringComparer.OrdinalIgnoreCase)
    {
        "ar", "ur", "fa", "he", "iw", "ps", "sd", "ug", "yi", "dv", "ckb",
    };

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "English", ["es"] = "Spanish", ["hi"] = "Hindi", ["gu"] = "Gujarati", ["zh"] = "Chinese",
        ["ar"] = "Arabic", ["fr"] = "French", ["bn"] = "Bengali", ["ur"] = "Urdu", ["ru"] = "Russian",
        ["ko"] = "Korean", ["ht"] = "Haitian Creole", ["pl"] = "Polish", ["ja"] = "Japanese", ["pt"] = "Portuguese",
        ["it"] = "Italian", ["de"] = "German", ["he"] = "Hebrew", ["fa"] = "Persian", ["pa"] = "Punjabi",
        ["ta"] = "Tamil", ["te"] = "Telugu", ["vi"] = "Vietnamese", ["tl"] = "Tagalog", ["el"] = "Greek",
        ["uk"] = "Ukrainian", ["yi"] = "Yiddish", ["th"] = "Thai", ["tr"] = "Turkish", ["ne"] = "Nepali",
    };

    /// <summary>Normalises "zh-CN", "zh_Hans", "ES" etc. to a lower-case primary subtag ("zh", "es").</summary>
    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "en";
        }

        var primary = code.Trim().Replace('_', '-').Split('-')[0].ToLowerInvariant();
        return primary switch
        {
            "iw" => "he",
            "" => "en",
            _ => primary.Length is >= 2 and <= 3 && primary.All(char.IsAsciiLetterLower) ? primary : "en",
        };
    }

    public static bool IsAuto(string? code) =>
        string.IsNullOrWhiteSpace(code) || code.Equals("auto", StringComparison.OrdinalIgnoreCase);

    public static bool IsRightToLeft(string? code) => RightToLeft.Contains(Normalize(code));

    public static string DisplayName(string? code)
    {
        var normalized = Normalize(code);
        if (Names.TryGetValue(normalized, out var name))
        {
            return name;
        }

        try
        {
            return CultureInfo.GetCultureInfo(normalized).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return normalized;
        }
    }

    /// <summary>
    /// Deterministic fallback used only when the model-based analyzer is unavailable.
    /// Detects by Unicode script, with light stop-word heuristics for Latin-script languages.
    /// </summary>
    public static string DetectByScript(string text)
    {
        int devanagari = 0, gujarati = 0, bengali = 0, arabic = 0, urduSpecific = 0, cjk = 0, kana = 0,
            hangul = 0, cyrillic = 0, hebrew = 0, latin = 0;

        foreach (var ch in text)
        {
            switch (ch)
            {
                case >= '\u0900' and <= '\u097F': devanagari++; break;
                case >= '\u0980' and <= '\u09FF': bengali++; break;
                case >= '\u0A80' and <= '\u0AFF': gujarati++; break;
                case '\u0679' or '\u0688' or '\u0691' or '\u06BA' or '\u06D2' or '\u06C1' or '\u06BE':
                    urduSpecific++; arabic++; break;
                case >= '\u0600' and <= '\u06FF':
                case >= '\u0750' and <= '\u077F':
                case >= '\uFB50' and <= '\uFDFF':
                case >= '\uFE70' and <= '\uFEFF':
                    arabic++; break;
                case >= '\u3040' and <= '\u30FF': kana++; break;
                case >= '\u4E00' and <= '\u9FFF': cjk++; break;
                case >= '\uAC00' and <= '\uD7AF': hangul++; break;
                case >= '\u0400' and <= '\u04FF': cyrillic++; break;
                case >= '\u0590' and <= '\u05FF': hebrew++; break;
                case >= 'a' and <= 'z':
                case >= 'A' and <= 'Z':
                case >= '\u00C0' and <= '\u024F':
                    latin++; break;
            }
        }

        var scripts = new (string Code, int Count)[]
        {
            ("hi", devanagari), ("gu", gujarati), ("bn", bengali), (urduSpecific > 0 ? "ur" : "ar", arabic),
            (kana > 0 ? "ja" : "zh", cjk + kana), ("ko", hangul), ("ru", cyrillic), ("he", hebrew),
        };

        var best = scripts.MaxBy(s => s.Count);

        // Mixed-language text: the dominant non-Latin script wins when it is at least half as frequent as Latin letters.
        if (best.Count > 0 && best.Count * 2 >= latin)
        {
            return best.Code;
        }

        return DetectLatin(text);
    }

    private static string DetectLatin(string text)
    {
        var lower = $" {text.ToLowerInvariant()} ";
        if (lower.IndexOfAny(['¿', '¡', 'ñ']) >= 0)
        {
            return "es";
        }

        string[] spanish = [" cómo ", " como ", " qué ", " que ", " mi ", " agua ", " factura ", " puedo ", " el ", " la ", " los ", " para ", " es ", " dónde ", " cuál "];
        string[] french = [" comment ", " je ", " est ", " eau ", " facture ", " les ", " des ", " vous ", " ma ", " où ", " quelle ", " est-ce "];
        var es = spanish.Count(w => lower.Contains(w, StringComparison.Ordinal));
        var fr = french.Count(w => lower.Contains(w, StringComparison.Ordinal));
        if (lower.Contains('ç') || lower.Contains('è') || lower.Contains('ê'))
        {
            fr += 2;
        }

        if (es >= 2 && es > fr)
        {
            return "es";
        }

        return fr >= 2 && fr > es ? "fr" : "en";
    }
}
