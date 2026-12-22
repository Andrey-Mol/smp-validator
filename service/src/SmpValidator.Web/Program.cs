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

bool isDemo = builder.Configuration.GetValue<bool>("Demo:Enabled");
using var demo = isDemo ? new DemoMode(Rooted("DemoCards"), builder.Configuration.GetValue("Demo:IdleMinutes", 30)) : null;
if (isDemo)
{
    aiOptions.IntraOpThreads = 1;
    builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
    {
        options.MemoryBufferThreshold = DemoInput.RequestLimit;
        options.MultipartBodyLengthLimit = DemoInput.RequestLimit;
        options.ValueCountLimit = 8;
    });
    builder.WebHost.ConfigureKestrel(k =>
    {
        k.Limits.MaxRequestBodySize = 16384;
        k.Limits.MaxConcurrentConnections = 32;
        k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
    });
}

var ruleSet = CardValidator.LoadRules(rulesPath);
var engine = new RulesEngine(ruleSet);
// Нейросеть необязательна: без модели сервис работает только на формальных правилах.
var analyzer = new AnalyzerHolder(aiOptions);
analyzer.Reload();
var validator = new CardValidator(engine, analyzer);

var disk = isDemo ? null : new CardStore(dataDir);
// При первом запуске кладём в хранилище демонстрационные карты (XML АДИС из Samples/adis)
if (disk is { IsEmpty: true } && builder.Configuration.GetValue("Data:SeedSamples", true) && Directory.Exists(Path.Combine(samplesDir, "adis")))
    foreach (var f in Directory.GetFiles(Path.Combine(samplesDir, "adis"), "*.xml").OrderBy(f => f, StringComparer.Ordinal))
        disk!.Upload(Path.GetFileName(f), File.ReadAllBytes(f));

var normal = disk == null ? null : new CardSession(disk);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CardSession>(services => normal ??
    (CardSession)services.GetRequiredService<IHttpContextAccessor>().HttpContext!.Items[typeof(CardSession)]!);
// Only unchanged synthetic examples may share an inference result across visitors.
var exampleReports = new Dictionary<string, ValidationReport>();
ValidationReport ReportFor(CardSession session, CardMeta m)
{
    if (isDemo && m.Edits == 0 && m.Id.StartsWith("DEMO-", StringComparison.Ordinal))
    {
        if (!exampleReports.TryGetValue(m.Id, out var original))
            exampleReports[m.Id] = original = validator.Validate(session.Cards.GetCard(m.Id)!);
        return original;
    }
    if (session.Reports.TryGetValue(m.Id, out var r) && r.Updated == m.UpdatedAt) return r.Report;
    var rep = validator.Validate(session.Cards.GetCard(m.Id)!);
    session.Reports[m.Id] = (m.UpdatedAt, rep);
    return rep;
}

var app = builder.Build();
app.Logger.LogInformation("Правил: {Count}. Нейросеть: {Status}. Данные: {Dir}", ruleSet.Rules.Count, analyzer.Status, dataDir);
app.UseRouting();
if (demo != null) app.Use(demo.Invoke);
app.MapGet("/mode.js", (HttpResponse response) =>
{
    response.Headers.CacheControl = "no-store";
    var flag = isDemo ? "true" : "false";
    var hidden = isDemo ? "local-only" : "demo-only";
    return Results.Text($$"""
        window.smpDemo = {{flag}};
        const modeStyle = document.createElement('style');
        modeStyle.textContent = '.{{hidden}} { display: none !important; }';
        document.head.append(modeStyle);
        window.resetDemo = async () => {
            if (!window.smpDemo || !confirm("Восстановить 10 примеров? Все загрузки, правки и разметка этой сессии будут удалены во всех вкладках.")) return;
            try {
                const response = await fetch('/api/demo/reset', { method: 'POST' });
                if (!response.ok) throw new Error();
                window.dispatchEvent(new Event('demo-reset'));
                try { localStorage.setItem('smp-reset', String(Date.now())); } catch { /* storage disabled */ }
            } catch {
                alert('Не удалось сбросить сессию. Попробуйте ещё раз.');
                return;
            }
            location.replace(location.pathname);
        };
        if (window.smpDemo) window.addEventListener('storage', e => {
            if (e.key === 'smp-reset') {
                window.dispatchEvent(new Event('demo-reset'));
                location.replace(location.pathname);
            }
        });
        """, "application/javascript");
});
app.UseDefaultFiles();
app.UseStaticFiles();

