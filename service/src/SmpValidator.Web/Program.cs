using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmpValidator.Ai;
using SmpValidator.Core;
using SmpValidator.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

string baseDir = AppContext.BaseDirectory;
string Rooted(string p) => Path.IsPathRooted(p) ? p : Path.Combine(baseDir, p);
string rulesPath = Rooted(builder.Configuration["RulesPath"] ?? "Config/rules.json");
string samplesDir = Path.Combine(baseDir, "Samples");
string dataDir = Rooted(builder.Configuration["Data:Directory"] ?? "Data");
string? adminKey = builder.Configuration["Admin:Key"];
var aiOptions = builder.Configuration.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
aiOptions.ModelDirectory = Rooted(aiOptions.ModelDirectory);

var ruleSet = CardValidator.LoadRules(rulesPath);
var engine = new RulesEngine(ruleSet);
// Нейросеть необязательна: без модели сервис работает только на формальных правилах.
var analyzer = new AnalyzerHolder(aiOptions);
analyzer.Reload();
var validator = new CardValidator(engine, analyzer);

var store = new CardStore(dataDir);
// При первом запуске кладём в хранилище демонстрационные карты (XML АДИС из Samples/adis)
if (store.IsEmpty && builder.Configuration.GetValue("Data:SeedSamples", true) && Directory.Exists(Path.Combine(samplesDir, "adis")))
    foreach (var f in Directory.GetFiles(Path.Combine(samplesDir, "adis"), "*.xml").OrderBy(f => f, StringComparer.Ordinal))
        store.Upload(Path.GetFileName(f), File.ReadAllBytes(f));

var reports = new ConcurrentDictionary<string, (DateTime Updated, ValidationReport Report)>();
ValidationReport ReportFor(CardMeta m)
{
    if (reports.TryGetValue(m.Id, out var r) && r.Updated == m.UpdatedAt) return r.Report;
    var rep = validator.Validate(store.GetCard(m.Id)!);
    reports[m.Id] = (m.UpdatedAt, rep);
    return rep;
}

var app = builder.Build();
app.Logger.LogInformation("Правил: {Count}. Нейросеть: {Status}. Данные: {Dir}", ruleSet.Rules.Count, analyzer.Status, dataDir);
app.UseDefaultFiles();
app.UseStaticFiles();

bool AdminOk(HttpRequest r) => string.IsNullOrEmpty(adminKey) || r.Headers["X-Admin-Key"] == adminKey;
static IResult Bad(string error) => Results.BadRequest(new { error });
static async Task<JsonObject?> ReadCard(HttpRequest req)
{
    try
    {
        return await JsonNode.ParseAsync(req.Body, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
    }
    catch (JsonException) { return null; }
}

// ======================================================= проверка карты

app.MapPost("/api/cards/validate", async (HttpRequest req) =>
    await ReadCard(req) is { } card ? Results.Ok(validator.Validate(card)) : Bad("Ожидается JSON-объект карты"));

// Проверка карты из файла: XML АДИС или JSON
app.MapPost("/api/cards/validate-file", async (IFormFile file) =>
{
    if (file.Length == 0) return Bad("Файл пуст");
    if (file.Length > 2_000_000) return Bad("Файл больше 2 МБ");
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms);
    try
    {
        var text = AdisCard.DecodeFile(ms.ToArray());
        JsonObject card = AdisCard.LooksLikeAdis(text)
            ? AdisCard.ToCard(AdisCard.Parse(text))
            : JsonNode.Parse(text, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip })!.AsObject();
        return Results.Ok(new { card, report = validator.Validate(card) });
    }
    catch (Exception ex) { return Bad("Не удалось прочитать карту: " + ex.Message); }
}).DisableAntiforgery();

app.MapPost("/api/ai/analyze", (TextRequest r) =>
    !analyzer.Loaded ? Results.Problem("Нейросеть не загружена: " + analyzer.Status, statusCode: 503)
                     : Results.Ok(analyzer.Analyze(r.Complaints ?? "", r.Anamnesis ?? "", r.EpidAnamnesis).Features.Values));

app.MapGet("/api/rules", () => ruleSet.Rules.Select(r => new
{
    r.Id, r.Title, r.Source, Severity = r.Severity.ToString(), r.UsesAi, r.Message
}));

// Примеры для демонстрационной страницы: JSON-карты и XML АДИС
app.MapGet("/api/samples", () =>
{
    var list = new List<object>();
    if (Directory.Exists(samplesDir))
        foreach (var f in Directory.GetFiles(samplesDir, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".json") || f.EndsWith(".xml")).OrderBy(f => f, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(samplesDir, f).Replace('\\', '/');
            var text = File.ReadAllText(f);
            var title = f.EndsWith(".xml") ? CardPath.AsString(AdisCard.ToCard(AdisCard.Parse(text))["title"]) + " (XML АДИС)"
                                           : JsonNode.Parse(text)?["title"]?.GetValue<string>();
            list.Add(new { file = rel, title = title ?? rel });
        }
    return list;
});

