using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;

namespace KiwaFish.Android.Adapters.Media;

/// <summary>
/// Minimal real <see cref="ILocalizationManager"/> backed by .NET <see cref="CultureInfo"/>
/// so upstream <c>ProbeResultNormalizer</c> can resolve ISO-639 language codes and display
/// names inside Android/host without requiring desktop XML localization packs.
/// </summary>
public sealed class KiwaFishLocalizationManager : ILocalizationManager
{
    private static readonly Dictionary<string, string> Iso6392BToT = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alb"] = "sqi", ["arm"] = "hye", ["baq"] = "eus", ["bur"] = "mya",
        ["chi"] = "zho", ["cze"] = "ces", ["dut"] = "nld", ["fre"] = "fra",
        ["geo"] = "kat", ["ger"] = "deu", ["gre"] = "ell", ["ice"] = "isl",
        ["mac"] = "mkd", ["mao"] = "mri", ["may"] = "msa", ["per"] = "fas",
        ["rum"] = "ron", ["slo"] = "slk", ["tib"] = "bod", ["wel"] = "cym",
    };

    private static readonly Lazy<IReadOnlyList<CultureDto>> CachedCultures = new(BuildCultures);

    private static IReadOnlyList<CultureDto> BuildCultures()
    {
        var list = new List<CultureDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (string.IsNullOrEmpty(culture.TwoLetterISOLanguageName) ||
                string.IsNullOrEmpty(culture.ThreeLetterISOLanguageName) ||
                !seen.Add(culture.ThreeLetterISOLanguageName))
            {
                continue;
            }

            list.Add(new CultureDto(
                culture.EnglishName,
                culture.DisplayName,
                culture.TwoLetterISOLanguageName,
                [culture.ThreeLetterISOLanguageName]));
        }

        return list;
    }

    public IEnumerable<CultureDto> GetCultures() => CachedCultures.Value;

    public IReadOnlyList<CountryInfo> GetCountries() => [];

    public IReadOnlyList<ParentalRating> GetParentalRatings() => [];

    public ParentalRatingScore? GetRatingScore(string rating, string? countryCode = null) => null;

    public string GetLocalizedString(string phrase, string culture) => phrase;

    public string GetLocalizedString(string phrase) => phrase;

    public string GetServerLocalizedString(string phrase) => phrase;

    public IEnumerable<LocalizationOption> GetLocalizationOptions() => [];

    public CultureDto? FindLanguageInfo(string language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        var normalized = language.Trim();
        if (Iso6392BToT.TryGetValue(normalized, out var isoT))
        {
            normalized = isoT;
        }

        return CachedCultures.Value.FirstOrDefault(c =>
            string.Equals(c.ThreeLetterISOLanguageName, normalized, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.TwoLetterISOLanguageName, normalized, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Name, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public string? GetLanguageDisplayName(string language)
    {
        var info = FindLanguageInfo(language);
        if (info is null)
        {
            return null;
        }

        var raw = info.DisplayName;
        var sep = raw.IndexOfAny([';', ',']);
        return sep > 0 ? raw[..sep].Trim() : raw;
    }

    public bool TryGetISO6392TFromB(string isoB, [NotNullWhen(true)] out string? isoT)
    {
        if (!string.IsNullOrWhiteSpace(isoB) && Iso6392BToT.TryGetValue(isoB.Trim(), out var mapped))
        {
            isoT = mapped;
            return true;
        }

        isoT = null;
        return false;
    }
}