bool AdminOk(HttpRequest r) => !string.IsNullOrWhiteSpace(adminKey) && r.Headers["X-Admin-Key"] == adminKey;
static IResult Bad(string error) => Results.BadRequest(new { error });
async Task<JsonObject?> ReadCard(HttpRequest req)
{
    try
    {
        var card = await JsonNode.ParseAsync(req.Body, documentOptions: new()
            { CommentHandling = JsonCommentHandling.Skip, MaxDepth = isDemo ? 10 : 64 }, cancellationToken: req.HttpContext.RequestAborted) as JsonObject;
        if (isDemo && card != null && !DemoInput.Valid(card)) return null;
        return card;
    }
    catch (Exception ex) when (ex is JsonException or ArgumentException) { return null; }
}

// ======================================================= проверка карты

app.MapPost("/api/cards/validate", async (HttpRequest req) =>
    await ReadCard(req) is { } card ? Results.Ok(validator.Validate(card)) : Bad("Ожидается JSON-объект карты"));

// Проверка карты из файла: XML АДИС или JSON
app.MapPost("/api/cards/validate-file", async (IFormFile file) =>
{
    if (isDemo && file.Length > DemoInput.FileLimit) return Bad("Файл больше 64 КиБ");
    if (file.Length == 0) return Bad("Файл пуст");
    if (file.Length > 2_000_000) return Bad("Файл больше 2 МБ");
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms);
    try
    {
        if (isDemo)
        {
            var parsed = DemoInput.Parse(file.FileName, ms.ToArray());
            return Results.Ok(new { card = parsed.Card, report = validator.Validate(parsed.Card) });
        }
        var text = AdisCard.DecodeFile(ms.ToArray());
        JsonObject card = AdisCard.LooksLikeAdis(text)
            ? AdisCard.ToCard(AdisCard.Parse(text))
            : JsonNode.Parse(text, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip })!.AsObject();
        return Results.Ok(new { card, report = validator.Validate(card) });
    }
    catch (Exception ex) { return Bad(isDemo ? "Проверьте формат JSON или XML АДИС и длину полей." : "Не удалось прочитать карту: " + ex.Message); }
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
    if (demo != null)
        return demo.Examples.Select(x => (object)new { file = x.Key, title = JsonNode.Parse(x.Value)!["title"] }).ToList();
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
    if (demo != null)
        return demo.Examples.TryGetValue(file, out var json) ? Results.Text(json, "application/json") : Results.NotFound();
    var path = Path.GetFullPath(Path.Combine(samplesDir, file));
    if (!path.StartsWith(Path.GetFullPath(samplesDir)) || !File.Exists(path)) return Results.NotFound();
    var text = File.ReadAllText(path);
    // XML отдаём уже переведённым во внутреннюю карту — так демо-страница работает с одним форматом
    return path.EndsWith(".xml")
        ? Results.Text(AdisCard.ToCard(AdisCard.Parse(text)).ToJsonString(CardValidator.Json), "application/json; charset=utf-8")
        : Results.Text(text, "application/json; charset=utf-8");
});

// ======================================================= хранилище карт (общее для АРМ разметки и АРМ бригады)

if (demo != null)
    app.MapPost("/api/demo/reset", (CardSession session) =>
    {
        session.Cards = new DemoCards(demo.Examples);
        session.Reports.Clear();
        return Results.NoContent();
    });

