using System.Text.Json;
using System.Text.Json.Nodes;
using SmpValidator.Ai;
using SmpValidator.Core;

namespace SmpValidator.Tests;

/// <summary>Подставной анализатор: признаки задаются в тесте, нейросеть не нужна.</summary>
file sealed class StubAnalyzer(params string[] present) : IMedicalTextAnalyzer
{
    public bool Fail { get; init; }
    public AiAnalysis Analyze(string complaints, string anamnesis, string? epidAnamnesis = null)
    {
        if (Fail) throw new InvalidOperationException("модель недоступна");
        var a = new AiAnalysis();
        foreach (var (code, title) in OnnxMedicalTextAnalyzer.Labels)
            a.Features[code] = new AiFeature(code, title, present.Contains(code), present.Contains(code) ? 0.99 : 0.01, new());
        return a;
    }
}

public static class Paths
{
    public static string Web
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "SmpValidator.Web"))) d = d.Parent;
            return Path.Combine(d!.FullName, "src", "SmpValidator.Web");
        }
    }
}

public class MkbTests
{
    [Theory]
    [InlineData("I21.0", "I20.0-I22.8", true)]
    [InlineData("I22.9", "I20.0-I22.8", false)]
    [InlineData("I64", "I60-I64", true)]
    [InlineData("I64.0", "I60-I64", true)]
    [InlineData("I65", "I60-I64", false)]
    [InlineData("J21.9", "J00-J21.9", true)]
    [InlineData("J22", "J00-J21.9", false)]
    [InlineData("I21.2", "I21.2", true)]
    [InlineData("I21.3", "I21.2", false)]
    [InlineData("I21", "I21", true)]
    [InlineData("і10", "I10", false)]          // украинская «і» — не латинская I
    [InlineData("С34.1", "C30-C39", true)]     // кириллическая «С» в коде нормализуется
    [InlineData("S82.2", "S82-S84.8", true)]
    public void InRange(string code, string range, bool expected) => Assert.Equal(expected, Mkb.InRange(code, range));
}

public class RulesTests
{
    private static readonly RuleSet Rules = CardValidator.LoadRules(Path.Combine(Paths.Web, "Config", "rules.json"));

    private static JsonNode Sample(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)))!;

    private static List<string> Ids(string sample, IMedicalTextAnalyzer ai, Action<JsonNode>? patch = null)
    {
        var card = Sample(sample);
        patch?.Invoke(card);
        return new CardValidator(new RulesEngine(Rules), ai).Validate(card).Violations.Select(v => v.RuleId).ToList();
    }

    [Fact]
    public void AllRulesAreWellFormed()
    {
        Assert.Equal(31, Rules.Rules.Count);
        Assert.Equal(Rules.Rules.Count, Rules.Rules.Select(r => r.Id).Distinct().Count());
        Assert.All(Rules.Rules, r => Assert.False(string.IsNullOrWhiteSpace(r.Message)));
    }

    [Fact]
    public void CorrectCardHasNoViolations() => Assert.Empty(Ids("05_correct.json", new StubAnalyzer("pain")));

    [Fact]
    public void MyocardialInfarction()
    {
        var ids = Ids("01_oks.json", new StubAnalyzer("pain"));
        Assert.Contains("R-01", ids);   // боль без ВАШ
        Assert.Contains("R-04", ids);   // нет локального статуса
        Assert.Contains("R-05", ids);   // нет иррадиации
        Assert.Contains("R-19", ids);   // кислород при SpO2 96
        Assert.Contains("R-20", ids);   // одна ЭКГ
        Assert.Contains("R-22", ids);   // аспирин 125 вместо 250
        Assert.DoesNotContain("R-23", ids); // гепарин 4000 — верно
        Assert.DoesNotContain("R-30", ids); // мониторирование есть
    }

    [Fact]
    public void AnalgesicsInRespiratoryInfection_AllowedWhenVomiting()
    {
        Assert.Contains("R-07", Ids("02_orvi_child.json", new StubAnalyzer()));
        Assert.DoesNotContain("R-07", Ids("02_orvi_child.json", new StubAnalyzer("vomiting")));
    }

    [Fact]
    public void ChildWithoutVaccinationData()
    {
        Assert.Contains("R-08", Ids("02_orvi_child.json", new StubAnalyzer("vomiting")));
        Assert.DoesNotContain("R-08", Ids("02_orvi_child.json", new StubAnalyzer("vomiting", "vaccine")));
    }

    [Fact]
    public void OncologyFromAnamnesis()
    {
        var ids = Ids("03_onco_pain.json", new StubAnalyzer("pain", "oncology"));
        Assert.Contains("R-01", ids);
        Assert.Contains("R-03", ids);
        Assert.DoesNotContain("R-02", ids); // диагноз не из рубрики C
    }

    [Fact]
    public void Fracture()
    {
        var ids = Ids("04_fracture.json", new StubAnalyzer("pain"));
        Assert.Contains("R-26", ids); // нет шинирования
        Assert.Contains("R-29", ids); // нет «+»
        Assert.Contains("R-10", ids); // фентанил без времени
        Assert.DoesNotContain("R-01", ids); // ВАШ заполнена
    }

    [Fact]
    public void Stroke()
    {
        var ids = Ids("06_stroke.json", new StubAnalyzer());
        Assert.Contains("R-11", ids); // нет LAMS
        Assert.Contains("R-17", ids); // начало транспортировки раньше прибытия
    }

    [Fact]
    public void InconclusiveCallIsSkipped() =>
        Assert.Empty(Ids("01_oks.json", new StubAnalyzer("pain"), c => c["result"]!["code"] = "03"));

    [Fact]
    public void ResultCodeTwentyEightDropsPainScale() =>
        Assert.DoesNotContain("R-01", Ids("03_onco_pain.json", new StubAnalyzer("pain"), c => c["result"]!["code"] = "28"));

    [Fact]
    public void AiFailureFallsBackToFormalRules()
    {
        var report = new CardValidator(new RulesEngine(Rules), new StubAnalyzer { Fail = true }).Validate(Sample("01_oks.json"));
        Assert.Contains(report.Violations, v => v.RuleId == "SYS-AI");
        Assert.DoesNotContain(report.Violations, v => v.UsesAi && v.RuleId != "SYS-AI");
        Assert.Contains(report.Violations, v => v.RuleId == "R-22");
    }
}

