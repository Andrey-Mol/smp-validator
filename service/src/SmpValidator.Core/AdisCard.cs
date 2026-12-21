using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace SmpValidator.Core;

/// <summary>
/// Карта вызова в формате выгрузки АДИС (XML, корень &lt;ROOT VERSION="1.2"&gt;).
/// <see cref="ToCard"/> переводит XML во внутреннюю JSON-карту, по которой работают правила и нейросеть;
/// <see cref="Apply"/> записывает правки внутренней карты обратно в тот же XML, не трогая остальные поля.
/// </summary>
public static class AdisCard
{
    // Пункты карты, которые читаются и правятся
    private const string Complaints = "П20_ЖАЛОБЫ", Anamnesis = "П21_АНАМНЕЗ", Objective = "П22_ОБЪЕКТИВНЫЕ_ДАННЫЕ",
        MainDiagnosis = "П23_ОСНОВНОЙ_ДИАГНОЗ", Complication = "П24_ОСЛОЖНЕНИЕ", Result = "П35_РЕЗУЛЬТАТ_ВЫЕЗДА",
        Times = "П4_ВРЕМЯ", HelpScene = "П26_ОКАЗАННАЯ_ПОМОЩЬ_НА_МЕСТЕ_ВЫЗОВА", HelpCar = "П27_ОКАЗАННАЯ_ПОМОЩЬ_В_АВТОМОБИЛЕ_СМП";

    /// <summary>Времена вызова: ключ внутренней карты → элемент П4.</summary>
    public static readonly (string Key, string Element, string Title)[] TimeFields =
    {
        ("accepted", "ПРИЁМА_ВЫЗОВА", "Приём вызова"),
        ("transferred", "ПЕРЕДАЧИ_БРИГАДЕ_СМП", "Передача бригаде"),
        ("departure", "ВЫЕЗДА_НА_ВЫЗОВ", "Выезд"),
        ("arrival", "ПРИБЫТИЯ_НА_МЕСТО_ВЫЗОВА", "Прибытие на место"),
        ("transportStart", "НАЧАЛО_ТРАНСПОРТИРОВКИ", "Начало транспортировки"),
        ("hospitalArrival", "ПРИБЫТИЯ_В_МЕДИЦИНСКУЮ_ОРГАНИЗАЦИЮ", "Прибытие в медорганизацию"),
        ("completed", "ОКОНЧАНИЯ_ВЫЗОВА", "Окончание вызова"),
        ("returned", "ВОЗВРАЩЕНИЯ_НА_СТАНЦИЮ", "Возвращение на станцию"),
    };

    private static readonly string[] AxisAttrs =
    {
        "НОРМАЛЬНАЯ", "ВЕРТИКАЛЬНАЯ", "ПОЛУВЕРТИКАЛЬНАЯ", "ГОРИЗОНТАЛЬНАЯ", "ПОЛУГОРИЗОНТАЛЬНАЯ",
        "ОТКЛОНЕНИЕ_ВПРАВО", "ОТКЛОНЕНИЕ_РЕЗКО_ВПРАВО", "ОТКЛОНЕНИЕ_ВЛЕВО", "ОТКЛОНЕНИЕ_РЕЗКО_ВЛЕВО"
    };

    /// <summary>Положение ЭКГ ось и ритм — как в XML, но в нижнем регистре и с пробелами.</summary>
    public static readonly string[] AxisValues = AxisAttrs.Select(a => a.ToLowerInvariant().Replace('_', ' ')).ToArray();

    private static readonly (string Key, string Element)[] EcgSlots =
        { ("before", "ЭКГ_ДО_ОКАЗАНИЯ_ПОМОЩИ"), ("after", "ЭКГ_ПОСЛЕ_ОКАЗАНИЯ_ПОМОЩИ") };

    // ---------------------------------------------------------------- чтение

    /// <summary>Похоже ли содержимое файла на карту АДИС.</summary>
    public static bool LooksLikeAdis(string text)
    {
        var t = text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        return t.StartsWith("<", StringComparison.Ordinal) && t.Contains("<ROOT", StringComparison.Ordinal);
    }