app.MapPost("/api/store/upload", async (CardSession session, HttpRequest req) =>
{
    if (!req.HasFormContentType) return Bad("Ожидается загрузка файлов (multipart/form-data)");
    IFormCollection form;
    try { form = await req.ReadFormAsync(req.HttpContext.RequestAborted); }
    catch (InvalidDataException) { return Bad("Проверьте формат и количество файлов."); }
    if (isDemo && form.Files.Count is 0 or > DemoInput.BatchLimit) return Bad("Выберите от 1 до 3 файлов.");
    var results = new List<CardStore.UploadResult>();
    foreach (var f in form.Files)
    {
        if (isDemo && f.Length > DemoInput.FileLimit) { results.Add(new(f.FileName, null, "error", "Файл больше 64 КиБ", null)); continue; }
        if (f.Length > 5_000_000) { results.Add(new(f.FileName, null, "error", "Файл больше 5 МБ", null)); continue; }
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms);
        results.Add(session.Cards.Upload(f.FileName, ms.ToArray()));
    }
    return Results.Ok(results);
}).DisableAntiforgery();

app.MapGet("/api/store/cards", (CardSession session, bool? withReport) =>
{
    var rows = new List<object>();
    foreach (var m in session.Cards.List().OrderByDescending(m => m.UploadedAt).ThenBy(m => m.Id, StringComparer.Ordinal))
    {
        JsonObject? card;
        try { card = session.Cards.GetCard(m.Id); } catch { continue; }
        if (card is null) continue;
        var label = session.Cards.GetLabel(m.Id);
        ValidationReport? rep = withReport == true ? ReportFor(session, m) : null;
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

app.MapGet("/api/store/cards/{id}", (CardSession session, string id) =>
{
    var meta = session.Cards.ReadMeta(id);
    var card = meta is null ? null : session.Cards.GetCard(meta.Id);
    return card is null ? Results.NotFound() : Results.Ok(new { meta, card, report = ReportFor(session, meta!) });
});

// Сохранение карты из АРМ бригады; в ответе — карта после сохранения и свежий отчёт
app.MapPut("/api/store/cards/{id}", async (CardSession session, string id, HttpRequest req) =>
{
    if (await ReadCard(req) is not { } edited) return Bad("Ожидается JSON-объект карты");
    if (session.Cards.ReadMeta(id)?.BrigadeStatus == "sent") return Results.Conflict(new { error = "Карта уже отправлена" });
    JsonObject? card;
    try { card = session.Cards.SaveCard(id, edited); }
    catch (Exception ex) { return Bad(isDemo ? "Проверьте поля и размер карты." : "Не удалось сохранить карту: " + ex.Message); }
    if (card is null) return Results.NotFound();
    var meta = session.Cards.ReadMeta(id)!;
    return Results.Ok(new { meta, card, report = ReportFor(session, meta) });
});

// Отправка карты: только если нет ошибок (предупреждения допустимы)
app.MapPost("/api/store/cards/{id}/send", (CardSession session, string id) =>
{
    var meta = session.Cards.ReadMeta(id);
    if (meta is null) return Results.NotFound();
    var rep = ReportFor(session, meta);
    if (rep.Errors > 0) return Results.Conflict(new { error = $"В карте остались ошибки: {rep.Errors}", report = rep });
    session.Cards.SetStatus(id, "sent");
    return Results.Ok(new { meta = session.Cards.ReadMeta(id), report = rep });
});

app.MapPost("/api/store/cards/{id}/reset", (CardSession session, string id) =>
    session.Cards.Reset(id) ? Results.Ok(new { meta = session.Cards.ReadMeta(id), card = session.Cards.GetCard(id) }) : Results.NotFound());

app.MapGet("/api/store/cards/{id}/file", (CardSession session, string id, bool? original) =>
    session.Cards.GetFile(id, original == true) is { } f
        ? Results.File(Encoding.UTF8.GetBytes(f.Content), f.ContentType, (original == true ? "исходная_" : "") + f.FileName)
        : Results.NotFound());

app.MapDelete("/api/store/cards/{id}", (CardSession session, string id) =>
{
    if (!session.Cards.Delete(id)) return Results.NotFound();
    session.Reports.TryRemove(id, out _);
    return Results.NoContent();
});

// ======================================================= разметка

// Всё для экрана разметки: тексты карты, сохранённая разметка и подсказка нейросети
app.MapGet("/api/markup/{id}", (CardSession session, string id) =>
{
    var meta = session.Cards.ReadMeta(id);
    var card = meta is null ? null : session.Cards.GetCard(meta.Id);
    if (card is null) return Results.NotFound();
    List<AiFeature>? suggestion = null;
    if (isDemo) suggestion = ReportFor(session, meta!).AiFeatures;
    else if (analyzer.Loaded)
        try
        {
            suggestion = analyzer.Analyze(CardPath.AsString(card["complaints"]) ?? "", CardPath.AsString(card["anamnesis"]) ?? "",
                CardPath.AsString(card["epidAnamnesis"])).Features.Values.ToList();
        }
        catch { /* без подсказки */ }
    var label = session.Cards.GetLabel(meta!.Id);
    return Results.Ok(new
    {
        id = meta.Id,
        context = new
        {
            age = CardPath.AsNumber(card["patient"]?["age"]),
            sex = CardPath.AsString(card["patient"]?["sex"]),
            diagnosis = CardPath.AsString(card["diagnosis"]?["main"]),
            diagnosisText = CardPath.AsString(card["diagnosis"]?["mainText"]),
            reason = CardPath.AsString(card["reason"]?["text"]),
        },
        texts = new
        {
            complaints = CardPath.AsString(card["complaints"]) ?? "",
            anamnesis = CardPath.AsString(card["anamnesis"]) ?? "",
            epidAnamnesis = CardPath.AsString(card["epidAnamnesis"]) ?? "",
        },
        labels = OnnxMedicalTextAnalyzer.Labels.Select(l => new { code = l.Code, title = l.Title }),
        label,
        labelState = LabelState(label, card),
        suggestion,
    });
});

app.MapPut("/api/markup/{id}", (CardSession session, string id, LabelRecord label) =>
{
    var card = session.Cards.GetCard(id);
    if (card is null) return Results.NotFound();
    if (label.Labels == null || label.Spans == null || (isDemo && label.Spans.Count > 64))
        return Bad("Проверьте разметку и количество фрагментов.");
    var codes = OnnxMedicalTextAnalyzer.Labels.Select(l => l.Code).ToHashSet();
    var clean = new LabelRecord
    {
        Labels = codes.ToDictionary(c => c, c => label.Labels.TryGetValue(c, out var v) ? v : null),
        Comment = string.IsNullOrWhiteSpace(label.Comment) ? null : label.Comment.Trim(),
        Skipped = label.Skipped,
        LabeledAt = DateTime.Now,
        TextHash = CardStore.TextHash(card),
    };
    foreach (var s in label.Spans)
    {
        if (s == null || s.Field is not ("complaints" or "anamnesis" or "epidAnamnesis")) continue;
        var text = CardPath.AsString(card[s.Field]) ?? "";
        if (!codes.Contains(s.Label) || s.Start < 0 || s.Length <= 0 || s.Start > text.Length - s.Length) continue;
        clean.Spans.Add(s with { Text = text.Substring(s.Start, s.Length) });
        clean.Labels[s.Label] = true;   // отмеченный фрагмент означает, что признак есть
    }
    if (!clean.Skipped && clean.Labels.Values.Any(v => v is null))
        return Bad("Ответьте на все вопросы (да или нет) или пропустите карту");
    session.Cards.SaveLabel(id, clean);
    return Results.Ok(new { label = clean, labelState = LabelState(clean, card) });
});

app.MapGet("/api/dataset/stats", (CardSession session) =>
{
    int total = 0, done = 0, skipped = 0, stale = 0;
    var positives = OnnxMedicalTextAnalyzer.Labels.ToDictionary(l => l.Code, _ => 0);
    foreach (var m in session.Cards.List())
    {
        total++;
        var card = session.Cards.GetCard(m.Id);
        var label = session.Cards.GetLabel(m.Id);
        switch (LabelState(label, card!))
        {
            case "done":
                done++;
                foreach (var (k, v) in label!.Labels) if (v == true) positives[k]++;
                break;
            case "skipped": skipped++; break;
            case "stale": stale++; break;
        }
    }
    return new { total, done, skipped, stale, todo = total - done - skipped - stale, positives };
});

// Размеченный датасет в формате обучения (ml/train.py): text, labels, spans [начало, конец, признак]
app.MapGet("/api/dataset/export", (CardSession session) =>
{
    var sb = new StringBuilder();
    foreach (var m in session.Cards.List().OrderBy(m => m.Id, StringComparer.Ordinal))
    {
        var card = session.Cards.GetCard(m.Id)!;
        var label = session.Cards.GetLabel(m.Id);
        if (LabelState(label, card) != "done") continue;
        var mt = new ModelText(CardPath.AsString(card["complaints"]) ?? "", CardPath.AsString(card["anamnesis"]) ?? "",
                               CardPath.AsString(card["epidAnamnesis"]));
        var spans = new JsonArray();
        foreach (var s in label!.Spans.OrderBy(s => mt.Offset(s.Field, s.Start)))
            if (mt.Offset(s.Field, s.Start) is int st) spans.Add(new JsonArray(st, st + s.Length, s.Label));
        var labels = new JsonObject();
        foreach (var (code, _) in OnnxMedicalTextAnalyzer.Labels) labels[code] = label.Labels.GetValueOrDefault(code) == true ? 1 : 0;
        var row = new JsonObject { ["id"] = m.Id, ["text"] = mt.Text, ["labels"] = labels, ["spans"] = spans, ["source"] = "markup" };
        sb.Append(row.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })).Append('\n');
    }
    return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "application/x-ndjson; charset=utf-8",
        $"dataset_{DateTime.Now:yyyyMMdd_HHmm}.jsonl");
});

