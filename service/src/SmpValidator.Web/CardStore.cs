using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SmpValidator.Core;

namespace SmpValidator.Web;

/// <summary>Сведения о карте в хранилище.</summary>
public class CardMeta
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    /// <summary>adis — XML АДИС; json — карта во внутреннем формате.</summary>
    public string Format { get; set; } = "adis";
    public DateTime UploadedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>Сколько раз карту исправляли в АРМ бригады.</summary>
    public int Edits { get; set; }
    /// <summary>new — пришла, edited — исправлена, sent — отправлена бригадой.</summary>
    public string BrigadeStatus { get; set; } = "new";
    public DateTime? SentAt { get; set; }
}

/// <summary>Отмеченный специалистом фрагмент текста.</summary>
public record LabelSpan(string Field, int Start, int Length, string Label, string Text);

/// <summary>Разметка карты специалистом в АРМ разметки.</summary>
public class LabelRecord
{
    /// <summary>Ответ по каждому признаку: true — есть, false — нет, null — не отвечено.</summary>
    public Dictionary<string, bool?> Labels { get; set; } = new();
    public List<LabelSpan> Spans { get; set; } = new();
    public string? Comment { get; set; }
    /// <summary>Специалист пропустил карту (текст непонятен, карта не подходит).</summary>
    public bool Skipped { get; set; }
    public DateTime LabeledAt { get; set; }
    /// <summary>Хэш текстов карты на момент разметки: если бригада потом изменила текст, разметка устарела.</summary>
    public string TextHash { get; set; } = "";
}

/// <summary>
/// Файловое хранилище карт и их разметки. Структура папки данных:
/// cards/{id}.xml|json — текущая карта, cards/{id}.orig.* — карта в том виде, как её загрузили,
/// cards/{id}.meta.json — сведения о карте, labels/{id}.json — разметка.
/// </summary>
public class CardStore : ICards
{
    private readonly string _cards, _labels;
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions Json = CardValidator.Json;

    public CardStore(string dataDir)
    {
        _cards = Path.Combine(dataDir, "cards");
        _labels = Path.Combine(dataDir, "labels");
        Directory.CreateDirectory(_cards);
        Directory.CreateDirectory(_labels);
    }

    public bool IsEmpty => !Directory.EnumerateFiles(_cards, "*.meta.json").Any();

    public record UploadResult(string File, string? Id, string Status, string? Error, string? Title);

    /// <summary>Загрузка файла карты (XML АДИС или JSON). Повторная загрузка той же карты обновляет её.</summary>
    public UploadResult Upload(string fileName, byte[] bytes)
    {
        string text;
        try { text = AdisCard.DecodeFile(bytes); }
        catch (Exception ex) { return new(fileName, null, "error", "Не удалось прочитать файл: " + ex.Message, null); }

        string id, format, content;
        JsonObject card;
        try
        {
            if (AdisCard.LooksLikeAdis(text))
            {
                var doc = AdisCard.Parse(text);
                card = AdisCard.ToCard(doc);
                id = Safe(AdisCard.Id(doc));
                format = "adis"; content = text;
            }
            else if (text.TrimStart().StartsWith('{'))
            {
                card = JsonNode.Parse(text, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip })!.AsObject();
                id = Safe(CardPath.AsString(card["id"]) ?? Path.GetFileNameWithoutExtension(fileName));
                card["id"] = id;
                format = "json"; content = card.ToJsonString(Json);
            }
            else return new(fileName, null, "error", "Это не карта: ожидается XML-выгрузка АДИС или JSON", null);
        }
        catch (Exception ex) { return new(fileName, null, "error", "Файл повреждён: " + ex.Message, null); }

