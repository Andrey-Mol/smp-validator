using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmpValidator.Core;

/// <summary>
/// Сценарий проверки карты: формальные правила + анализ свободного текста нейросетью.
/// Если нейросеть недоступна или упала, проверяются только формальные правила, а в отчёте это отмечается.
/// </summary>
public class CardValidator
{
    private readonly RulesEngine _engine;
    private readonly IMedicalTextAnalyzer? _ai;

    public CardValidator(RulesEngine engine, IMedicalTextAnalyzer? ai)
    {
        _engine = engine;
        _ai = ai;
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static RuleSet LoadRules(string path) =>
        JsonSerializer.Deserialize<RuleSet>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Пустой файл правил");

    public ValidationReport Validate(JsonNode card)
    {
        var sw = Stopwatch.StartNew();
        var report = new ValidationReport { CardId = CardPath.AsString(card["id"]) };

        if (_engine.IsInconclusive(card))
        {
            report.ElapsedMs = sw.ElapsedMilliseconds;
            return report; // безрезультатный вызов — проверять нечего
        }

        AiAnalysis? ai = null;
        if (_ai is not null && _engine.NeedsAi(card))
        {
            var t = Stopwatch.StartNew();
            try
            {
                ai = _ai.Analyze(CardPath.AsString(card["complaints"]) ?? "", CardPath.AsString(card["anamnesis"]) ?? "",
                                 CardPath.AsString(card["epidAnamnesis"]));
                report.AiAvailable = true;
                report.AiFeatures = ai.Features.Values.ToList();
            }
            catch (Exception)
            {
                report.Violations.Add(new Violation("SYS-AI", "Нейросеть недоступна", Severity.Info,
                    "Текст карты не проанализирован нейросетью: проверены только формальные правила.", new(), true, new()));
            }
            report.AiElapsedMs = t.ElapsedMilliseconds;
        }
        else if (_ai is null && _engine.NeedsAi(card))
        {
            report.Violations.Add(new Violation("SYS-AI", "Нейросеть не подключена", Severity.Info,
                "Модель не загружена: проверены только формальные правила.", new(), true, new()));
        }

        report.Violations.AddRange(_engine.Evaluate(card, ai, out int n));
        report.RulesChecked = n;
        report.ElapsedMs = sw.ElapsedMilliseconds;
        return report;
    }
}