    public static XDocument Parse(string xml) => XDocument.Parse(xml.TrimStart('\uFEFF'), LoadOptions.PreserveWhitespace);

    /// <summary>Читает текст файла: UTF-8, а если он не декодируется — Windows-1251 (старые выгрузки).</summary>
    public static string DecodeFile(byte[] bytes)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1251).GetString(bytes);
        }
    }

    /// <summary>Идентификатор карты: номер по журналу (NGOD) и номер вызова (NUMV).</summary>
    public static string Id(XDocument doc)
    {
        var r = doc.Root!;
        var ngod = (string?)r.Attribute("NGOD");
        var numv = (string?)r.Attribute("NUMV");
        var date = ((string?)r.Attribute("DT_CALL") ?? "").Replace(".", "");
        return string.IsNullOrEmpty(ngod) ? $"{date}-{numv}" : $"{ngod}-{numv}";
    }

    public static JsonObject ToCard(XDocument doc)
    {
        var root = doc.Root ?? throw new InvalidDataException("Пустой XML");
        if (root.Name.LocalName != "ROOT") throw new InvalidDataException("Это не карта АДИС: корневой элемент не ROOT");
        var callDate = ParseDate((string?)root.Attribute("DT_CALL"));

        var card = new JsonObject
        {
            ["id"] = Id(doc),
            ["format"] = "adis",
            ["callNumber"] = (string?)root.Attribute("NUMV"),
            ["callDate"] = (string?)root.Attribute("DT_CALL"),
        };

        var brigade = root.Element("П1_МЕДИЦИНСКИЕ_РАБОТНИКИ")?.Element("БРИГАДА");
        card["brigade"] = new JsonObject
        {
            ["number"] = (string?)brigade?.Attribute("НОМЕР"),
            ["profile"] = (string?)brigade?.Attribute("РАСШИФРОВКА"),
        };

        var p = root.Element("П6_СВЕДЕНИЯ_О_БОЛЬНОМ");
        var ageEl = p?.Element("ВОЗРАСТ");
        double? age = Num(ageEl?.Value);
        var ageType = ((string?)ageEl?.Attribute("ТИП") ?? "ЛЕТ").ToUpperInvariant();
        if (age is not null && !ageType.StartsWith("ЛЕТ") && !ageType.StartsWith("ГОД")) age = 0; // месяцы, дни
        var sex = p?.Element("ПОЛ");
        var preg = root.Element(Anamnesis)?.Element("БЕРЕМЕННОСТЬ");
        card["patient"] = new JsonObject
        {
            ["lastName"] = Txt(p?.Element("ФАМИЛИЯ")),
            ["firstName"] = Txt(p?.Element("ИМЯ")),
            ["middleName"] = Txt(p?.Element("ОТЧЕСТВО")),
            ["birthDate"] = Txt(p?.Element("ДАТА_РОЖДЕНИЯ")),
            ["age"] = age is null ? null : JsonValue.Create(age.Value),
            ["sex"] = IsTrue(sex, "МУЖСКОЙ") ? "M" : IsTrue(sex, "ЖЕНСКИЙ") ? "F" : null,
            ["pregnant"] = IsTrue(preg, "ДА") ? true : IsTrue(preg, "НЕТ") ? false : null,
        };

        var reason = root.Element("П12_ПОВОД_К_ВЫЗОВУ");
        card["reason"] = new JsonObject { ["code"] = Attr(reason, "КОД"), ["text"] = Attr(reason, "РАСШИФРОВКА") };

        var dx = root.Element(MainDiagnosis);
        var cx = root.Element(Complication);
        card["diagnosis"] = new JsonObject
        {
            ["main"] = Attr(dx?.Element("ДИАГНОЗ_МКБ10"), "КОД"),
            ["mainText"] = Txt(dx?.Element("ДИАГНОЗ_ОПИСАНИЕ")) ?? Attr(dx?.Element("ДИАГНОЗ_МКБ10"), "РАСШИФРОВКА"),
            ["second"] = Attr(cx, "КОД"),
            ["secondText"] = Txt(cx?.Element("ОСЛОЖНЕНИЕ_ОПИСАНИЕ")) ?? Attr(cx, "РАСШИФРОВКА"),
        };

        var c = root.Element(Complaints);
        card["complaints"] = c?.Nodes().OfType<XText>().Aggregate("", (s, t) => s + t.Value).Trim() ?? "";
        card["vash"] = Attr(c, "ВАШ");
        card["painNature"] = Attr(c, "ХАРАКТЕР_БОЛИ");
        card["painLocalization"] = Attr(c, "ЛОКАЛИЗАЦИЯ_БОЛИ");
        card["painIrradiation"] = Attr(c, "ИРРАДИАЦИЯ_БОЛИ");

        var a = root.Element(Anamnesis);
        card["anamnesis"] = Txt(a?.Element("ОПИСАНИЕ")) ?? "";
        card["epidAnamnesis"] = Txt(a?.Element("ЭПИДАНАМНЕЗ")) ?? "";

        var o = root.Element(Objective);
        var neuro = o?.Element("НЕВРОЛОГИЧЕСКИЙ_ОСМОТР");
        card["localStatus"] = Txt(o?.Element("ЛОКАЛЬНЫЙ_СТАТУС")) ?? "";
        card["otherSymptoms"] = Txt(o?.Element("ДРУГИЕ_СИМПТОМЫ")) ?? "";
        card["lams"] = Txt(neuro?.Element("ОЦЕНКА_СОЗНАНИЯ_ПО_ШКАЛЕ_LAMS"));
        card["gcs"] = Txt(neuro?.Element("ОЦЕНКА_СОЗНАНИЯ_ПО_ШКАЛЕ_ГЛАЗГО"));

        var m = o?.Element("ИЗМЕРЕНИЯ");
        var bp = Txt(m?.Element("АРТЕРИАЛЬНОЕ_ДАВЛЕНИЕ"));
        card["vitals"] = new JsonObject
        {
            ["bp"] = bp,
            ["systolicBp"] = NumNode(bp?.Split('/')[0]),
            ["pulse"] = NumNode(Txt(m?.Element("ПУЛЬС"))),
            ["hr"] = NumNode(Txt(m?.Element("ЧАСТОТА_СЕРДЕЧНЫХ_СОКРАЩЕНИЙ"))),
            ["rr"] = NumNode(Txt(m?.Element("ЧАСТОТА_ДЫХАНИЯ"))),
            ["temperature"] = NumNode(Txt(m?.Element("ТЕМПЕРАТУРА"))),
            ["saturation"] = NumNode(Txt(m?.Element("ПУЛЬСОКСИМЕТРИЯ"))),
            ["glucose"] = NumNode(Txt(m?.Element("ГЛЮКОМЕТРИЯ"))),
        };

        var res = root.Element(Result);
        card["result"] = new JsonObject
        {
            ["code"] = Attr(res, "КОД"),
            ["text"] = Attr(res, "РАСШИФРОВКА"),
            ["hospital"] = Txt(res?.Element("ПРИЕМНОЕ_ОТДЕЛЕНИЕ")),
        };

        // Времена: дата вызова + ЧЧ:ММ; переход через полночь — если время «откатилось» больше чем на 12 часов
        var times = new JsonObject();
        DateTime? prev = null;
        foreach (var (key, el, _) in TimeFields)
        {
            var hm = Txt(root.Element(Times)?.Element(el));
            var t = Combine(callDate, hm, ref prev);
            times[key] = t?.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        }
        card["times"] = times;

        var manip = new JsonArray();
        foreach (var (place, sect) in new[] { ("scene", HelpScene), ("car", HelpCar) })
            foreach (var e in root.Element(sect)?.Elements("МАНИПУЛЯЦИЯ") ?? Enumerable.Empty<XElement>())
                manip.Add(ManipulationToJson(e, place, callDate, times));
        card["manipulations"] = manip;

        var ecg = new JsonArray();
        foreach (var (key, el) in EcgSlots)
        {
            var e = o?.Element(el);
            if (e is null) continue;
            var item = EcgToJson(e, key);
            if (item is not null) ecg.Add(item);
        }
        card["ecg"] = ecg;

        string patientName = string.Join(" ", new[] { "lastName", "firstName", "middleName" }
            .Select(k => CardPath.AsString(card["patient"]![k])).Where(s => !string.IsNullOrEmpty(s)));
        card["title"] = $"Вызов №{card["callNumber"]} от {card["callDate"]}" +
                        (string.IsNullOrEmpty(CardPath.AsString(card["diagnosis"]!["main"])) ? "" : $" — {card["diagnosis"]!["main"]} {card["diagnosis"]!["mainText"]}");
        card["patientName"] = patientName;
        return card;
    }

    private static JsonObject ManipulationToJson(XElement e, string place, DateTime? callDate, JsonObject times)
    {
        string name = Attr(e, "НАЗВАНИЕ") ?? "";
        string unit = Attr(e, "ЕДИНИЦЫ_ИЗМЕРЕНИЯ") ?? "";
        string route = Attr(e, "СПОСОБ_ВВЕДЕНИЯ") ?? "";
        string dose = Attr(e, "ДОЗА") ?? "";
        return new JsonObject
        {
            ["code"] = Attr(e, "КОД"),
            ["name"] = name,
            ["time"] = TimeOfItem(Attr(e, "ВРЕМЯ"), callDate, times),
            ["dose"] = NumNode(dose) ?? (string.IsNullOrEmpty(dose) ? null : JsonValue.Create(dose)),
            ["unit"] = unit,
            ["quantity"] = NumNode(Attr(e, "КОЛИЧЕСТВО")),
            ["route"] = route,
            ["place"] = place,
            ["kind"] = KindOf(name, unit, route, dose),
        };
    }

    /// <summary>
    /// Вид записи раздела «Оказанная помощь». В АДИС медикаменты, манипуляции и расходные материалы
    /// лежат в одном списке; время обязательно только у медикаментов и манипуляций.
    /// </summary>
    public static string KindOf(string name, string unit, string route, string dose)
    {
        var n = name.Trim().ToUpperInvariant();
        if (n.StartsWith("ЭФФЕКТ", StringComparison.Ordinal)) return "note";
        if (!string.IsNullOrWhiteSpace(route) || !string.IsNullOrWhiteSpace(dose)) return "medication";
        var u = unit.Trim().ToUpperInvariant().TrimEnd('.');
        if (u is "МГ" or "МЛ" or "ЕД" or "МКГ" or "Г" or "АМП" or "ТАБ" or "ФЛ") return "medication";
        if (u is "ШТ" or "ПАР" or "УП" or "М") return "consumable";
        return "procedure";
    }

    private static string? TimeOfItem(string? raw, DateTime? callDate, JsonObject times)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTime.TryParseExact(raw.Trim(), new[] { "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var full))
            return full.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        // только часы и минуты — день берём из времени прибытия (манипуляции делают после него)
        var baseTime = CardPath.AsTime(times["arrival"]) ?? callDate;
        DateTime? prev = baseTime;
        var t = Combine(baseTime?.Date, raw, ref prev);
        if (t is not null && baseTime is not null && t < baseTime.Value.AddHours(-12)) t = t.Value.AddDays(1);
        return t?.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
    }

    private static JsonObject? EcgToJson(XElement e, string which)
    {
        var time = Txt(e.Element("ВРЕМЯ_ПРОВЕДЕНИЯ"));
        var r = e.Element("РИТМ");
        string? rhythm = IsTrue(r, "СИНУСОВЫЙ") ? "синусовый" : IsTrue(r, "НЕ_СИНУСОВЫЙ") ? "не синусовый" : null;
        var eos = e.Element("ЭОС");
        string? axis = null;
        for (int i = 0; i < AxisAttrs.Length; i++)
            if (IsTrue(eos, AxisAttrs[i])) { axis = AxisValues[i]; break; }
        var hr = Txt(e.Element("ЧСС"));
        var concl = Txt(e.Element("ЗАКЛЮЧЕНИЕ"));
        if (time is null && rhythm is null && axis is null && hr is null) return null; // ЭКГ не снималась
        DateTime? t = null;
        if (time is not null && DateTime.TryParseExact(time, new[] { "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) t = parsed;
        return new JsonObject
        {
            ["which"] = which,
            ["time"] = t?.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) ?? time,
            ["rhythm"] = rhythm,
            ["axis"] = axis,
            ["hr"] = NumNode(hr),
            ["conclusion"] = concl,
        };
    }

    // ---------------------------------------------------------------- запись правок

    /// <summary>
    /// Записывает в XML значения редактируемых полей внутренней карты. Поля, которых нет во внутренней карте
    /// (адрес, полис, бригада и т. д.), остаются как были.
    /// </summary>
    public static void Apply(XDocument doc, JsonObject card)
    {
        var root = doc.Root!;
        string S(JsonNode? n) => CardPath.AsString(n) ?? "";

        var c = Ensure(root, Complaints);
        SetText(c, S(card["complaints"]));
        c.SetAttributeValue("ВАШ", S(card["vash"]));
        c.SetAttributeValue("ХАРАКТЕР_БОЛИ", S(card["painNature"]));
        c.SetAttributeValue("ЛОКАЛИЗАЦИЯ_БОЛИ", S(card["painLocalization"]));
        c.SetAttributeValue("ИРРАДИАЦИЯ_БОЛИ", S(card["painIrradiation"]));

        var a = Ensure(root, Anamnesis);
        SetText(Ensure(a, "ОПИСАНИЕ"), S(card["anamnesis"]));
        SetText(Ensure(a, "ЭПИДАНАМНЕЗ"), S(card["epidAnamnesis"]));
        if (card["patient"] is JsonObject pat && pat.ContainsKey("pregnant"))
        {
            var preg = Ensure(a, "БЕРЕМЕННОСТЬ");
            var v = pat["pregnant"] is JsonValue pv && pv.TryGetValue(out bool b) ? b : (bool?)null;
            preg.SetAttributeValue("ДА", v == true ? "TRUE" : "FALSE");
            preg.SetAttributeValue("НЕТ", v == false ? "TRUE" : "FALSE");
        }

        var o = Ensure(root, Objective);
        SetText(Ensure(o, "ЛОКАЛЬНЫЙ_СТАТУС"), S(card["localStatus"]));
        SetText(Ensure(o, "ДРУГИЕ_СИМПТОМЫ"), S(card["otherSymptoms"]));
        SetText(Ensure(Ensure(o, "НЕВРОЛОГИЧЕСКИЙ_ОСМОТР"), "ОЦЕНКА_СОЗНАНИЯ_ПО_ШКАЛЕ_LAMS"), S(card["lams"]));

        if (card["vitals"] is JsonObject vit)
        {
            var m = Ensure(o, "ИЗМЕРЕНИЯ");
            void V(string key, string el) { if (vit.ContainsKey(key)) SetText(Ensure(m, el), FormatNum(vit[key])); }
            if (vit.ContainsKey("bp")) SetText(Ensure(m, "АРТЕРИАЛЬНОЕ_ДАВЛЕНИЕ"), S(vit["bp"]));
            V("pulse", "ПУЛЬС"); V("hr", "ЧАСТОТА_СЕРДЕЧНЫХ_СОКРАЩЕНИЙ"); V("rr", "ЧАСТОТА_ДЫХАНИЯ");
            V("temperature", "ТЕМПЕРАТУРА"); V("saturation", "ПУЛЬСОКСИМЕТРИЯ"); V("glucose", "ГЛЮКОМЕТРИЯ");
        }

        if (card["diagnosis"] is JsonObject dx)
        {
            var mkb = Ensure(Ensure(root, MainDiagnosis), "ДИАГНОЗ_МКБ10");
            var main = S(dx["main"]).Trim().ToUpperInvariant();
            if (main != ((string?)mkb.Attribute("КОД") ?? ""))
            {
                mkb.SetAttributeValue("КОД", main); mkb.SetAttributeValue("АДИС_КОД", main);
            }
            if (dx.ContainsKey("mainText"))
            {
                SetText(Ensure(Ensure(root, MainDiagnosis), "ДИАГНОЗ_ОПИСАНИЕ"), S(dx["mainText"]));
                mkb.SetAttributeValue("РАСШИФРОВКА", S(dx["mainText"])); mkb.SetAttributeValue("АДИС_РАСШИФРОВКА", S(dx["mainText"]));
            }
            var cx = Ensure(root, Complication);
            var second = S(dx["second"]).Trim().ToUpperInvariant();
            if (second != ((string?)cx.Attribute("КОД") ?? ""))
            {
                cx.SetAttributeValue("КОД", second); cx.SetAttributeValue("АДИС_КОД", second);
            }
        }

        if (card["result"] is JsonObject res)
        {
            var r = Ensure(root, Result);
            r.SetAttributeValue("КОД", S(res["code"]));
            if (res.ContainsKey("hospital")) SetText(Ensure(r, "ПРИЕМНОЕ_ОТДЕЛЕНИЕ"), S(res["hospital"]));
        }

        if (card["times"] is JsonObject times)
        {
            var t = Ensure(root, Times);
            foreach (var (key, el, _) in TimeFields)
            {
                var dt = CardPath.AsTime(times[key]);
                SetText(Ensure(t, el), dt?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "");
            }
        }

        if (card["manipulations"] is JsonArray manip) ApplyManipulations(root, manip);
        if (card["ecg"] is JsonArray ecg) ApplyEcg(o, ecg);
    }

    private static void ApplyManipulations(XElement root, JsonArray items)
    {
        // Старые записи убираем и пишем заново из карты; атрибуты, которых карта не знает (латинское название,
        // локализация, цель…), переносим из старой записи с тем же кодом и названием.
        var old = new List<XElement>();
        foreach (var sect in new[] { HelpScene, HelpCar })
        {
            var s = root.Element(sect);
            if (s is null) continue;
            var list = s.Elements("МАНИПУЛЯЦИЯ").ToList();
            old.AddRange(list);
            foreach (var e in list) RemoveWithIndent(e);
        }
        foreach (var it in items.OfType<JsonObject>())
        {
            string S(string k) => CardPath.AsString(it[k]) ?? "";
            var place = S("place") == "car" ? HelpCar : HelpScene;
            var sect = Ensure(root, place);
            var prevEl = old.FirstOrDefault(e => (string?)e.Attribute("КОД") == S("code") && (string?)e.Attribute("НАЗВАНИЕ") == S("name"));
            if (prevEl is not null) old.Remove(prevEl);
            var e = new XElement("МАНИПУЛЯЦИЯ", "");   // пустой текст → <МАНИПУЛЯЦИЯ …></МАНИПУЛЯЦИЯ>, как в выгрузке
            foreach (var attr in new[] { "ВРЕМЯ", "КОД", "НАЗВАНИЕ", "ЛАТ_НАЗВАНИЕ", "КОЛИЧЕСТВО", "ЕДИНИЦЫ_ИЗМЕРЕНИЯ",
                                         "СПОСОБ_ВВЕДЕНИЯ", "ЛОКАЛИЗАЦИЯ", "ДОЗА", "ОПИСАНИЕ", "ЦЕЛЬ" })
                e.SetAttributeValue(attr, (string?)prevEl?.Attribute(attr) ?? "");
            var t = CardPath.AsTime(it["time"]);
            e.SetAttributeValue("ВРЕМЯ", t?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "");
            e.SetAttributeValue("КОД", S("code"));
            e.SetAttributeValue("НАЗВАНИЕ", S("name"));
            e.SetAttributeValue("КОЛИЧЕСТВО", FormatNum(it["quantity"]));
            e.SetAttributeValue("ЕДИНИЦЫ_ИЗМЕРЕНИЯ", S("unit"));
            e.SetAttributeValue("СПОСОБ_ВВЕДЕНИЯ", S("route"));
            e.SetAttributeValue("ДОЗА", FormatNum(it["dose"]));
            if (prevEl is null) e.SetAttributeValue("ОПИСАНИЕ", S("name"));
            // новые записи — перед служебными элементами МАНИПУЛЯЦИИ/ОПИСАНИЕ, как в выгрузке
            var anchor = sect.Element("МАНИПУЛЯЦИИ") ?? sect.Element("ОПИСАНИЕ");
            var indent = IndentOf(anchor) ?? "\n    ";
            if (anchor is not null) { anchor.AddBeforeSelf(e); e.AddAfterSelf(new XText(indent)); }
            else sect.Add(e);
        }
    }

    private static void ApplyEcg(XElement objective, JsonArray ecg)
    {
        // в АДИС два места под ЭКГ: до и после оказания помощи; записи без отметки раскладываем по порядку
        var items = ecg.OfType<JsonObject>().ToList();
        var free = new Queue<JsonObject>(items.Where(x => CardPath.AsString(x["which"]) is not ("before" or "after")));
        foreach (var (key, el) in EcgSlots)
        {
            var e = Ensure(objective, el);
            var item = items.FirstOrDefault(x => CardPath.AsString(x["which"]) == key) ?? (free.Count > 0 ? free.Dequeue() : null);
            string S(string k) => CardPath.AsString(item?[k]) ?? "";
            var t = CardPath.AsTime(item?["time"]);
            SetText(Ensure(e, "ВРЕМЯ_ПРОВЕДЕНИЯ"), t?.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) ?? S("time"));
            var r = Ensure(e, "РИТМ");
            r.SetAttributeValue("СИНУСОВЫЙ", S("rhythm") == "синусовый" ? "TRUE" : "FALSE");
            // в АДИС ритм только «синусовый / не синусовый»: любой другой записанный ритм — не синусовый
            r.SetAttributeValue("НЕ_СИНУСОВЫЙ", S("rhythm").Length > 0 && S("rhythm") != "синусовый" ? "TRUE" : "FALSE");
            var eos = Ensure(e, "ЭОС");
            for (int i = 0; i < AxisAttrs.Length; i++)
                eos.SetAttributeValue(AxisAttrs[i], S("axis") == AxisValues[i] ? "TRUE" : "FALSE");
            SetText(Ensure(e, "ЧСС"), FormatNum(item?["hr"]));
            if (item is not null && item.ContainsKey("conclusion")) SetText(Ensure(e, "ЗАКЛЮЧЕНИЕ"), S("conclusion"));
        }
    }

    // ---------------------------------------------------------------- помощники

    private static XElement Ensure(XElement parent, string name)
    {
        var e = parent.Element(name);
        if (e is null) { e = new XElement(name); parent.Add(e); }
        return e;
    }

    private static void SetText(XElement e, string value)
    {
        // меняем только собственный текст элемента, вложенные элементы (если есть) сохраняем
        foreach (var t in e.Nodes().OfType<XText>().ToList()) t.Remove();
        if (value.Length > 0) e.AddFirst(new XText(value));
    }

    private static void RemoveWithIndent(XElement e)
    {
        if (e.PreviousNode is XText ws && string.IsNullOrWhiteSpace(ws.Value)) ws.Remove();
        e.Remove();
    }

    private static string? IndentOf(XElement? e) =>
        e?.PreviousNode is XText ws && string.IsNullOrWhiteSpace(ws.Value) ? ws.Value : null;

    private static string? Txt(XElement? e)
    {
        if (e is null) return null;
        var s = string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
        return s.Length == 0 ? null : s;
    }

    private static string? Attr(XElement? e, string name)
    {
        var s = ((string?)e?.Attribute(name))?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    private static bool IsTrue(XElement? e, string attr) =>
        string.Equals((string?)e?.Attribute(attr), "TRUE", StringComparison.OrdinalIgnoreCase);

    private static double? Num(string? s) =>
        double.TryParse(s?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static JsonNode? NumNode(string? s) => Num(s) is double d ? JsonValue.Create(d) : null;

    private static string FormatNum(JsonNode? n)
    {
        var d = CardPath.AsNumber(n);
        if (d is not null) return d.Value.ToString("0.###", CultureInfo.InvariantCulture);
        return CardPath.AsString(n) ?? "";
    }

    private static DateTime? ParseDate(string? s) =>
        DateTime.TryParseExact(s?.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static DateTime? Combine(DateTime? date, string? hm, ref DateTime? prev)
    {
        if (date is null || string.IsNullOrWhiteSpace(hm)) return null;
        if (!TimeSpan.TryParseExact(hm.Trim(), new[] { @"hh\:mm", @"h\:mm", @"hh\:mm\:ss" }, CultureInfo.InvariantCulture, out var ts))
            return null;
        var t = date.Value.Date + ts;
        if (prev is not null && t < prev.Value.AddHours(-12)) t = t.AddDays(1);
        prev = t;
        return t;
    }
}
