using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;
using MedhaPlus.Core.Recruitment;

namespace MedhaPlus.Core.Messaging;

/// <summary>Cleans formatted email text and prepares it for sending. Uploaded pictures are referred to as /media/name.</summary>
public static partial class EmailHtml
{
    public const string MediaPrefix = "/media/";

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLinesRegex();

    /// <summary>Removes everything that is not plain formatting: scripts, forms, event handlers and pictures from unsafe places.</summary>
    public static string Clean(string html)
    {
        var body = Parse(html);
        foreach (var img in body.QuerySelectorAll("img"))
        {
            var src = img.GetAttribute("src") ?? "";
            if (!src.StartsWith(MediaPrefix, StringComparison.Ordinal) && !src.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) img.Remove();
        }
        return body.InnerHtml.Trim();
    }

    /// <summary>The text version, for mail apps that do not show HTML and for the message lists in this app.</summary>
    public static string ToText(string html)
    {
        var sb = new StringBuilder();
        Write(Parse(html), sb);
        var lines = sb.ToString().Split('\n').Select(l => l.Trim(' '));
        return BlankLinesRegex().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    /// <summary>File names of the uploaded pictures in the text.</summary>
    public static List<string> MediaFiles(string html) =>
        Parse(html).QuerySelectorAll("img").Select(i => i.GetAttribute("src") ?? "").Where(s => s.StartsWith(MediaPrefix, StringComparison.Ordinal))
            .Select(s => Path.GetFileName(s)).Distinct().ToList();

    /// <summary>Embeds the uploaded pictures in the email, and adds the styles that mail apps need on each element.</summary>
    public static (string Html, List<InlineImage> Images) ForEmail(string html, string mediaFolder)
    {
        var body = Parse(html);
        var images = new Dictionary<string, InlineImage>();
        foreach (var img in body.QuerySelectorAll("img"))
        {
            var src = img.GetAttribute("src") ?? "";
            if (src.StartsWith(MediaPrefix, StringComparison.Ordinal))
            {
                var file = Path.GetFileName(src);
                if (!images.TryGetValue(file, out var image))
                    images[file] = image = new InlineImage($"image{images.Count + 1}@medhaplus", Path.Combine(mediaFolder, file));
                img.SetAttribute("src", "cid:" + image.ContentId);
            }
            img.RemoveAttribute("height");
            AddStyle(img, "max-width:100%;height:auto");
        }
        foreach (var p in body.QuerySelectorAll("p"))
        {
            // Mail apps collapse empty paragraphs, which are the blank lines of the editor.
            if (p.ChildNodes.Length == 0) p.InnerHtml = "&nbsp;";
            AddStyle(p, "margin:0 0 10px");
        }
        return (body.InnerHtml, images.Values.ToList());
    }

    private static void AddStyle(IElement e, string style)
    {
        var own = e.GetAttribute("style")?.TrimEnd(' ', ';');
        e.SetAttribute("style", string.IsNullOrEmpty(own) ? style : $"{own};{style}");
    }

    private static IElement Parse(string html)
    {
        var sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "a", "b", "blockquote", "br", "code", "div", "em", "h1", "h2", "h3", "h4", "hr", "i", "img", "li", "ol", "p", "pre", "s", "span", "strong",
                "sub", "sup", "table", "tbody", "td", "th", "thead", "tr", "u", "ul",
            },
            AllowedAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "href", "src", "alt", "title", "width", "height", "style", "colspan", "rowspan", "start" },
            AllowedCssProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "text-align", "color", "background-color", "font-weight", "font-style", "text-decoration", "width", "height", "max-width", "margin" },
            AllowedSchemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "http", "https", "mailto", "tel" },
            UriAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "href", "src" },
        });
        return sanitizer.SanitizeDom(html).Body!;
    }

    private static void Write(INode node, StringBuilder sb)
    {
        foreach (var n in node.ChildNodes)
        {
            if (n is IText t)
            {
                sb.Append(SpacesRegex().Replace(t.Data, " "));
                continue;
            }
            if (n is not IElement e) continue;
            switch (e.LocalName)
            {
                case "br": sb.Append('\n'); continue;
                case "hr": NewLine(sb); sb.Append("---\n"); continue;
                case "img": sb.Append(e.GetAttribute("alt") is { Length: > 0 } alt ? $"[Image: {alt}]" : "[Image]"); continue;
                case "li":
                    NewLine(sb);
                    sb.Append(e.ParentElement?.LocalName == "ol" ? $"{e.ParentElement.Children.TakeWhile(x => x != e).Count() + 1}. " : "- ");
                    // The first paragraph of a list item belongs on the same line as its mark.
                    var item = new StringBuilder();
                    Write(e, item);
                    sb.Append(item.ToString().Trim()).Append('\n');
                    continue;
                case "a":
                    Write(e, sb);
                    var href = e.GetAttribute("href");
                    if (!string.IsNullOrEmpty(href) && !e.TextContent.Contains(href.Replace("mailto:", "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) sb.Append($" ({href})");
                    continue;
                case "p" or "h1" or "h2" or "h3" or "h4" or "blockquote" or "pre" or "ul" or "ol" or "table":
                    NewLine(sb);
                    Write(e, sb);
                    NewLine(sb);
                    if (e.ParentElement?.LocalName != "li") sb.Append('\n');
                    continue;
                case "div" or "tr": NewLine(sb); Write(e, sb); NewLine(sb); continue;
                case "td" or "th": Write(e, sb); sb.Append(' '); continue;
                default: Write(e, sb); continue;
            }
        }
    }

    private static void NewLine(StringBuilder sb)
    {
        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
    }
}
