using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using SmpValidator.Core;

namespace SmpValidator.Web;

internal static class DemoInput
{
    public const int FileLimit = 64 * 1024;
    public const int BatchLimit = 3;
    public const int RequestLimit = BatchLimit * FileLimit + 8192;
    public const int CardLimit = 5;

    public static bool Valid(JsonObject card)
    {
        if (Encoding.UTF8.GetByteCount(card.ToJsonString(CardValidator.Json)) > 14000) return false;
        foreach (var field in new[] { "complaints", "anamnesis", "epidAnamnesis", "callDate", "title" })
            if (card[field] is { } value && (value is not JsonValue v || !v.TryGetValue<string>(out var text) || text.Length > 512))
                return false;
        foreach (var field in new[] { "diagnosis", "patient", "reason", "result", "times", "vitals", "brigade" })
            if (card[field] is not (null or JsonObject)) return false;
        foreach (var field in new[] { "manipulations", "ecg" })
            if (card[field] is { } list && (list is not JsonArray a || a.Count > 32 || a.Any(i => i is not JsonObject))) return false;
        return new[] { "complaints", "anamnesis", "diagnosis", "times", "result" }.Any(k => card[k] != null);
    }

    public static XDocument Xml(string text)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = FileLimit,
            IgnoreProcessingInstructions = true
        };
        using var reader = XmlReader.Create(new StringReader(text), settings);
        var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        if (doc.Root?.Name != "ROOT" || !doc.Root.Elements().Any(e => e.Name.LocalName.StartsWith("П", StringComparison.Ordinal))
            || doc.Descendants().Take(1501).Count() > 1500 || doc.Descendants().Any(e => e.Ancestors().Take(25).Count() > 24))
            throw new InvalidDataException("Ожидается XML карты АДИС.");
        return doc;
    }

    public static (JsonObject Card, string? Xml) Parse(string name, byte[] bytes)
    {
        if (bytes.Length is 0 or > FileLimit) throw new InvalidDataException();
        var text = AdisCard.DecodeFile(bytes);
        string? xml = null;
        JsonObject card;
        switch (Path.GetExtension(name).ToLowerInvariant())
        {
            case ".json":
                card = JsonNode.Parse(text, documentOptions: new() { MaxDepth = 10 }) as JsonObject
                    ?? throw new InvalidDataException();
                break;
            case ".xml":
                var doc = Xml(text);
                card = AdisCard.ToCard(doc);
                xml = doc.ToString(SaveOptions.DisableFormatting);
                break;
            default: throw new InvalidDataException();
        }
        if (!Valid(card)) throw new InvalidDataException();
        return (card, xml);
    }
}