        lock (_lock)
        {
            var meta = ReadMeta(id);
            bool exists = meta is not null;
            var now = DateTime.Now;
            meta ??= new CardMeta { Id = id, UploadedAt = now };
            meta.FileName = fileName; meta.Format = format; meta.UpdatedAt = now;
            meta.BrigadeStatus = "new"; meta.SentAt = null; meta.Edits = 0;
            foreach (var old in Directory.GetFiles(_cards, id + ".*").Where(f => !f.EndsWith(".meta.json")))
                File.Delete(old);
            File.WriteAllText(CardFile(id, format), content, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(_cards, $"{id}.orig.{Ext(format)}"), content, new UTF8Encoding(false));
            WriteMeta(meta);
            return new(fileName, id, exists ? "updated" : "added", null, CardPath.AsString(card["title"]));
        }
    }

    public IEnumerable<CardMeta> List()
    {
        foreach (var f in Directory.GetFiles(_cards, "*.meta.json"))
        {
            CardMeta? m = null;
            try { m = JsonSerializer.Deserialize<CardMeta>(File.ReadAllText(f), Json); } catch { /* битый файл пропускаем */ }
            if (m is not null) yield return m;
        }
    }

    public CardMeta? ReadMeta(string id)
    {
        var f = Path.Combine(_cards, Safe(id) + ".meta.json");
        return File.Exists(f) ? JsonSerializer.Deserialize<CardMeta>(File.ReadAllText(f), Json) : null;
    }

    /// <summary>Карта во внутреннем формате (для правил, нейросети и интерфейсов).</summary>
    public JsonObject? GetCard(string id)
    {
        var meta = ReadMeta(id);
        if (meta is null) return null;
        var text = File.ReadAllText(CardFile(meta.Id, meta.Format));
        var card = meta.Format == "adis"
            ? AdisCard.ToCard(AdisCard.Parse(text))
            : JsonNode.Parse(text, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip })!.AsObject();
        card["id"] = meta.Id;
        return card;
    }

    /// <summary>Исходный файл карты (XML или JSON) — для выгрузки.</summary>
    public (string Content, string FileName, string ContentType)? GetFile(string id, bool original = false)
    {
        var meta = ReadMeta(id);
        if (meta is null) return null;
        var path = original ? Path.Combine(_cards, $"{meta.Id}.orig.{Ext(meta.Format)}") : CardFile(meta.Id, meta.Format);
        var type = meta.Format == "adis" ? "application/xml; charset=utf-8" : "application/json; charset=utf-8";
        return (File.ReadAllText(path), $"{meta.Id}.{Ext(meta.Format)}", type);
    }

    /// <summary>Сохраняет исправленную карту. Для XML правки переносятся в исходный документ.</summary>
    public JsonObject? SaveCard(string id, JsonObject edited)
    {
        lock (_lock)
        {
            var meta = ReadMeta(id);
            if (meta is null) return null;
            var path = CardFile(meta.Id, meta.Format);
            if (meta.Format == "adis")
            {
                var doc = AdisCard.Parse(File.ReadAllText(path));
                AdisCard.Apply(doc, edited);
                var root = doc.Root!;
                // счётчик сохранений, как в АРМ: атрибут СОХРАНЕНИЯ
                if (int.TryParse((string?)root.Attribute("СОХРАНЕНИЯ"), out var saves)) root.SetAttributeValue("СОХРАНЕНИЯ", saves + 1);
                File.WriteAllText(path, root.ToString(), new UTF8Encoding(false));
            }
            else
            {
                edited["id"] = meta.Id;
                File.WriteAllText(path, edited.ToJsonString(Json), new UTF8Encoding(false));
            }
            meta.Edits++; meta.UpdatedAt = DateTime.Now;
            if (meta.BrigadeStatus != "sent") meta.BrigadeStatus = "edited";
            WriteMeta(meta);
        }
        return GetCard(id);
    }

    public bool SetStatus(string id, string status)
    {
        lock (_lock)
        {
            var meta = ReadMeta(id);
            if (meta is null) return false;
            meta.BrigadeStatus = status;
            meta.SentAt = status == "sent" ? DateTime.Now : null;
            WriteMeta(meta);
            return true;
        }
    }

    /// <summary>Возвращает карту к загруженному варианту (отмена всех правок бригады).</summary>
    public bool Reset(string id)
    {
        lock (_lock)
        {
            var meta = ReadMeta(id);
            if (meta is null) return false;
            File.Copy(Path.Combine(_cards, $"{meta.Id}.orig.{Ext(meta.Format)}"), CardFile(meta.Id, meta.Format), true);
            meta.BrigadeStatus = "new"; meta.Edits = 0; meta.SentAt = null; meta.UpdatedAt = DateTime.Now;
            WriteMeta(meta);
            return true;
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            var meta = ReadMeta(id);
            if (meta is null) return false;
            foreach (var f in Directory.GetFiles(_cards, meta.Id + ".*")) File.Delete(f);
            var l = LabelFile(meta.Id);
            if (File.Exists(l)) File.Delete(l);
            return true;
        }
    }

    // ---------------------------------------------------------------- разметка

    public LabelRecord? GetLabel(string id)
    {
        var f = LabelFile(Safe(id));
        return File.Exists(f) ? JsonSerializer.Deserialize<LabelRecord>(File.ReadAllText(f), Json) : null;
    }

    public void SaveLabel(string id, LabelRecord label)
    {
        lock (_lock) File.WriteAllText(LabelFile(Safe(id)), JsonSerializer.Serialize(label, Json), new UTF8Encoding(false));
    }

    public static string TextHash(JsonObject card)
    {
        var s = string.Join("\u0001", new[] { "complaints", "anamnesis", "epidAnamnesis" }.Select(k => CardPath.AsString(card[k]) ?? ""));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];
    }

    // ---------------------------------------------------------------- помощники

    private string CardFile(string id, string format) => Path.Combine(_cards, $"{id}.{Ext(format)}");
    private string LabelFile(string id) => Path.Combine(_labels, id + ".json");
    private static string Ext(string format) => format == "adis" ? "xml" : "json";

    private void WriteMeta(CardMeta m) =>
        File.WriteAllText(Path.Combine(_cards, m.Id + ".meta.json"), JsonSerializer.Serialize(m, Json), new UTF8Encoding(false));

    /// <summary>Идентификатор, безопасный для имени файла.</summary>
    public static string Safe(string id)
    {
        var s = Regex.Replace(id.Trim(), @"[^\p{L}\p{Nd}_\-]", "_");
        return s.Length == 0 ? "card" : s.Length > 80 ? s[..80] : s;
    }
}
