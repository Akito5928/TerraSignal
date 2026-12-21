using System.Xml;
using System.Xml.Linq;

namespace TerraSignal.Core.Xml;

/// <summary>
/// Resource limits. The numeric defaults are PROVISIONAL (spec item U-09): they must be replaced by values derived
/// from the audited corpus maximum and the live probe. They are configuration, not constants of the design.
/// </summary>
public sealed record XmlLimits(long MaxBytes = 32L << 20, int MaxDepth = 128, long MaxNodes = 5_000_000, long MaxChars = 128L << 20)
{
    public static XmlLimits ProvisionalDefaults { get; } = new();
}

public sealed class XmlLimitException(string message) : Exception(message);

public static class SafeXml
{
    /// <summary>DTD prohibited, no resolver (no network/file access), entity expansion disabled, size/depth/node bounds enforced.</summary>
    public static XDocument Parse(ReadOnlyMemory<byte> data, XmlLimits? limits = null)
    {
        limits ??= XmlLimits.ProvisionalDefaults;
        if (data.Length > limits.MaxBytes) throw new XmlLimitException($"document {data.Length} bytes exceeds {limits.MaxBytes}");
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersFromEntities = 0, MaxCharactersInDocument = limits.MaxChars,
            IgnoreProcessingInstructions = true, CloseInput = true,
        };
        using var ms = new MemoryStream(data.ToArray(), writable: false);
        using var reader = XmlReader.Create(ms, settings);
        long nodes = 0;
        var doc = new XDocument();
        XElement? current = null;
        while (reader.Read())
        {
            if (++nodes > limits.MaxNodes) throw new XmlLimitException("node count limit exceeded");
            if (reader.Depth > limits.MaxDepth) throw new XmlLimitException("depth limit exceeded");
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                {
                    var e = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
                    bool empty = reader.IsEmptyElement;
                    if (reader.HasAttributes)
                        while (reader.MoveToNextAttribute())
                        {
                            if (reader.Prefix == "xmlns" || reader.Name == "xmlns") continue;
                            e.SetAttributeValue(XName.Get(reader.LocalName, reader.NamespaceURI), reader.Value);
                        }
                    if (current is null) doc.Add(e); else current.Add(e);
                    if (!empty) current = e;
                    break;
                }
                case XmlNodeType.EndElement: current = current?.Parent; break;
                case XmlNodeType.Text: case XmlNodeType.CDATA: case XmlNodeType.SignificantWhitespace:
                    current?.Add(new XText(reader.Value)); break;
            }
        }
        return doc;
    }
}
