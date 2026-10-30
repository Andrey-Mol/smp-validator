using System.Text.Json.Serialization;

namespace SmpValidator.Core;

/// <summary>Серьёзность нарушения.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Severity { Info = 1, Warning = 2, Error = 3 }

/// <summary>Фрагмент текста карты, на основании которого модель сделала вывод.</summary>
/// <param name="Field">Поле карты: complaints, anamnesis или epidAnamnesis.</param>
/// <param name="Start">Смещение начала в символах (UTF-16) внутри поля.</param>
/// <param name="Length">Длина фрагмента.</param>
/// <param name="Text">Сам фрагмент.</param>
/// <param name="Score">Средняя вероятность токенов фрагмента.</param>
public record Evidence(string Field, int Start, int Length, string Text, double Score);

/// <summary>Признак, извлечённый нейросетью из свободного текста.</summary>
public record AiFeature(string Code, string Title, bool Present, double Probability, List<Evidence> Evidence);

/// <summary>Найденное нарушение правила.</summary>
public record Violation(
    string RuleId,
    string Title,
    Severity Severity,
    string Message,
    List<string> Fields,
    bool UsesAi,
    List<Evidence> Evidence)
{
    /// <summary>Точные места ошибки для подсветки в интерфейсе: «vash», «times.arrival», «manipulations[3].time».</summary>
    public List<string> Targets { get; init; } = new();
}

/// <summary>Отчёт о проверке карты.</summary>
public class ValidationReport
{
    public string? CardId { get; set; }
    public bool IsValid => Violations.All(v => v.Severity != Severity.Error);
    public int Errors => Violations.Count(v => v.Severity == Severity.Error);
    public int Warnings => Violations.Count(v => v.Severity == Severity.Warning);
    public List<Violation> Violations { get; set; } = new();
    public List<AiFeature> AiFeatures { get; set; } = new();
    public bool AiAvailable { get; set; }
    public int RulesChecked { get; set; }
    public long ElapsedMs { get; set; }
    public long AiElapsedMs { get; set; }
}

/// <summary>Результат анализа текста нейросетью.</summary>
public class AiAnalysis
{
    public Dictionary<string, AiFeature> Features { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsPresent(string code) => Features.TryGetValue(code, out var f) && f.Present;
}

/// <summary>Анализатор свободного текста карты (реализуется ONNX-моделью).</summary>
public interface IMedicalTextAnalyzer
{
    AiAnalysis Analyze(string complaints, string anamnesis, string? epidAnamnesis = null);
}