public sealed class ReferenceFactAttribute : FactAttribute
{
    public ReferenceFactAttribute(string reference)
    {
        if (!File.Exists(Path.Combine(Paths.Web, "AiModel", reference)))
            Skip = $"Для сверки с Python нужен AiModel/{reference}";
    }
}

public class TokenizerTests
{
    /// <summary>C#-токенизатор должен давать те же id и смещения, что и BertTokenizerFast при обучении.</summary>
    [ReferenceFact("tokenizer_reference.jsonl")]
    public void MatchesPythonTokenizer()
    {
        var dir = Path.Combine(Paths.Web, "AiModel");
        var tok = new WordPieceTokenizer(Path.Combine(dir, "vocab.txt"));
        int n = 0;
        foreach (var line in File.ReadLines(Path.Combine(dir, "tokenizer_reference.jsonl")))
        {
            var r = JsonNode.Parse(line)!;
            var text = r["text"]!.GetValue<string>();
            var expected = r["ids"]!.AsArray().Select(x => x!.GetValue<int>()).ToList();
            var offsets = r["offsets"]!.AsArray().Select(o => (o![0]!.GetValue<int>(), o[1]!.GetValue<int>())).ToList();
            var got = tok.Encode(text, 512);
            Assert.Equal(expected, got.Select(t => t.Id).ToList());
            for (int i = 1; i < got.Count - 1; i++) Assert.Equal(offsets[i], (got[i].Start, got[i].End));
            n++;
        }
        Console.WriteLine($"токенизатор: совпало текстов {n}");
        Assert.True(n > 0);
    }
}

public class ModelTests
{
    /// <summary>
    /// Сквозная проверка: модель, запущенная из C#, даёт те же вероятности, что и при оценке на Python,
    /// а macro-F1 на тестовой выборке совпадает с отчётом экспорта.
    /// </summary>
    [ReferenceFact("model_reference.jsonl")]
    public void CSharpInferenceMatchesPython()
    {
        var dir = Path.Combine(Paths.Web, "AiModel");
        var refFile = Path.Combine(dir, "model_reference.jsonl");
        using var ai = new OnnxMedicalTextAnalyzer(new AiOptions { ModelDirectory = dir });
        double worst = 0;
        int n = 5;
        int[] tp = new int[n], fp = new int[n], fn = new int[n];
        foreach (var line in File.ReadLines(refFile))
        {
            var r = JsonNode.Parse(line)!;
            var probs = ai.PredictFeatures(r["text"]!.GetValue<string>());
            var expected = r["probs"]!.AsArray().Select(x => x!.GetValue<double>()).ToArray();
            var labels = r["labels"]!.AsArray().Select(x => x!.GetValue<int>()).ToArray();
            for (int j = 0; j < n; j++)
            {
                worst = Math.Max(worst, Math.Abs(probs[j] - expected[j]));
                bool p = probs[j] >= 0.5, y = labels[j] == 1;
                if (p && y) tp[j]++; else if (p) fp[j]++; else if (y) fn[j]++;
            }
        }
        double macro = Enumerable.Range(0, n).Average(j => 2.0 * tp[j] / Math.Max(1, 2 * tp[j] + fp[j] + fn[j]));
        Console.WriteLine($"max |Δp| = {worst:E2}, macro-F1 = {macro:F4}");
        Assert.True(worst < 1e-3, $"расхождение вероятностей {worst}");
        Assert.InRange(macro, 0.71, 0.72);
    }
}
