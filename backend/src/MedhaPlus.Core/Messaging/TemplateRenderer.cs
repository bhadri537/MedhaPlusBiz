using System.Text;
using System.Text.RegularExpressions;
using MedhaPlus.Core.Domain;

namespace MedhaPlus.Core.Messaging;

public record RenderResult(string Text, IReadOnlyList<string> MissingVariables);

/// <summary>
/// Renders placeholders such as {Name}, {City}, {Email} or any custom contact attribute.
/// Supports defaults with {City|your city}. Use {{ and }} for literal braces.
/// </summary>
public static partial class TemplateRenderer
{
    [GeneratedRegex(@"\{\{|\}\}|\{(?<key>[A-Za-z_][A-Za-z0-9_ ]*?)(\|(?<def>[^{}]*))?\}")]
    private static partial Regex PlaceholderRegex();

    public static RenderResult Render(string template, IReadOnlyDictionary<string, string?> values)
    {
        var missing = new List<string>();
        var lookup = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
        var text = PlaceholderRegex().Replace(template ?? "", m =>
        {
            if (m.Value == "{{") return "{";
            if (m.Value == "}}") return "}";
            var key = m.Groups["key"].Value.Trim();
            if (lookup.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
            if (m.Groups["def"].Success) return m.Groups["def"].Value;
            if (!missing.Contains(key, StringComparer.OrdinalIgnoreCase)) missing.Add(key);
            return "";
        });
        return new RenderResult(CollapseSpaces(text), missing);
    }

    /// <summary>Doubles the braces, so that Render gives back exactly this text.</summary>
    public static string Escape(string text) => text.Replace("{", "{{").Replace("}", "}}");

    public static IReadOnlyList<string> ExtractVariables(string template) =>
        PlaceholderRegex().Matches(template ?? "")
            .Where(m => m.Groups["key"].Success && m.Groups["key"].Value.Length > 0)
            .Select(m => m.Groups["key"].Value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Standard placeholder values for a contact, plus its custom attributes and any overrides.</summary>
    public static Dictionary<string, string?> ValuesFor(Contact c, IReadOnlyDictionary<string, string>? overrides = null)
    {
        var name = c.Name?.Trim() ?? "";
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in c.Attributes) values[k] = v;
        values["Name"] = name;
        values["FirstName"] = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        values["City"] = c.City;
        values["State"] = c.State;
        values["SchoolClass"] = c.SchoolClass;
        values["DegreeClass"] = c.DegreeClass;
        values["Subject"] = c.Subject;
        values["Email"] = c.Email;
        values["Phone"] = c.Phone;
        if (overrides is not null) foreach (var (k, v) in overrides) values[k] = v;
        return values;
    }

    // Removing an empty placeholder can leave "Hello  ," - tidy double spaces but keep line breaks.
    private static string CollapseSpaces(string s)
    {
        var sb = new StringBuilder(s.Length);
        var prevSpace = false;
        foreach (var ch in s)
        {
            var isSpace = ch == ' ';
            if (isSpace && prevSpace) continue;
            sb.Append(ch);
            prevSpace = isSpace;
        }
        return sb.ToString().Trim();
    }
}
