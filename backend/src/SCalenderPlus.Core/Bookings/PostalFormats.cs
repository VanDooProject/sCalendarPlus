using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace SCalenderPlus.Core.Bookings;

/// <summary>
/// Format checks of address parts. Postal codes and VAT ids are checked by pattern where the country's format is
/// listed; whether the address or the VAT id exists is not checked.
/// </summary>
public static class PostalFormats
{
    /// <summary>ISO 3166-1 alpha-2 codes.</summary>
    public static readonly FrozenSet<string> Countries = (
        "AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ " +
        "CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR " +
        "GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP " +
        "KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT " +
        "MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW " +
        "SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ " +
        "UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW").Split(' ').ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> _postalCodes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AT"] = @"[1-9]\d{3}",
        ["AU"] = @"\d{4}",
        ["BE"] = @"[1-9]\d{3}",
        ["BG"] = @"\d{4}",
        ["CA"] = @"[A-Z]\d[A-Z] ?\d[A-Z]\d",
        ["CH"] = @"[1-9]\d{3}",
        ["CY"] = @"\d{4}",
        ["CZ"] = @"\d{3} ?\d{2}",
        ["DE"] = @"\d{5}",
        ["DK"] = @"\d{4}",
        ["EE"] = @"\d{5}",
        ["ES"] = @"\d{5}",
        ["FI"] = @"\d{5}",
        ["FR"] = @"\d{5}",
        ["GB"] = @"(GIR ?0AA|[A-Z]{1,2}\d[A-Z\d]? ?\d[A-Z]{2})",
        ["GR"] = @"\d{3} ?\d{2}",
        ["HR"] = @"\d{5}",
        ["HU"] = @"\d{4}",
        ["IT"] = @"\d{5}",
        ["LI"] = @"94\d{2}",
        ["LT"] = @"(LT-)?\d{5}",
        ["LU"] = @"(L-)?\d{4}",
        ["LV"] = @"(LV-)?\d{4}",
        ["NL"] = @"[1-9]\d{3} ?[A-Z]{2}",
        ["NO"] = @"\d{4}",
        ["PL"] = @"\d{2}-\d{3}",
        ["PT"] = @"\d{4}-\d{3}",
        ["RO"] = @"\d{6}",
        ["SE"] = @"\d{3} ?\d{2}",
        ["SI"] = @"\d{4}",
        ["SK"] = @"\d{3} ?\d{2}",
        ["US"] = @"\d{5}(-\d{4})?",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>By VAT prefix (Greece uses <c>EL</c>, Northern Ireland <c>XI</c>).</summary>
    private static readonly FrozenDictionary<string, string> _vatIds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AT"] = @"U\d{8}",
        ["BE"] = @"[01]\d{9}",
        ["BG"] = @"\d{9,10}",
        ["CHE"] = @"\d{9}(MWST|TVA|IVA)?",
        ["CY"] = @"\d{8}[A-Z]",
        ["CZ"] = @"\d{8,10}",
        ["DE"] = @"\d{9}",
        ["DK"] = @"\d{8}",
        ["EE"] = @"\d{9}",
        ["EL"] = @"\d{9}",
        ["ES"] = @"[A-Z0-9]\d{7}[A-Z0-9]",
        ["FI"] = @"\d{8}",
        ["FR"] = @"[A-Z0-9]{2}\d{9}",
        ["GB"] = @"(\d{9}|\d{12}|(GD|HA)\d{3})",
        ["HR"] = @"\d{11}",
        ["HU"] = @"\d{8}",
        ["IE"] = @"(\d{7}[A-Z]{1,2}|\d[A-Z+*]\d{5}[A-Z])",
        ["IT"] = @"\d{11}",
        ["LT"] = @"(\d{9}|\d{12})",
        ["LU"] = @"\d{8}",
        ["LV"] = @"\d{11}",
        ["MT"] = @"\d{8}",
        ["NL"] = @"\d{9}B\d{2}",
        ["PL"] = @"\d{10}",
        ["PT"] = @"\d{9}",
        ["RO"] = @"\d{2,10}",
        ["SE"] = @"\d{12}",
        ["SI"] = @"\d{8}",
        ["SK"] = @"\d{10}",
        ["XI"] = @"(\d{9}|\d{12}|(GD|HA)\d{3})",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Countries without a listed format accept anything (some have no postal codes).</summary>
    public static bool IsPostalCode(string country, string postalCode) =>
        !_postalCodes.TryGetValue(country, out var pattern) || Matches(pattern, postalCode);

    /// <summary>Whether <paramref name="country"/> has a listed format, i.e. a postal code is needed.</summary>
    public static bool NeedsPostalCode(string country) => _postalCodes.ContainsKey(country);

    /// <summary>Uppercase without spaces, dots and hyphens; null when it is no EU, UK or Swiss VAT id.</summary>
    public static string? NormalizeVatId(string value)
    {
        var id = new string([.. value.ToUpperInvariant().Where(c => c is not (' ' or '.' or '-'))]);
        var prefix = id.StartsWith("CHE", StringComparison.Ordinal) ? "CHE" : id.Length > 2 ? id[..2] : string.Empty;
        return _vatIds.TryGetValue(prefix, out var pattern) && Matches(pattern, id[prefix.Length..]) ? id : null;
    }

    private static bool Matches(string pattern, string value) =>
        Regex.IsMatch(value, $"^(?:{pattern})\\z", RegexOptions.CultureInvariant | RegexOptions.ECMAScript, TimeSpan.FromMilliseconds(100));
}