// ======================================================= модель

string ModelStatus() => isDemo && !analyzer.Loaded ? "unavailable" : analyzer.Status;
app.MapGet("/api/model", () => new { status = ModelStatus(), loadedAt = analyzer.LoadedAt, info = isDemo ? null : analyzer.Info });

// Перезагрузка модели после переобучения (файлы уже положены в папку модели)
app.MapPost("/api/admin/reload-model", (HttpRequest req) =>
{
    if (!AdminOk(req)) return Results.StatusCode(403);
    bool ok = analyzer.Reload();
    normal!.Reports.Clear();
    return ok ? Results.Ok(new { status = analyzer.Status, info = analyzer.Info })
              : Results.Problem(analyzer.Status, statusCode: 500);
});

app.MapGet("/api/health", () => new { status = "ok", ai = ModelStatus(), rules = ruleSet.Rules.Count, cards = demo?.Examples.Count ?? disk!.List().Count() });

app.Run();

/// <summary>Состояние разметки карты: none, done, skipped, stale (текст карты изменился после разметки).</summary>
static string LabelState(LabelRecord? label, JsonObject card) =>
    label is null ? "none"
    : label.TextHash != CardStore.TextHash(card) ? "stale"
    : label.Skipped ? "skipped"
    : "done";

record TextRequest(string? Complaints, string? Anamnesis, string? EpidAnamnesis);

public partial class Program;