app.MapGet("/api/samples/{**file}", (string file) =>
{
    var path = Path.GetFullPath(Path.Combine(samplesDir, file));
    if (!path.StartsWith(Path.GetFullPath(samplesDir)) || !File.Exists(path)) return Results.NotFound();
    var text = File.ReadAllText(path);
    // XML отдаём уже переведённым во внутреннюю карту — так демо-страница работает с одним форматом
    return path.EndsWith(".xml")
        ? Results.Text(AdisCard.ToCard(AdisCard.Parse(text)).ToJsonString(CardValidator.Json), "application/json; charset=utf-8")
        : Results.Text(text, "application/json; charset=utf-8");
});

// ======================================================= хранилище карт (общее для АРМ разметки и АРМ бригады)

app.MapPost("/api/store/upload", async (HttpRequest req) =>
{
    if (!req.HasFormContentType) return Bad("Ожидается загрузка файлов (multipart/form-data)");
    var form = await req.ReadFormAsync();
    var results = new List<CardStore.UploadResult>();
    foreach (var f in form.Files)
    {
        if (f.Length > 5_000_000) { results.Add(new(f.FileName, null, "error", "Файл больше 5 МБ", null)); continue; }
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms);
        results.Add(store.Upload(f.FileName, ms.ToArray()));
    }
    return Results.Ok(results);
}).DisableAntiforgery();

app.MapGet("/api/store/cards", (bool? withReport) =>
{
    var rows = new List<object>();
    foreach (var m in store.List().OrderByDescending(m => m.UploadedAt).ThenBy(m => m.Id, StringComparer.Ordinal))
    {
        JsonObject? card;
        try { card = store.GetCard(m.Id); } catch { continue; }
        if (card is null) continue;
        var label = store.GetLabel(m.Id);
        ValidationReport? rep = withReport == true ? ReportFor(m) : null;
        rows.Add(new
        {
            m.Id, m.FileName, m.Format, m.UploadedAt, m.UpdatedAt, m.BrigadeStatus, m.Edits, m.SentAt,
            Title = CardPath.AsString(card["title"]),
            PatientName = CardPath.AsString(card["patientName"]),
            Age = CardPath.AsNumber(card["patient"]?["age"]),
            Sex = CardPath.AsString(card["patient"]?["sex"]),
            Diagnosis = CardPath.AsString(card["diagnosis"]?["main"]),
            DiagnosisText = CardPath.AsString(card["diagnosis"]?["mainText"]),
            CallNumber = CardPath.AsString(card["callNumber"]),
            CallDate = CardPath.AsString(card["callDate"]),
            LabelState = LabelState(label, card),
            Errors = rep?.Errors, Warnings = rep?.Warnings,
        });
    }
    return rows;
});

app.MapGet("/api/store/cards/{id}", (string id) =>
{
    var meta = store.ReadMeta(id);
    var card = meta is null ? null : store.GetCard(meta.Id);
    return card is null ? Results.NotFound() : Results.Ok(new { meta, card, report = ReportFor(meta!) });
});

// Сохранение карты из АРМ бригады; в ответе — карта после сохранения и свежий отчёт
app.MapPut("/api/store/cards/{id}", async (string id, HttpRequest req) =>
{
    if (await ReadCard(req) is not { } edited) return Bad("Ожидается JSON-объект карты");
    if (store.ReadMeta(id)?.BrigadeStatus == "sent") return Results.Conflict(new { error = "Карта уже отправлена" });
    JsonObject? card;
    try { card = store.SaveCard(id, edited); }
    catch (Exception ex) { return Bad("Не удалось сохранить карту: " + ex.Message); }
    if (card is null) return Results.NotFound();
    var meta = store.ReadMeta(id)!;
    return Results.Ok(new { meta, card, report = ReportFor(meta) });
});

// Отправка карты: только если нет ошибок (предупреждения допустимы)
app.MapPost("/api/store/cards/{id}/send", (string id) =>
{
    var meta = store.ReadMeta(id);
    if (meta is null) return Results.NotFound();
    var rep = ReportFor(meta);
    if (rep.Errors > 0) return Results.Conflict(new { error = $"В карте остались ошибки: {rep.Errors}", report = rep });
    store.SetStatus(id, "sent");
    return Results.Ok(new { meta = store.ReadMeta(id), report = rep });
});

app.MapPost("/api/store/cards/{id}/reset", (string id) =>
    store.Reset(id) ? Results.Ok(new { meta = store.ReadMeta(id), card = store.GetCard(id) }) : Results.NotFound());

app.MapGet("/api/store/cards/{id}/file", (string id, bool? original) =>
    store.GetFile(id, original == true) is { } f
        ? Results.File(Encoding.UTF8.GetBytes(f.Content), f.ContentType, (original == true ? "исходная_" : "") + f.FileName)
        : Results.NotFound());

app.MapDelete("/api/store/cards/{id}", (string id) => store.Delete(id) ? Results.NoContent() : Results.NotFound());

app.Run();
