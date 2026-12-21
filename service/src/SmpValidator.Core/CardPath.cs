using System.Globalization;
using System.Text.Json.Nodes;

namespace SmpValidator.Core;

/// <summary>
/// Извлечение значений из JSON-карты по простому пути: «diagnosis.main», «manipulations[].name».
/// Сегмент с «[]» разворачивает массив, поэтому путь может вернуть несколько значений.
/// </summary>
public static class CardPath
{
    public static List<JsonNode?> Resolve(JsonNode? root, string path)
    {
        var current = new List<JsonNode?> { root };
        foreach (var raw in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            bool expand = raw.EndsWith("[]", StringComparison.Ordinal);
            string name = expand ? raw[..^2] : raw;
            var next = new List<JsonNode?>();
            foreach (var node in current)
            {
                if (node is not JsonObject obj || !obj.TryGetPropertyValue(name, out var child))
                    continue;
                if (expand && child is JsonArray arr)
                    next.AddRange(arr);
                else
                    next.Add(child);
            }
            current = next;
        }
        return current;
    }

    /// <summary>Строковые значения по пути (пустые и null отбрасываются).</summary>
    public static List<string> Strings(JsonNode? root, string path) =>
        Resolve(root, path).Select(AsString).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();

    public static string? AsString(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue(out string? s) => s,
        JsonValue v => v.ToJsonString(),
        JsonArray a => a.Count == 0 ? null : a.ToJsonString(),
        JsonObject o => o.Count == 0 ? null : o.ToJsonString(),
        _ => null
    };

    public static double? AsNumber(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out double d)) return d;
            if (v.TryGetValue(out int i)) return i;
            if (v.TryGetValue(out string? s) &&
                double.TryParse(s?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
                return p;
        }
        return null;
    }

    public static DateTime? AsTime(JsonNode? node)
    {
        var s = AsString(node);
        return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t) ? t : null;
    }

    /// <summary>Заполнено ли поле: есть хотя бы одно непустое значение (для чисел — любое число).</summary>
    public static bool IsFilled(JsonNode? root, string path) =>
        Resolve(root, path).Any(n => AsNumber(n) is not null || !string.IsNullOrWhiteSpace(AsString(n)));
}
