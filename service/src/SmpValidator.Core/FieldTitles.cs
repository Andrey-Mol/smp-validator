namespace SmpValidator.Core;

/// <summary>Названия полей карты для сообщений, понятных бригаде.</summary>
public static class FieldTitles
{
    private static readonly Dictionary<string, string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["complaints"] = "Жалобы", ["anamnesis"] = "Анамнез", ["epidAnamnesis"] = "Эпиданамнез",
        ["vash"] = "ВАШ", ["painLocalization"] = "Локализация боли", ["painNature"] = "Характер боли",
        ["painIrradiation"] = "Иррадиация боли", ["localStatus"] = "Локальный статус", ["lams"] = "Шкала LAMS",
        ["diagnosis.main"] = "Основной диагноз", ["diagnosis.second"] = "Осложнение / второй диагноз",
        ["result.code"] = "Результат выезда", ["result.hospital"] = "Медорганизация",
        ["vitals.saturation"] = "SpO₂", ["vitals.systolicBp"] = "АД", ["vitals.glucose"] = "Глюкоза",
        ["times.accepted"] = "Приём вызова", ["times.transferred"] = "Передача бригаде", ["times.departure"] = "Выезд",
        ["times.arrival"] = "Прибытие на место", ["times.transportStart"] = "Начало транспортировки",
        ["times.hospitalArrival"] = "Прибытие в медорганизацию", ["times.completed"] = "Окончание вызова",
        ["times.returned"] = "Возвращение на станцию",
        ["manipulations[].time"] = "время", ["manipulations[].quantity"] = "количество", ["manipulations[].dose"] = "доза",
        ["ecg[].time"] = "время", ["ecg[].rhythm"] = "ритм", ["ecg[].axis"] = "ось", ["ecg[].hr"] = "ЧСС",
        ["ecg.before"] = "ЭКГ до оказания помощи", ["ecg.after"] = "ЭКГ после оказания помощи",
    };

    public static string Of(string path) => Titles.TryGetValue(path, out var t) ? t : path;
}
