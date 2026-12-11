using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SmpValidator.Ai;
using SmpValidator.Core;
using SmpValidator.Web;

namespace SmpValidator.Tests;

/// <summary>Чтение и запись карт в формате АДИС на реальных (обезличенных тестовых) выгрузках.</summary>
public class AdisCardTests
{
    private static readonly RuleSet Rules = CardValidator.LoadRules(Path.Combine(Paths.Web, "Config", "rules.json"));
    public static string File(string name) => Path.Combine(Paths.Web, "Samples", "adis", name);
    private static XDocument Doc(string name) => AdisCard.Parse(AdisCard.DecodeFile(System.IO.File.ReadAllBytes(File(name))));

    /// <summary>Нейросеть в этих тестах не нужна: признаки задаются явно.</summary>
    private sealed class Stub(params string[] present) : IMedicalTextAnalyzer
    {
        public AiAnalysis Analyze(string c, string a, string? e = null)
        {
            var r = new AiAnalysis();
            foreach (var (code, title) in OnnxMedicalTextAnalyzer.Labels)
                r.Features[code] = new AiFeature(code, title, present.Contains(code), present.Contains(code) ? .99 : .01, new());
            return r;
        }
    }

    private static ValidationReport Check(JsonObject card, params string[] ai) =>
        new CardValidator(new RulesEngine(Rules), new Stub(ai)).Validate(card);

    [Fact]
    public void ReadsRealCard()
    {
        var c = AdisCard.ToCard(Doc("07_seizure_real.xml"));
        Assert.Equal("532150-1112", CardPath.AsString(c["id"]));
        Assert.Equal(59, CardPath.AsNumber(c["patient"]!["age"]));
        Assert.Equal("F", CardPath.AsString(c["patient"]!["sex"]));
        Assert.Equal("G31.2", CardPath.AsString(c["diagnosis"]!["main"]));
        Assert.Equal("G40.9", CardPath.AsString(c["diagnosis"]!["second"]));
        Assert.Equal("11", CardPath.AsString(c["result"]!["code"]));
        Assert.Equal("+ККНД КОМБАЙНОСТРОИТ.5", CardPath.AsString(c["result"]!["hospital"]));
        Assert.StartsWith("сегодня после двухнедельного запоя", CardPath.AsString(c["anamnesis"]));
        Assert.Equal(180, CardPath.AsNumber(c["vitals"]!["systolicBp"]));
        Assert.Equal("2026-12-20T18:23:00", CardPath.AsString(c["times"]!["arrival"]));
        Assert.Equal(20, c["manipulations"]!.AsArray().Count);
        var ecg = Assert.Single(c["ecg"]!.AsArray());
        Assert.Equal("before", CardPath.AsString(ecg!["which"]));
        Assert.Equal("синусовый", CardPath.AsString(ecg["rhythm"]));
    }

    [Theory]
    [InlineData("ОБРАБОТКА РУК", "ШТ", "", "", "consumable")]
    [InlineData("ПЕРЧАТКИ МЕД НЕСТ L", "ПАР", "", "", "consumable")]
    [InlineData("ТЕРМОМЕТРИЯ", "", "", "", "procedure")]
    [InlineData("ЭКГ", "100см", "", "", "procedure")]
    [InlineData("ЭФФЕКТ:БЕЗ ИЗМЕНЕНИЯ", "", "", "", "note")]
    [InlineData("Аспирин", "мг", "", "250", "medication")]
    [InlineData("Натрия хлорид 0,9%", "", "в/в", "", "medication")]
    public void ClassifiesHelpItems(string name, string unit, string route, string dose, string kind) =>
        Assert.Equal(kind, AdisCard.KindOf(name, unit, route, dose));

    [Theory]
    [InlineData("07_seizure_real.xml")]
    [InlineData("08_covid_real.xml")]
    [InlineData("01_oks.xml")]
    [InlineData("06_stroke.xml")]
    public void RoundTripKeepsCard(string name)
    {
        var doc = Doc(name);
        var before = AdisCard.ToCard(doc);
        AdisCard.Apply(doc, (JsonObject)before.DeepClone());
        var after = AdisCard.ToCard(AdisCard.Parse(doc.ToString()));
        Assert.True(JsonNode.DeepEquals(before, after));
    }

    [Fact]
    public void RealCardErrorsDisappearAfterBrigadeFixesThem()
    {
        var doc = Doc("07_seizure_real.xml");
        var card = AdisCard.ToCard(doc);
        var rep = Check(card, "seizures");
        Assert.Contains(rep.Violations, v => v.RuleId == "R-10");   // у манипуляций нет времени
        Assert.Contains(rep.Violations, v => v.RuleId == "R-21");   // у ЭКГ нет оси и ЧСС
        var r10 = rep.Violations.First(v => v.RuleId == "R-10");
        Assert.Contains("manipulations[4].time", r10.Targets);       // «ОСМОТР БОЛЬНОГО» — пятая запись
        Assert.DoesNotContain("manipulations[0].time", r10.Targets); // «ОБРАБОТКА РУК» — расходник, не проверяется

        // бригада проставляет время манипуляциям и дозаполняет ЭКГ
        foreach (var m in card["manipulations"]!.AsArray().OfType<JsonObject>())
            if (CardPath.AsString(m["kind"]) is "procedure" or "medication") m["time"] = "2026-12-20T18:40:00";
        var ecg = card["ecg"]![0]!.AsObject();
        ecg["axis"] = "нормальная"; ecg["hr"] = 110;
        AdisCard.Apply(doc, card);

        // карта пересобирается из XML — значит, правки действительно записаны в документ
        var fixedCard = AdisCard.ToCard(AdisCard.Parse(doc.ToString()));
        var rep2 = Check(fixedCard, "seizures");
        Assert.DoesNotContain(rep2.Violations, v => v.RuleId is "R-10" or "R-21");
        Assert.Contains("ВРЕМЯ=\"18:40\"", doc.ToString());
        Assert.Contains("<ЧСС>110</ЧСС>", doc.ToString());
    }

