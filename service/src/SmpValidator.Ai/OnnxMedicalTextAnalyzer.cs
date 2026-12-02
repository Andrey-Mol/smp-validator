using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SmpValidator.Core;

namespace SmpValidator.Ai;

/// <summary>Настройки нейросетевого анализатора.</summary>
public class AiOptions
{
    /// <summary>Папка с model.onnx, vocab.txt и labels.json.</summary>
    public string ModelDirectory { get; set; } = "AiModel";
    public int IntraOpThreads { get; set; } = 2;
    /// <summary>Порог вероятности признака текста.</summary>
    public float FeatureThreshold { get; set; } = 0.5f;
    /// <summary>Порог вероятности токена-доказательства.</summary>
    public float EvidenceThreshold { get; set; } = 0.5f;
}

/// <summary>
/// Анализ полей «Жалобы», «Анамнез» и «Эпиданамнез» дообученной моделью ruBert-base (ONNX).
/// Выходы модели: features [B,5] — вероятности признаков; token_probs [B,L,5] — вероятности того,
/// что токен входит во фрагмент-доказательство. Длинный текст обрабатывается перекрывающимися окнами.
/// </summary>
public sealed class OnnxMedicalTextAnalyzer : IMedicalTextAnalyzer, IDisposable
{
    public static readonly (string Code, string Title)[] Labels =
    {
        ("pain", "Болевой синдром"),
        ("oncology", "Онкологическое заболевание"),
        ("vaccine", "Сведения о прививках"),
        ("seizures", "Судороги"),
        ("vomiting", "Рвота"),
    };

    private const int Window = 128, Stride = 96;

    private readonly InferenceSession _session;
    private readonly WordPieceTokenizer _tokenizer;
    private readonly AiOptions _options;

    public OnnxMedicalTextAnalyzer(AiOptions options)
    {
        _options = options;
        _tokenizer = new WordPieceTokenizer(Path.Combine(options.ModelDirectory, "vocab.txt"));
        var so = new SessionOptions { IntraOpNumThreads = options.IntraOpThreads, InterOpNumThreads = 1,
                                      GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _session = new InferenceSession(Path.Combine(options.ModelDirectory, "model.onnx"), so);
    }

    public AiAnalysis Analyze(string complaints, string anamnesis, string? epidAnamnesis = null)
    {
        // Модель обучена на тексте «Жалобы: … Анамнез: …» — собираем его так же и помним границы полей.
        var mt = new ModelText(complaints, anamnesis, epidAnamnesis);
        string text = mt.Text;
        var (featProbs, tokens, tokProbs) = Predict(text);
        var analysis = new AiAnalysis();
        for (int j = 0; j < Labels.Length; j++)
        {
            bool present = featProbs[j] >= _options.FeatureThreshold;
            var evidence = present ? Spans(mt, tokens, tokProbs, j) : new List<Evidence>();
            analysis.Features[Labels[j].Code] = new AiFeature(Labels[j].Code, Labels[j].Title, present,
                Math.Round(featProbs[j], 4), evidence);
        }
        return analysis;
    }

    /// <summary>Вероятности признаков для готового текста (используется для оценки качества модели).</summary>
    public float[] PredictFeatures(string text) => Predict(text).feat;

    /// <summary>Прогон модели по окнам; вероятность признака — максимум по окнам, токена — максимум по покрывающим окнам.</summary>
    private (float[] feat, List<Token> tokens, float[,] tokProbs) Predict(string text)
    {
        var tokens = _tokenizer.Tokenize(text);
        int n = Labels.Length;
        var feat = new float[n];
        var tok = new float[tokens.Count, n];
        int body = Window - 2;

        for (int from = 0; ; from += Stride)
        {
            int count = Math.Min(body, tokens.Count - from);
            if (count <= 0 && from > 0) break;
            count = Math.Max(count, 0);
            int len = count + 2;
            var ids = new long[len];
            ids[0] = _tokenizer.ClsId;
            for (int i = 0; i < count; i++) ids[i + 1] = tokens[from + i].Id;
            ids[len - 1] = _tokenizer.SepId;
            var mask = Enumerable.Repeat(1L, len).ToArray();
            var types = new long[len];
            int[] dims = { 1, len };
            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, dims)),
                NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(mask, dims)),
                NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(types, dims)),
            };
            using var results = _session.Run(inputs);
            var f = results.First(r => r.Name == "features").AsTensor<float>();
            var t = results.First(r => r.Name == "token_probs").AsTensor<float>();
            for (int j = 0; j < n; j++) feat[j] = Math.Max(feat[j], f[0, j]);
            for (int i = 0; i < count; i++)
                for (int j = 0; j < n; j++)
                    tok[from + i, j] = Math.Max(tok[from + i, j], t[0, i + 1, j]);
            if (from + count >= tokens.Count) break;
        }
        return (feat, tokens, tok);
    }

    /// <summary>Склеивает соседние токены-доказательства во фрагменты и переводит смещения в координаты поля.</summary>
    private List<Evidence> Spans(ModelText mt, List<Token> tokens, float[,] probs, int label)
    {
        string text = mt.Text;
        var result = new List<Evidence>();
        int i = 0;
        while (i < tokens.Count)
        {
            if (probs[i, label] < _options.EvidenceThreshold) { i++; continue; }
            int s = tokens[i].Start, e = tokens[i].End;
            double sum = probs[i, label]; int k = 1;
            int j = i + 1;
            while (j < tokens.Count && probs[j, label] >= _options.EvidenceThreshold && tokens[j].Start - e <= 1)
            {
                e = tokens[j].End; sum += probs[j, label]; k++; j++;
            }
            i = j;
            // растягиваем до границ слов, чтобы не подсвечивать половину слова
            while (s > 0 && char.IsLetterOrDigit(text[s - 1])) s--;
            while (e < text.Length && char.IsLetterOrDigit(text[e])) e++;
            if (mt.Locate(s, e) is { } loc)
                result.Add(new Evidence(loc.Field, loc.Start, e - s, text[s..e], Math.Round(sum / k, 3)));
        }
        return result;
    }

    public void Dispose() => _session.Dispose();
}
