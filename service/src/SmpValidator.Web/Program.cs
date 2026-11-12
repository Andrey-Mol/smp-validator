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

app.Run();
