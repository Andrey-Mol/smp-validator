using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SmpValidator.Ai;
using SmpValidator.Core;

namespace SmpValidator.Web;

/// <summary>
/// Держит загруженную модель и позволяет заменить её без перезапуска сервиса:
/// после переобучения новые model.onnx / vocab.txt кладут в папку модели и вызывают перезагрузку.
/// </summary>
public sealed class AnalyzerHolder : IMedicalTextAnalyzer
{
    private readonly AiOptions _options;
    private OnnxMedicalTextAnalyzer? _current;

    public string Status { get; private set; } = "not loaded";
    public DateTime? LoadedAt { get; private set; }
    public JsonObject Info { get; private set; } = new();
    public bool Loaded => _current is not null;

    public AnalyzerHolder(AiOptions options) { _options = options; }

    /// <summary>Загружает модель из папки; при ошибке оставляет прежнюю модель.</summary>
    public bool Reload()
    {
        try
        {
            var fresh = new OnnxMedicalTextAnalyzer(_options);
            var old = Interlocked.Exchange(ref _current, fresh);
            // старую сессию закрываем с задержкой, чтобы не оборвать идущие запросы
            if (old is not null) _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => old.Dispose());
            LoadedAt = DateTime.Now;
            Status = "loaded";
            Info = ReadInfo();
            return true;
        }
        catch (Exception ex)
        {
            Status = (_current is null ? "unavailable: " : "reload failed, previous model kept: ") + ex.Message;
            return false;
        }
    }

    public AiAnalysis Analyze(string complaints, string anamnesis, string? epidAnamnesis = null) =>
        (_current ?? throw new InvalidOperationException("Модель не загружена")).Analyze(complaints, anamnesis, epidAnamnesis);

    private JsonObject ReadInfo()
    {
        var info = new JsonObject();
        var modelPath = Path.Combine(_options.ModelDirectory, "model.onnx");
        var fi = new FileInfo(modelPath);
        info["file"] = "model.onnx";
        info["sizeMb"] = Math.Round(fi.Length / 1048576.0, 1);
        info["modified"] = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
        using (var s = fi.OpenRead()) info["sha256"] = Convert.ToHexString(SHA256.HashData(s))[..12].ToLowerInvariant();
        // сведения об обучении пишет скрипт ml/retrain.py
        var meta = Path.Combine(_options.ModelDirectory, "model_info.json");
        if (File.Exists(meta))
            try { info["training"] = JsonNode.Parse(File.ReadAllText(meta)); } catch { /* необязательный файл */ }
        return info;
    }
}
