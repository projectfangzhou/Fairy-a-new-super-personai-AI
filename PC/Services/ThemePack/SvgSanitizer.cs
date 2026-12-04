using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MyAiAssistant.Services.ThemePack;

/// <summary>
/// Reduces a theme SVG to the static white-list subset. Removal covers what the spec allows to be
/// stripped (scripts, event attributes, animation, foreignObject, CSS); a package that references
/// anything off-disk is <em>rejected</em> instead, because a theme has no legitimate reason to reach
/// the network and a partly-stripped drawing is worse than a clear refusal.
/// </summary>
public static class SvgSanitizer
{
    public const int MaxSvgBytes = 2 * 1024 * 1024;

    private static readonly HashSet<string> AllowedElements = new(StringComparer.Ordinal)
    {
        "svg", "g", "defs", "title", "desc", "symbol", "use",
        "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "text", "tspan",
        "linearGradient", "radialGradient", "stop", "clipPath", "mask",
    };

    /// <summary>Elements worth naming in the removal report, even though all of them are outside the whitelist.</summary>
    private static readonly HashSet<string> NamedForbidden = new(StringComparer.Ordinal)
    {
        "script", "style", "foreignObject", "image", "a", "handler",
        "animate", "animateTransform", "animateMotion", "set", "discard",
        "filter", "feImage", "iframe", "audio", "video", "embed", "object",
    };

    private static readonly HashSet<string> AllowedAttributes = new(StringComparer.Ordinal)
    {
        "id", "d", "x", "y", "x1", "y1", "x2", "y2", "cx", "cy", "r", "rx", "ry",
        "width", "height", "points", "transform", "viewBox", "preserveAspectRatio", "version",
        "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity",
        "stroke-linecap", "stroke-linejoin", "stroke-dasharray", "stroke-dashoffset", "stroke-miterlimit",
        "opacity", "offset", "stop-color", "stop-opacity",
        "gradientUnits", "gradientTransform", "clipPathUnits", "maskUnits", "maskContentUnits",
        "font-size", "font-family", "font-weight", "text-anchor", "letter-spacing", "dominant-baseline",
        "clip-path", "mask", "display", "role", "aria-label", "focusable",
    };

    /// <summary>Elements that actually put ink on the canvas; a file without one is a broken glyph.</summary>
    private static readonly HashSet<string> Paints = new(StringComparer.Ordinal)
    {
        "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "use",
    };

    private static readonly Regex ExternalReference = new(
        @"^\s*(https?:|ftp:|file:|data:|javascript:|vbscript:)|^\s*//",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ExternalPaint = new(
        @"url\(\s*['""]?\s*(?!#)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public sealed record Result(bool Accepted, string? SanitizedSvg, IReadOnlyList<string> Removed, string? RejectReason);

    public static Result Sanitize(string svg)
    {
        if (string.IsNullOrWhiteSpace(svg)) return Reject("SVG 是空的。");
        if (Encoding.UTF8.GetByteCount(svg) > MaxSvgBytes)
            return Reject($"SVG 超过 {MaxSvgBytes / (1024 * 1024)} MB 上限。");

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
            };
            using var reader = XmlReader.Create(new StringReader(svg), settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            return Reject($"SVG 无法解析：{ex.Message}");
        }

        if (!string.IsNullOrEmpty(document.DocumentType?.Name))
            return Reject("SVG 带有 DOCTYPE/实体声明，无法安全净化。");

        var root = document.Root;
        if (root is null) return Reject("SVG 没有根元素。");
        if (root.Name.LocalName != "svg") return Reject($"SVG 根元素是 <{root.Name.LocalName}>，不是 <svg>。");

        // A stylesheet instruction pulls CSS from outside the package.
        foreach (var instruction in document.Nodes().OfType<XProcessingInstruction>())
            if (instruction.Target.Equals("xml-stylesheet", StringComparison.OrdinalIgnoreCase))
                return Reject("SVG 引用了外部样式表，无法安全净化。");

        string? reject = null;
        var removed = new List<string>();

        foreach (var element in document.Root.DescendantsAndSelf().ToList())
        {
            if (reject is not null) break;

            var name = element.Name.LocalName;
            var isDrawingElement = AllowedElements.Contains(name);

            // xml:base rewrites every relative reference in the document; there is no safe partial edit.
            if (element.Attribute(XNamespace.Xml + "base") is not null)
            {
                reject = $"SVG 使用了 xml:base，无法安全净化（<{name}>）。";
                break;
            }

            foreach (var attribute in element.Attributes().ToList())
            {
                if (reject is not null) break;
                if (attribute.IsNamespaceDeclaration) continue;

                var attributeName = attribute.Name.LocalName;
                var value = attribute.Value;

                var isReference = attributeName.Equals("href", StringComparison.OrdinalIgnoreCase)
                                  || attributeName.Equals("src", StringComparison.OrdinalIgnoreCase);
                if (isReference)
                {
                    if (!value.TrimStart().StartsWith('#'))
                    {
                        reject = $"SVG 引用了包外资源（<{name}> {attributeName}=\"{Short(value)}\"）。";
                        break;
                    }
                    continue;
                }

                if (ExternalReference.IsMatch(value))
                {
                    reject = $"SVG 含有外部地址（<{name}> {attributeName}=\"{Short(value)}\"）。";
                    break;
                }

                if (ExternalPaint.IsMatch(value))
                {
                    element.SetAttributeValue(attribute.Name, null);
                    removed.Add($"external paint on <{name}>.{attributeName}");
                    continue;
                }

                if (attributeName.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                {
                    element.SetAttributeValue(attribute.Name, null);
                    removed.Add($"event attribute <{name}>.{attributeName}");
                    continue;
                }

                if (!isDrawingElement) continue;

                if (attributeName.Equals("style", StringComparison.OrdinalIgnoreCase)
                    || attributeName.Equals("class", StringComparison.OrdinalIgnoreCase))
                {
                    element.SetAttributeValue(attribute.Name, null);
                    removed.Add($"CSS attribute <{name}>.{attributeName}");
                    continue;
                }

                if (!AllowedAttributes.Contains(attributeName))
                {
                    element.SetAttributeValue(attribute.Name, null);
                    removed.Add($"unknown attribute <{name}>.{attributeName}");
                }
            }

            if (reject is not null) break;

            if (!isDrawingElement)
            {
                removed.Add(NamedForbidden.Contains(name) ? $"element <{name}>" : $"unknown element <{name}>");
                element.Remove();
            }
        }

        if (reject is not null) return Reject(reject);

        if (!document.Root.DescendantsAndSelf().Any(e => Paints.Contains(e.Name.LocalName)))
            return Reject("净化后 SVG 里没有任何可绘制内容。");

        var sanitized = document.ToString(SaveOptions.DisableFormatting);
        return new Result(true, sanitized, removed, null);
    }

    private static Result Reject(string reason) => new(false, null, Array.Empty<string>(), reason);

    private static string Short(string value) => value.Length <= 60 ? value : value[..57] + "...";
}
