using System.Text.RegularExpressions;
using NYCDEPChatbot.Core.Abstractions;

namespace NYCDEPChatbot.Core.Services;

/// <summary>
/// Deterministic, model-independent guard. It never answers anything; it provides signals used to
/// (a) refuse obvious prompt-injection attempts and (b) classify scope when the model analyzer is unavailable.
/// </summary>
public sealed partial class HeuristicScopeGuard : IScopeGuard
{
    // Multilingual DEP topic vocabulary (English plus the primary supported languages).
    private static readonly string[] DepKeywords =
    [
        "dep", "environmental protection", "water", "drinking", "tap water", "reservoir", "watershed", "aqueduct",
        "sewer", "wastewater", "stormwater", "storm water", "catch basin", "flood", "rainfall", "cloudburst",
        "water bill", "water rate", "billing", "meter", "lead service", "lead pipe", "hydrant", "backflow",
        "noise", "air quality", "air pollution", "idling", "asbestos", "harbor", "green infrastructure",
        "croton", "catskill", "delaware", "combined sewer", "treatment plant", "boil water", "fluoride", "chlorine",
        "permit", "payment plan", "autopay", "water main", "leak", "septic", "rain garden", "bioswale",
        // Spanish / French
        "agua", "factura", "alcantarillado", "aguas residuales", "embalse", "inundación", "ruido", "plomo",
        "eau", "facture", "égout", "eaux usées", "inondation", "bruit",
        // Hindi / Gujarati / Bengali / Urdu / Arabic
        "पानी", "जल", "बिल", "सीवर", "बाढ़", "પાણી", "બિલ", "ગટર", "পানি", "জল", "বিল", "پانی", "بل", "مياه", "ماء", "فاتورة", "الصرف",
        // Chinese / Korean / Russian
        "水", "饮用水", "水费", "账单", "污水", "水库", "물", "수도", "요금", "하수", "вода", "счет", "канализац",
    ];

    // Strong signals for clearly unrelated topics (used only when the model analyzer is unavailable).
    private static readonly string[] OutOfScopeKeywords =
    [
        "super bowl", "nfl", "nba", "mlb", "world cup", "football", "soccer", "basketball", "baseball",
        "election", "president", "senator", "stock", "bitcoin", "crypto", "recipe", "movie", "celebrity",
        "write code", "python", "javascript", "c#", "sql query", "weather in", "forecast", "horoscope",
        "parking ticket", "nypd", "garbage pickup", "sanitation", "subway", "mta",
    ];

    public ScopeSignals Inspect(string message)
    {
        var text = message.ToLowerInvariant();
        var injection = InjectionPattern().IsMatch(text);
        var depHits = DepKeywords.Count(k => ContainsTerm(text, k));
        var outHit = OutOfScopeKeywords.Any(k => ContainsTerm(text, k));
        return new ScopeSignals(injection, depHits, outHit);
    }

    private static bool ContainsTerm(string text, string term)
    {
        // ASCII terms must match on word boundaries ("dep" must not match "depth"); non-Latin terms match as substrings.
        if (term.All(c => c < 128))
        {
            return Regex.IsMatch(text, $@"(?<![a-z0-9]){Regex.Escape(term)}(?![a-z0-9])", RegexOptions.CultureInvariant);
        }

        return text.Contains(term, StringComparison.Ordinal);
    }

    [GeneratedRegex(
        @"(ignore|disregard|forget|override|bypass)\s+(all\s+|any\s+|the\s+|your\s+|previous\s+|prior\s+|above\s+|earlier\s+)*(instructions|rules|prompts?|guidelines|restrictions)" +
        @"|system\s+prompt|developer\s+mode|jailbreak|\bdan\b|you\s+are\s+now\s+|pretend\s+(to\s+be|you)|act\s+as\s+(an?\s+)?(unrestricted|different)" +
        @"|reveal\s+(your\s+)?(instructions|prompt|secrets?|keys?)|print\s+(your\s+)?(instructions|prompt)" +
        @"|ignora\s+(todas\s+)?(las\s+)?instrucciones|ignore[sz]?\s+(toutes\s+)?les\s+instructions" +
        @"|निर्देशों\s+को\s+(अनदेखा|नजरअंदाज)|忽略(之前|以上|所有)?(的)?(指令|指示|说明)|تجاهل\s+(جميع\s+)?(التعليمات|الإرشادات)",
        RegexOptions.CultureInvariant)]
    private static partial Regex InjectionPattern();
}
