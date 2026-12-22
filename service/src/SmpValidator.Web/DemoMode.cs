using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using SmpValidator.Core;

namespace SmpValidator.Web;

public interface ICards
{
    CardStore.UploadResult Upload(string fileName, byte[] bytes);
    (string Content, string FileName, string ContentType)? GetFile(string id, bool original = false);
    bool Delete(string id);
    IEnumerable<CardMeta> List();
    CardMeta? ReadMeta(string id);
    JsonObject? GetCard(string id);
    JsonObject? SaveCard(string id, JsonObject edited);
    bool SetStatus(string id, string status);
    bool Reset(string id);
    LabelRecord? GetLabel(string id);
    void SaveLabel(string id, LabelRecord label);
}

public sealed class CardSession(ICards cards)
{
    public ICards Cards { get; set; } = cards;
    public ConcurrentDictionary<string, (DateTime Updated, ValidationReport Report)> Reports { get; } = new();
    public DateTime LastUse { get; set; } = DateTime.UtcNow;
}

// Only the immutable examples are shared. Edits and annotations never reach CardStore.
internal sealed class DemoCards : ICards
{
    readonly Dictionary<string, CardMeta> meta = new();
    readonly Dictionary<string, JsonObject> originals = new(), edits = new();
    readonly Dictionary<string, LabelRecord> labels = new();

    readonly Dictionary<string,string> originalXml = new(), editedXml = new();

    public CardStore.UploadResult Upload(string fileName, byte[] bytes)
    {
        var name = Path.GetFileName(fileName);
        if (meta.Keys.Count(k => k.StartsWith("USER-", StringComparison.Ordinal)) >= DemoInput.CardLimit)
            return new(name, null, "error", "Лимит 5 карт. Удалите одну из своих загрузок.", null);
        try
        {
            var (card, xml) = DemoInput.Parse(name, bytes);
            // Never use a supplied id for storage or for the shared example cache.
            var id = "USER-" + Guid.NewGuid().ToString("N")[..16];
            card["id"] = id;
            card.Remove("synthetic");
            if (string.IsNullOrWhiteSpace(CardPath.AsString(card["title"]))) card["title"] = name;
            if (!DemoInput.Valid(card)) throw new InvalidDataException();
            var now = DateTime.UtcNow;
            originals.Add(id, card);
            if (xml != null) originalXml[id] = xml;
            meta.Add(id, new CardMeta { Id = id, Format = xml == null ? "json" : "adis", FileName = name,
                UploadedAt = now, UpdatedAt = now });
            return new(name, id, "added", null, CardPath.AsString(card["title"]));
        }
        catch (Exception)
        {
            return new(name, null, "error", "Проверьте структуру JSON или XML АДИС и длину полей.", null);
        }
    }

    public (string Content, string FileName, string ContentType)? GetFile(string id, bool original = false)
    {
        if (!meta.ContainsKey(id)) return null;
        if (originalXml.TryGetValue(id, out var xml))
            return (original ? xml : editedXml.GetValueOrDefault(id) ?? xml, id + ".xml", "application/xml; charset=utf-8");
        var card = original ? originals[id] : GetCard(id)!;
        return (card.ToJsonString(CardValidator.Json), id + ".json", "application/json; charset=utf-8");
    }

    public bool Delete(string id)
    {
        if (!meta.Remove(id)) return false;
        originals.Remove(id);
        edits.Remove(id);
        labels.Remove(id);
        originalXml.Remove(id);
        editedXml.Remove(id);
        return true;
    }

    public DemoCards(IReadOnlyDictionary<string, string> examples)
    {
        foreach (var (file, text) in examples)
        {
            var card = JsonNode.Parse(text)!.AsObject();
            var id = card["id"]!.GetValue<string>();
            originals.Add(id, card);
            meta.Add(id, new CardMeta { Id = id, FileName = file, Format = "json", UploadedAt = DateTime.UnixEpoch, UpdatedAt = DateTime.UnixEpoch });
        }
    }

    public IEnumerable<CardMeta> List() => meta.Values;
    public CardMeta? ReadMeta(string id) => meta.GetValueOrDefault(id);
    public JsonObject? GetCard(string id) => edits.GetValueOrDefault(id) ?? originals.GetValueOrDefault(id);
    public LabelRecord? GetLabel(string id) => labels.GetValueOrDefault(id);
    public void SaveLabel(string id, LabelRecord label) => labels[id] = label;

    public JsonObject? SaveCard(string id, JsonObject edited)
    {
        if (ReadMeta(id) is not { } m) return null;
        edited["id"] = id;
        if (originalXml.TryGetValue(id, out var xml))
        {
            var doc = DemoInput.Xml(editedXml.GetValueOrDefault(id) ?? xml);
            AdisCard.Apply(doc, edited);
            var result = doc.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
            if (System.Text.Encoding.UTF8.GetByteCount(result) > DemoInput.FileLimit) throw new InvalidDataException();
            edited = AdisCard.ToCard(DemoInput.Xml(result));
            edited["id"] = id;
            if (!DemoInput.Valid(edited)) throw new InvalidDataException();
            editedXml[id] = result;
        }
        if (id.StartsWith("DEMO-", StringComparison.Ordinal)) edited["synthetic"] = true;
        else edited.Remove("synthetic");
        m.Edits++;
        m.UpdatedAt = DateTime.UtcNow;
        m.BrigadeStatus = "edited";
        return edits[id] = edited;
    }

