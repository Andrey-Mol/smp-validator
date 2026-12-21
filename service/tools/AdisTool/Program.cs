// Утилита для работы с картами АДИС:
//   to-json <card.xml>                         — показать карту в виде внутреннего JSON
//   roundtrip <card.xml>                       — проверить, что чтение → запись → чтение не меняет карту
//   make-samples <template.xml> <json-dir> <out-dir> — собрать демонстрационные XML-карты из JSON-примеров
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SmpValidator.Core;

var json = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
switch (args.FirstOrDefault())
{
    case "to-json":
        Console.WriteLine(AdisCard.ToCard(Load(args[1])).ToJsonString(json));
        break;
    case "roundtrip":
    {
        var doc = Load(args[1]);
        var a = AdisCard.ToCard(doc);
        AdisCard.Apply(doc, (JsonObject)a.DeepClone());
        var b = AdisCard.ToCard(AdisCard.Parse(doc.ToString(SaveOptions.DisableFormatting)));
        bool same = JsonNode.DeepEquals(a, b);
        Console.WriteLine(same ? "OK: карта не изменилась" : "РАЗЛИЧИЯ:\n" + a.ToJsonString(json) + "\n---\n" + b.ToJsonString(json));
        return same ? 0 : 1;
    }
    case "make-samples":
    {
        Directory.CreateDirectory(args[3]);
        int n = 0;
        foreach (var f in Directory.GetFiles(args[2], "*.json").OrderBy(x => x, StringComparer.Ordinal))
        {
            var src = JsonNode.Parse(File.ReadAllText(f))!.AsObject();
            var doc = Load(args[1]);
            var root = doc.Root!;
            n++;
            root.SetAttributeValue("NUMV", (900 + n).ToString());
            root.SetAttributeValue("NGOD", (540000 + n).ToString());
            var t = CardPath.AsTime(src["times"]?["accepted"]);
            if (t is not null) root.SetAttributeValue("DT_CALL", t.Value.ToString("dd.MM.yyyy"));
            var p = root.Element("П6_СВЕДЕНИЯ_О_БОЛЬНОМ")!;
            var age = CardPath.AsNumber(src["patient"]?["age"]) ?? 40;
            p.Element("ВОЗРАСТ")!.Value = age.ToString("0");
            bool male = CardPath.AsString(src["patient"]?["sex"]) == "M";
            p.Element("ПОЛ")!.SetAttributeValue("МУЖСКОЙ", male ? "TRUE" : "FALSE");
            p.Element("ПОЛ")!.SetAttributeValue("ЖЕНСКИЙ", male ? "FALSE" : "TRUE");
            (string fam, string name, string mid) = male ? ("ТЕСТОВ", "ИВАН", "ПЕТРОВИЧ") : ("ТЕСТОВА", "АННА", "ПЕТРОВНА");
            p.Element("ФАМИЛИЯ")!.Value = fam; p.Element("ИМЯ")!.Value = name; p.Element("ОТЧЕСТВО")!.Value = mid;
            var reason = root.Element("П12_ПОВОД_К_ВЫЗОВУ")!;
            reason.SetAttributeValue("КОД", ""); reason.SetAttributeValue("ДОПОЛНИТЕЛЬНАЯ_ИНФОРМАЦИЯ", "");
            reason.SetAttributeValue("РАСШИФРОВКА", CardPath.AsString(src["title"]) ?? "");
            root.Element("П37_ПРИМЕЧАНИЯ")!.Value = "";
            // поля, которых нет в JSON-примере, очищаем, чтобы не тянуть их из шаблона
            foreach (var k in new[] { "epidAnamnesis", "otherSymptoms", "painNature", "painLocalization", "painIrradiation" })
                if (!src.ContainsKey(k)) src[k] = "";
            if (src["diagnosis"] is JsonObject d) { d.TryAdd("mainText", ""); d.TryAdd("second", ""); }
            if (src["result"] is JsonObject r) r.TryAdd("hospital", "");
            src.TryAdd("ecg", new JsonArray());
            AdisCard.Apply(doc, src);
            var name0 = Path.GetFileNameWithoutExtension(f);
            File.WriteAllText(Path.Combine(args[3], $"{name0}.xml"), doc.Root!.ToString(), new System.Text.UTF8Encoding(false));
        }
        Console.WriteLine($"Создано карт: {n}");
        break;
    }
    default:
        Console.WriteLine("Команды: to-json <xml> | roundtrip <xml> | make-samples <template.xml> <json-dir> <out-dir>");
        return 2;
}
return 0;

static XDocument Load(string path) => AdisCard.Parse(AdisCard.DecodeFile(File.ReadAllBytes(path)));