    [Fact]
    public void TimesCrossMidnight()
    {
        var doc = Doc("08_covid_real.xml");
        var t = doc.Root!.Element("П4_ВРЕМЯ")!;
        t.Element("ПРИЁМА_ВЫЗОВА")!.Value = "23:50";
        t.Element("ПЕРЕДАЧИ_БРИГАДЕ_СМП")!.Value = "23:52";
        t.Element("ВЫЕЗДА_НА_ВЫЗОВ")!.Value = "23:55";
        t.Element("ПРИБЫТИЯ_НА_МЕСТО_ВЫЗОВА")!.Value = "00:10";
        t.Element("НАЧАЛО_ТРАНСПОРТИРОВКИ")!.Value = "00:40";
        t.Element("ПРИБЫТИЯ_В_МЕДИЦИНСКУЮ_ОРГАНИЗАЦИЮ")!.Value = "01:00";
        t.Element("ОКОНЧАНИЯ_ВЫЗОВА")!.Value = "01:10";
        t.Element("ВОЗВРАЩЕНИЯ_НА_СТАНЦИЮ")!.Value = "01:30";
        var card = AdisCard.ToCard(doc);
        Assert.Equal("2026-12-21T00:10:00", CardPath.AsString(card["times"]!["arrival"]));
        Assert.DoesNotContain(Check(card).Violations, v => v.RuleId == "R-17");

        // а перепутанные на минуты времена — это ошибка, а не переход через полночь
        t.Element("ВЫЕЗДА_НА_ВЫЗОВ")!.Value = "23:51";
        var bad = Check(AdisCard.ToCard(doc)).Violations.Single(v => v.RuleId == "R-17");
        Assert.Equal(new[] { "times.transferred", "times.departure" }, bad.Targets);
        Assert.Contains("Выезд", bad.Message);
    }

    [Fact]
    public void ReadsWindows1251()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var xml = System.IO.File.ReadAllText(File("08_covid_real.xml"));
        var card = AdisCard.ToCard(AdisCard.Parse(AdisCard.DecodeFile(Encoding.GetEncoding(1251).GetBytes(xml))));
        Assert.Equal("U07.1", CardPath.AsString(card["diagnosis"]!["main"]));
        Assert.Contains("прививта", CardPath.AsString(card["epidAnamnesis"]));
    }
}

public class ModelTextTests
{
    [Fact]
    public void SameTextAsTrainingWhenNoEpidAnamnesis()
    {
        var mt = new ModelText("боль в груди", "ГБ");
        Assert.Equal("Жалобы: боль в груди Анамнез: ГБ", mt.Text);
        Assert.Equal(("complaints", 0), mt.Locate(8, 12));
        Assert.Equal(("anamnesis", 0), mt.Locate(30, 32));
        Assert.Null(mt.Locate(5, 12));   // фрагмент захватывает префикс — не поле
    }

    [Fact]
    public void EpidAnamnesisAppended()
    {
        var mt = new ModelText("кашель", "", "не привита");
        Assert.Equal("Жалобы: кашель Анамнез:  Эпиданамнез: не привита", mt.Text);
        Assert.Equal(mt.Text.IndexOf("не привита"), mt.Offset("epidAnamnesis", 0));
    }
}

/// <summary>Хранилище карт: загрузка, правка бригадой, разметка и выгрузка датасета.</summary>
public class CardStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "smp-store-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void UploadEditResetAndLabel()
    {
        var store = new CardStore(_dir);
        var bytes = System.IO.File.ReadAllBytes(AdisCardTests.File("07_seizure_real.xml"));
        Assert.Equal("added", store.Upload("a.xml", bytes).Status);
        Assert.Equal("updated", store.Upload("a.xml", bytes).Status);   // та же карта (NGOD-NUMV) обновляется
        Assert.Equal("error", store.Upload("x.txt", Encoding.UTF8.GetBytes("просто текст")).Status);

        var card = store.GetCard("532150-1112")!;
        card["localStatus"] = "запах алкоголя изо рта, язык не прикушен.";
        var saved = store.SaveCard("532150-1112", card)!;
        Assert.Equal("запах алкоголя изо рта, язык не прикушен.", CardPath.AsString(saved["localStatus"]));
        Assert.Equal("edited", store.ReadMeta("532150-1112")!.BrigadeStatus);
        Assert.Contains("СОХРАНЕНИЯ=\"1\"", store.GetFile("532150-1112")!.Value.Content);

        var hash = CardStore.TextHash(saved);
        store.SaveLabel("532150-1112", new LabelRecord { TextHash = hash, Labels = new() { ["seizures"] = true } });
        Assert.Equal(hash, store.GetLabel("532150-1112")!.TextHash);

        Assert.True(store.Reset("532150-1112"));
        Assert.Equal("запах алкоголя изо рта.", CardPath.AsString(store.GetCard("532150-1112")!["localStatus"]));
        Assert.Equal("new", store.ReadMeta("532150-1112")!.BrigadeStatus);
    }
}