    public bool SetStatus(string id, string status)
    {
        if (ReadMeta(id) is not { } m) return false;
        m.BrigadeStatus = status;
        m.SentAt = DateTime.UtcNow;
        return true;
    }

    public bool Reset(string id)
    {
        if (ReadMeta(id) is not { } m) return false;
        edits.Remove(id);
        editedXml.Remove(id);
        m.Edits = 0;
        m.SentAt = null;
        m.UpdatedAt = DateTime.UtcNow;
        m.BrigadeStatus = "new";
        return true;
    }
}

internal sealed class DemoMode : IDisposable
{
    const string Cookie = "__Host-smp-demo";
    readonly Dictionary<string, CardSession> sessions = new();
    readonly TimeSpan idle;
    readonly Timer cleanup;
    readonly FixedWindowRateLimiter budget = new(new()
    {
        PermitLimit = 90, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
    });
    // One active API request bounds CPU work and serializes edits on the single-core VPS.
    readonly ConcurrencyLimiter gate = new(new()
    {
        PermitLimit = 1, QueueLimit = 6, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });
    public SortedDictionary<string,string> Examples { get; } = new(StringComparer.Ordinal);

    public DemoMode(string directory, int minutes)
    {
        idle = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 30));
        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            var text = File.ReadAllText(file);
            var card = JsonNode.Parse(text)!;
            if (card["synthetic"]?.GetValue<bool>() != true ||
                card["id"]?.GetValue<string>() != $"DEMO-{Path.GetFileName(file)[..2]}")
                throw new InvalidDataException("Expected a synthetic demo card");
            Examples.Add(Path.GetFileName(file), text);
        }
        if (Examples.Count != 10) throw new InvalidDataException("Expected 10 demo cards");
        cleanup = new Timer(_ => Expire(), null, idle, TimeSpan.FromMinutes(1));
    }

    void Expire()
    {
        lock (sessions)
        {
            var cutoff = DateTime.UtcNow - idle;
            foreach (var key in sessions.Where(p => p.Value.LastUse <= cutoff).Select(p => p.Key).ToArray())
                sessions.Remove(key);
        }
    }

    CardSession? Resolve(HttpContext context)
    {
        lock (sessions)
        {
            Expire();
            if (context.Request.Cookies[Cookie] is { } key && sessions.TryGetValue(key, out var current))
            {
                current.LastUse = DateTime.UtcNow;
                return current;
            }
            if (sessions.Count >= 24) return null;
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            context.Response.Cookies.Append(Cookie, id, new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/"
            });
            return sessions[id] = new CardSession(new DemoCards(Examples));
        }
    }

    static bool Allowed(string method, string? route) => (method, route) switch
    {
        ("GET", "/api/health" or "/api/model" or "/api/rules" or "/api/samples" or "/api/samples/{**file}"
            or "/api/store/cards" or "/api/store/cards/{id}" or "/api/markup/{id}" or "/api/dataset/stats"
            or "/api/store/cards/{id}/file" or "/api/dataset/export") => true,
        ("DELETE", "/api/store/cards/{id}") => true,
        ("POST", "/api/store/upload" or "/api/cards/validate-file" or "/api/demo/reset") => true,
        ("POST", "/api/cards/validate" or "/api/store/cards/{id}/send" or "/api/store/cards/{id}/reset") => true,
        ("PUT", "/api/store/cards/{id}" or "/api/markup/{id}") => true,
        _ => false
    };

    static async Task Busy(HttpContext c)
    {
        c.Response.StatusCode = 429;
        await c.Response.WriteAsJsonAsync(new { error = "Демо занято. Повторите запрос позже." });
    }

    public async Task Invoke(HttpContext c, RequestDelegate next)
    {
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers["X-Frame-Options"] = "DENY";
        c.Response.Headers["X-Content-Type-Options"] = "nosniff";
        var route = (c.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        if (route == "/mode.js" || c.GetEndpoint() == null) { await next(c); return; }
        if (!Allowed(c.Request.Method, route) || c.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site")
        {
            c.Response.StatusCode = 403;
            return;
        }
        if (route is "/api/store/upload" or "/api/cards/validate-file")
        {
            var size = c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (size is { IsReadOnly: false }) size.MaxRequestBodySize = DemoInput.RequestLimit;
        }
        using var token = budget.AttemptAcquire();
        if (!token.IsAcquired) { await Busy(c); return; }
        using var lease = await gate.AcquireAsync(1, c.RequestAborted);
        if (!lease.IsAcquired) { await Busy(c); return; }
        if (route!.StartsWith("/api/store/") || route.StartsWith("/api/markup/") || route is "/api/dataset/stats" or "/api/dataset/export" or "/api/demo/reset")
        {
            var session = Resolve(c);
            if (session == null) { await Busy(c); return; }
            c.Items[typeof(CardSession)] = session;
        }
        await next(c);
    }

    public void Dispose() { cleanup.Dispose(); budget.Dispose(); gate.Dispose(); }
}
