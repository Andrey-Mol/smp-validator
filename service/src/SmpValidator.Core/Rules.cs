using System.Text.Json.Serialization;

namespace SmpValidator.Core;

/// <summary>
/// Декларативное правило проверки карты (rules.json).
/// Правило применяется, если выполнены условия When (все или любое — WhenLogic)
/// и не выполнено ни одно исключение Unless. Тогда выполняется проверка Check;
/// если проверка не пройдена — формируется нарушение с текстом Message.
/// </summary>
public class Rule
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Пункт исходного перечня требований (например, «Кунгурская ССМП, п. 4»).</summary>
    public string? Source { get; set; }
    public Severity Severity { get; set; } = Severity.Error;
    public string Message { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string WhenLogic { get; set; } = "All";
    public List<Condition> When { get; set; } = new();
    public List<Condition> Unless { get; set; } = new();
    public Check Check { get; set; } = new();

    public bool UsesAi => When.Concat(Unless).Any(c => c.Path.StartsWith("ai.", StringComparison.OrdinalIgnoreCase));
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Op
{
    Exists, NotExists, Equals, NotEquals, In, StartsWith, InMkbRange, Contains,
    LessThan, GreaterThan, IsTrue, IsFalse
}

/// <summary>Условие: значение по пути Path сравнивается со списком Values оператором Op.</summary>
public class Condition
{
    public string Path { get; set; } = "";
    public Op Op { get; set; }
    public List<string> Values { get; set; } = new();
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CheckType
{
    /// <summary>Все поля Paths заполнены.</summary>
    Required,
    /// <summary>Хотя бы одно из полей Paths заполнено.</summary>
    RequiredAny,
    /// <summary>Ни одно значение по Paths[0] не содержит подстрок Values.</summary>
    NotContains,
    /// <summary>Хотя бы одно значение по Paths[0] содержит одну из подстрок Values.</summary>
    Contains,
    /// <summary>Значение Paths[0] входит в Values.</summary>
    InSet,
    /// <summary>Значение Paths[0] не начинается ни с одного из Values.</summary>
    NotStartsWith,
    /// <summary>Значение Paths[0] (код МКБ) попадает в один из диапазонов Values.</summary>
    InMkbRange,
    /// <summary>Моменты времени Paths идут в неубывающем порядке (пустые пропускаются).</summary>
    TimeOrder,
    /// <summary>У каждого элемента массива Paths[0] заполнены поля Fields; числовые поля &gt; 0.</summary>
    EachItemFilled,
    /// <summary>Препарат Values[0] из массива Paths[0] присутствует и его доза (Fields[0]) равна Number.</summary>
    ItemDoseEquals,
    /// <summary>Элементов массива Paths[0], название которых содержит Values, не меньше Number.</summary>
    ItemCountAtLeast,
    /// <summary>Всегда нарушено: само выполнение условий When и есть ошибка.</summary>
    Fail
}

public class Check
{
    public CheckType Type { get; set; }
    public List<string> Paths { get; set; } = new();
    public List<string> Values { get; set; } = new();
    public List<string> Fields { get; set; } = new();
    public double? Number { get; set; }
    /// <summary>Для проверок элементов массива: учитывать только элементы с полем kind из этого списка
    /// (элементы без kind учитываются всегда).</summary>
    public List<string> ItemKinds { get; set; } = new();
}

public class RuleSet
{
    public string Name { get; set; } = "";
    /// <summary>Коды результата вызова, при которых карта не проверяется (безрезультатные вызовы).</summary>
    public List<string> InconclusiveResults { get; set; } = new();
    public List<Rule> Rules { get; set; } = new();
}
