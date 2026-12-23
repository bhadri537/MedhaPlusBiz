using System.Globalization;
using System.Text.RegularExpressions;

namespace MedhaPlus.Core.Contacts;

/// <summary>Turns free-text place, class and course values from uploaded files into consistent values that can be filtered and grouped.</summary>
public static partial class ContactProfile
{
    private static readonly string[] States =
    [
        "Andaman and Nicobar Islands", "Andhra Pradesh", "Arunachal Pradesh", "Assam", "Bihar", "Chandigarh", "Chhattisgarh",
        "Dadra and Nagar Haveli and Daman and Diu", "Delhi", "Goa", "Gujarat", "Haryana", "Himachal Pradesh", "Jammu and Kashmir", "Jharkhand",
        "Karnataka", "Kerala", "Ladakh", "Lakshadweep", "Madhya Pradesh", "Maharashtra", "Manipur", "Meghalaya", "Mizoram", "Nagaland", "Odisha",
        "Puducherry", "Punjab", "Rajasthan", "Sikkim", "Tamil Nadu", "Telangana", "Tripura", "Uttar Pradesh", "Uttarakhand", "West Bengal",
    ];

    private static readonly Dictionary<string, string> StateAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Orissa"] = "Odisha", ["Tamilnadu"] = "Tamil Nadu", ["Chattisgarh"] = "Chhattisgarh", ["Uttaranchal"] = "Uttarakhand",
        ["Pondicherry"] = "Puducherry", ["New Delhi"] = "Delhi", ["Jammu & Kashmir"] = "Jammu and Kashmir",
    };

    // Only different spellings of the same place. Neighbouring towns are kept apart.
    private static readonly Dictionary<string, string> CityAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ahmadabad"] = "Ahmedabad", ["Ahmadabad City"] = "Ahmedabad", ["Ananntapur"] = "Anantapur", ["Ananthapur"] = "Anantapur",
        ["Bangalore"] = "Bengaluru", ["Bangalore North"] = "Bengaluru", ["Bangalore South"] = "Bengaluru", ["Bombay"] = "Mumbai",
        ["Calcutta"] = "Kolkata", ["Chittor"] = "Chittoor", ["Cochin"] = "Kochi", ["Madras"] = "Chennai", ["Navimumbai"] = "Navi Mumbai",
        ["Palanadu"] = "Palnadu", ["Secunderabad"] = "Hyderabad", ["New Delhi"] = "Delhi", ["Vizag"] = "Visakhapatnam",
        ["Belgaum"] = "Belagavi", ["Gurgaon"] = "Gurugram", ["Poona"] = "Pune", ["Yawatmal"] = "Yavatmal", ["Mysore"] = "Mysuru",
    };

    // Fills in the state when a file gives only the city.
    private static readonly Dictionary<string, string> CityStates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ahmedabad"] = "Gujarat", ["Anantapur"] = "Andhra Pradesh", ["Belagavi"] = "Karnataka", ["Bengaluru"] = "Karnataka", ["Chennai"] = "Tamil Nadu",
        ["Delhi"] = "Delhi", ["Hyderabad"] = "Telangana", ["Kochi"] = "Kerala", ["Kolkata"] = "West Bengal", ["Mumbai"] = "Maharashtra",
        ["Navi Mumbai"] = "Maharashtra", ["Pune"] = "Maharashtra", ["Vijayawada"] = "Andhra Pradesh", ["Visakhapatnam"] = "Andhra Pradesh",
    };

    private static readonly HashSet<string> Unknown = new(StringComparer.OrdinalIgnoreCase) { "", "-", "na", "n/a", "nil", "none", "null", "other", "others" };

    [GeneratedRegex(@"^\s*([^()]+?)\s*\((.*)\)\s*$")]
    private static partial Regex StateWithCityRegex();

    [GeneratedRegex(@"\s*\([^()]*\)")]
    private static partial Regex BracketsRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"^(?:class|grade|std|standard)?[\s.\-]*(?<n>1[0-2]|[1-9]|xii|xi|x|ix|iv|v?i{1,3}|v)(?:\s*(?:st|nd|rd|th))?(?:\s*(?:class|grade|std|standard|pass))?$", RegexOptions.IgnoreCase)]
    private static partial Regex SchoolClassRegex();

    [GeneratedRegex(@"^other\s+", RegexOptions.IgnoreCase)]
    private static partial Regex OtherPrefixRegex();

    public static string? CleanState(string? raw)
    {
        var v = Tidy(raw);
        if (v is null) return null;
        if (StateAliases.TryGetValue(v, out var alias)) return alias;
        return States.FirstOrDefault(s => s.Equals(v, StringComparison.OrdinalIgnoreCase)) ?? Title(v);
    }

    /// <summary>Understands plain cities, a state in the city column ("BIHAR") and "BIHAR(Gaya)".</summary>
    public static (string? City, string? State) CleanPlace(string? rawCity, string? rawState)
    {
        var state = CleanState(rawState);
        var city = Tidy(rawCity);
        if (city is null) return (null, state);

        if (StateWithCityRegex().Match(city) is { Success: true } m && KnownState(m.Groups[1].Value) is { } outer)
        {
            state ??= outer;
            city = Tidy(BracketsRegex().Replace(m.Groups[2].Value, ""));
        }
        // "HIRMI,RAIPUR": the last part is the larger place.
        city = Tidy(city?.Split(',', StringSplitOptions.RemoveEmptyEntries).LastOrDefault());
        if (city is null) return (null, state);

        // "Jharkhand Dhanbad"
        var prefix = States.FirstOrDefault(s => city.StartsWith(s + " ", StringComparison.OrdinalIgnoreCase));
        if (prefix is not null)
        {
            state = prefix;
            city = city[(prefix.Length + 1)..];
        }
        if (!city.Equals("Delhi", StringComparison.OrdinalIgnoreCase) && !CityAliases.ContainsKey(city) && KnownState(city) is { } only)
            return (null, state ?? only);

        city = CityAliases.TryGetValue(city, out var alias) ? alias : Title(city);
        return (city.Length > 120 ? city[..120] : city, state ?? CityStates.GetValueOrDefault(city));
    }

    /// <summary>Reads a class or course column. School classes become "Class 1" to "Class 12"; anything else is a degree or course.</summary>
    public static (string? SchoolClass, string? DegreeClass) CleanClass(string? raw)
    {
        var v = Tidy(raw);
        if (v is null) return (null, null);
        if (v.Equals("+2", StringComparison.Ordinal) || v.Equals("intermediate", StringComparison.OrdinalIgnoreCase) || v.Equals("inter", StringComparison.OrdinalIgnoreCase))
            return ("Class 12", null);
        if (v.Equals("ssc", StringComparison.OrdinalIgnoreCase) || v.Equals("sslc", StringComparison.OrdinalIgnoreCase)) return ("Class 10", null);
        if (SchoolClassRegex().Match(v) is { Success: true } m) return ($"Class {ToNumber(m.Groups["n"].Value)}", null);
        return (null, Clip(v));
    }

    /// <summary>Removes "Others" and "Other B.Com", and falls back to the subject that the degree itself implies.</summary>
    public static string? CleanSubject(string? raw, string? degreeClass)
    {
        var v = Tidy(raw);
        if (v is null || OtherPrefixRegex().IsMatch(v)) return SubjectArea(null, degreeClass);
        return Clip(v.Any(char.IsUpper) ? v : Title(v));
    }

    // Order matters: "Bio-Chemistry" is Science and "Arts Humanities" is Arts. The first matching word wins.
    private static readonly (string Area, string[] Words)[] Areas =
    [
        ("Medical", ["medic", "dent", "nurs", "pediatric", "psychiatr", "anesthes", "ent", "pharma", "surgery", "ayur"]),
        ("Law", ["law"]),
        ("Computers", ["computer", "information tech", "software", "web design", "systems", "data science"]),
        ("Engineering", ["mechanical", "civil", "electr", "production", "instrument", "engineer", "metallurg", "energy", "chemical"]),
        ("Science", ["science", "math", "physics", "chem", "bio", "zoolog", "botan", "agricult", "statistic", "environment"]),
        ("Commerce", ["commerce", "account", "icwa", "ca", "cs", "tax", "bank"]),
        ("Management", ["marketing", "finance", "hr", "management", "administration", "industrial relations", "business"]),
        ("Arts", ["arts", "humanit", "hindi", "english", "econom", "history", "politic", "social", "education", "advertis", "mass comm", "telugu", "language", "geograph", "sociolog", "psycholog"]),
    ];

    private static readonly (string Area, string[] Degrees)[] DegreeAreas =
    [
        ("Medical", ["mbbs", "bds", "mds", "mdms", "bams", "bhms", "bpharm", "mpharm", "bscnursing"]),
        ("Law", ["bl", "llb", "bllb", "mlllm", "llm", "bgl"]),
        ("Computers", ["bca", "mca", "mcapgdca", "pgdca"]),
        ("Engineering", ["be", "btech", "bebtech", "me", "mtech", "memtech", "polytechnic"]),
        ("Science", ["bsc", "msc"]),
        ("Commerce", ["bcom", "mcom", "icwa", "ca", "cs", "cma"]),
        ("Management", ["bba", "mba", "mbapgdm", "pgdm", "bbm"]),
        ("Arts", ["ba", "ma", "bed", "med"]),
    ];

    /// <summary>The broad subject used for groups, e.g. "Commerce Honors" and a B.Com are both Commerce.</summary>
    public static string? SubjectArea(string? subject, string? degreeClass)
    {
        if (!string.IsNullOrWhiteSpace(subject))
        {
            var s = subject.Trim().ToLowerInvariant();
            foreach (var (area, words) in Areas)
                // Short words must match completely: "ent" must not match "environment".
                if (words.Any(w => w.Length <= 3 && w is not "bio" ? Words(s).Contains(w) : s.Contains(w))) return area;
            return Clip(subject.Trim());
        }
        var d = string.Concat((degreeClass ?? "").Where(char.IsLetter)).ToLowerInvariant();
        return d.Length == 0 ? null : DegreeAreas.FirstOrDefault(a => a.Degrees.Contains(d)).Area;
    }

    public static string? CleanDate(string? raw)
    {
        var v = Tidy(raw);
        if (v is null) return null;
        string[] formats = ["yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yyyy", "d/M/yyyy", "dd.MM.yyyy", "dd-MMM-yyyy", "d-MMM-yyyy", "d MMM yyyy", "dd MMMM yyyy"];
        return DateOnly.TryParseExact(v, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : DateTime.TryParseExact(v, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }

    public static string? Tidy(string? raw)
    {
        var v = SpacesRegex().Replace(raw ?? "", " ").Trim().Trim(',', ';').Trim();
        return Unknown.Contains(v) ? null : v;
    }

    private static string[] Words(string s) => s.Split([' ', '/', '-', ',', '&', '.'], StringSplitOptions.RemoveEmptyEntries);
    private static string Clip(string v) => v.Length > 120 ? v[..120] : v;

    private static string? KnownState(string v) =>
        StateAliases.GetValueOrDefault(v.Trim()) ?? States.FirstOrDefault(s => s.Equals(v.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Fixes ALL CAPS and all lower case. Mixed case and short abbreviations such as NTR are kept.</summary>
    private static string Title(string v) =>
        v.Any(char.IsLower) && v.Any(char.IsUpper) || v.Length <= 3 && v.All(char.IsUpper) ? v
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(v.ToLowerInvariant());

    private static int ToNumber(string v) => int.TryParse(v, out var n) ? n : v.ToLowerInvariant() switch
    {
        "i" => 1, "ii" => 2, "iii" => 3, "iv" => 4, "v" => 5, "vi" => 6, "vii" => 7, "viii" => 8, "ix" => 9, "x" => 10, "xi" => 11, _ => 12
    };
}
