using System.Text.Json.Nodes;

namespace SmpValidator.Core;

/// <summary>Вычисляет правила rules.json над JSON-картой и результатами нейросети.</summary>
public class RulesEngine
{
    private readonly RuleSet _set;

    public RulesEngine(RuleSet set) => _set = set;

    public IReadOnlyList<Rule> Rules => _set.Rules;

    public bool IsInconclusive(JsonNode card) =>
        CardPath.Strings(card, "result.code").Any(c => _set.InconclusiveResults.Contains(c));

    /// <summary>Нужен ли анализ текста нейросетью хотя бы одному правилу, применимому к карте по формальным условиям.</summary>
    public bool NeedsAi(JsonNode card) => _set.Rules.Any(r => r.Enabled && r.UsesAi);

    public List<Violation> Evaluate(JsonNode card, AiAnalysis? ai, out int checkedRules)
    {
        var result = new List<Violation>();
        checkedRules = 0;
        foreach (var rule in _set.Rules.Where(r => r.Enabled))
        {
            if (rule.UsesAi && ai is null) continue; // ИИ недоступен — правило пропускается, а не даёт ложное срабатывание
            bool applies = rule.WhenLogic.Equals("Any", StringComparison.OrdinalIgnoreCase)
                ? rule.When.Count == 0 || rule.When.Any(c => Holds(c, card, ai))
                : rule.When.All(c => Holds(c, card, ai));
            if (!applies || rule.Unless.Any(c => Holds(c, card, ai))) continue;

            checkedRules++;
            var (ok, detail, targets) = Run(rule.Check, card);
            if (ok) continue;

            var evidence = rule.When.Where(c => c.Op == Op.IsTrue && c.Path.StartsWith("ai.", StringComparison.OrdinalIgnoreCase))
                .SelectMany(c => ai!.Features.TryGetValue(c.Path[3..], out var f) ? f.Evidence : new List<Evidence>())
                .ToList();
            result.Add(new Violation(rule.Id, rule.Title, rule.Severity,
                detail is null ? rule.Message : $"{rule.Message} {detail}",
                rule.Check.Paths.ToList(), rule.UsesAi, evidence) { Targets = targets ?? rule.Check.Paths.ToList() });
        }
        return result.OrderByDescending(v => v.Severity).ThenBy(v => v.RuleId, StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ условия

    public static bool Holds(Condition c, JsonNode card, AiAnalysis? ai)
    {
        if (c.Path.StartsWith("ai.", StringComparison.OrdinalIgnoreCase))
        {
            bool present = ai?.IsPresent(c.Path[3..]) ?? false;
            return c.Op switch { Op.IsTrue => present, Op.IsFalse => !present, _ => throw Bad(c) };
        }

        var nodes = CardPath.Resolve(card, c.Path);
        var strings = nodes.Select(CardPath.AsString).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
        var numbers = nodes.Select(CardPath.AsNumber).Where(n => n is not null).Select(n => n!.Value).ToList();
        double Num() => double.Parse(c.Values[0], System.Globalization.CultureInfo.InvariantCulture);

        return c.Op switch
        {
            Op.Exists => CardPath.IsFilled(card, c.Path),
            Op.NotExists => !CardPath.IsFilled(card, c.Path),
            Op.Equals or Op.In => strings.Any(s => c.Values.Any(v => s.Equals(v, StringComparison.OrdinalIgnoreCase))),
            Op.NotEquals => strings.All(s => !c.Values.Any(v => s.Equals(v, StringComparison.OrdinalIgnoreCase))),
            Op.StartsWith => strings.Any(s => c.Values.Any(v => Mkb.Normalize(s).StartsWith(Mkb.Normalize(v), StringComparison.Ordinal))),
            Op.InMkbRange => strings.Any(s => c.Values.Any(v => Mkb.InRange(s, v))),
            Op.Contains => strings.Any(s => c.Values.Any(v => s.Contains(v, StringComparison.OrdinalIgnoreCase))),
            Op.LessThan => numbers.Any(n => n < Num()),
            Op.GreaterThan => numbers.Any(n => n > Num()),
            Op.IsTrue => strings.Any(s => s.Equals("true", StringComparison.OrdinalIgnoreCase)),
            Op.IsFalse => !strings.Any(s => s.Equals("true", StringComparison.OrdinalIgnoreCase)),
            _ => throw Bad(c)
        };
    }

    private static Exception Bad(Condition c) => new InvalidOperationException($"Оператор {c.Op} не применим к пути {c.Path}");

    // ------------------------------------------------------------------ проверки

    /// <returns>ok — проверка пройдена; detail — уточнение для сообщения; targets — точные места ошибки (null — все Paths).</returns>
    public static (bool ok, string? detail, List<string>? targets) Run(Check k, JsonNode card)
    {
        var (ok, detail) = RunCore(k, card, out var targets);
        return (ok, detail, targets);
    }

    private static (bool ok, string? detail) RunCore(Check k, JsonNode card, out List<string>? targets)
    {
        targets = null;
        string P0() => k.Paths[0];
        switch (k.Type)
        {
            case CheckType.Required:
                var missing = k.Paths.Where(p => !CardPath.IsFilled(card, p)).ToList();
                targets = missing;
                return (missing.Count == 0, missing.Count > 1 ? $"Не заполнено: {string.Join(", ", missing.Select(FieldTitles.Of))}." : null);

            case CheckType.RequiredAny:
                return (k.Paths.Any(p => CardPath.IsFilled(card, p)), null);

            case CheckType.NotContains:
            {
                var found = CardPath.Strings(card, P0())
                    .Where(s => k.Values.Any(v => s.Contains(v, StringComparison.OrdinalIgnoreCase))).Distinct().ToList();
                targets = ItemTargets(card, P0(), n => k.Values.Any(v => n.Contains(v, StringComparison.OrdinalIgnoreCase)));
                return (found.Count == 0, found.Count == 0 ? null : $"Найдено: {string.Join(", ", found)}.");
            }

            case CheckType.Contains:
                return (CardPath.Strings(card, P0()).Any(s => k.Values.Any(v => s.Contains(v, StringComparison.OrdinalIgnoreCase))), null);

            case CheckType.InSet:
            {
                var vals = CardPath.Strings(card, P0());
                bool ok = vals.Count > 0 && vals.All(s => k.Values.Contains(s.Trim(), StringComparer.OrdinalIgnoreCase));
                return (ok, ok ? null : $"Указано: {(vals.Count == 0 ? "—" : string.Join(", ", vals))}.");
            }

            case CheckType.NotStartsWith:
            {
                var bad = CardPath.Strings(card, P0()).Where(s => k.Values.Any(v => Mkb.Normalize(s).StartsWith(Mkb.Normalize(v), StringComparison.Ordinal))).ToList();
                return (bad.Count == 0, bad.Count == 0 ? null : $"Указано: {string.Join(", ", bad)}.");
            }

            case CheckType.InMkbRange:
            {
                var vals = CardPath.Strings(card, P0());
                bool ok = vals.Any(s => k.Values.Any(v => Mkb.InRange(s, v)));
                return (ok, ok ? null : $"Указано: {(vals.Count == 0 ? "—" : string.Join(", ", vals))}.");
            }

            case CheckType.TimeOrder:
            {
                var points = k.Paths.Select(p => (p, t: CardPath.Resolve(card, p).Select(CardPath.AsTime).FirstOrDefault(x => x is not null)))
                                    .Where(x => x.t is not null).ToList();
                for (int i = 1; i < points.Count; i++)
                    if (points[i].t < points[i - 1].t)
                    {
                        targets = new() { points[i - 1].p, points[i].p };
                        return (false, $"«{FieldTitles.Of(points[i].p)}» ({points[i].t:HH:mm}) раньше, чем «{FieldTitles.Of(points[i - 1].p)}» ({points[i - 1].t:HH:mm}).");
                    }
                return (true, null);
            }

            case CheckType.EachItemFilled:
            {
                var problems = new List<string>();
                var bad = new List<string>();
                var arrayPath = P0().EndsWith("[]", StringComparison.Ordinal) ? P0()[..^2] : P0();
                var all = CardPath.Resolve(card, P0()).ToList();
                for (int idx = 0; idx < all.Count; idx++)
                {
                    if (all[idx] is not JsonObject item || !KindMatches(k, item)) continue;
                    var name = CardPath.AsString(item["name"]) ?? (item["which"] is null ? "без названия" : FieldTitles.Of(arrayPath + "." + CardPath.AsString(item["which"])));
                    var empty = k.Fields.Where(f =>
                    {
                        var n = CardPath.AsNumber(item[f]);
                        return n is not null ? n <= 0 : string.IsNullOrWhiteSpace(CardPath.AsString(item[f]));
                    }).ToList();
                    if (empty.Count == 0) continue;
                    problems.Add($"{name} ({string.Join(", ", empty.Select(f => FieldTitles.Of(arrayPath + "[]." + f)))})");
                    bad.AddRange(empty.Select(f => $"{arrayPath}[{idx}].{f}"));
                }
                targets = bad;
                return (problems.Count == 0, problems.Count == 0 ? null : $"Не заполнено: {string.Join("; ", problems)}.");
            }

            case CheckType.ItemDoseEquals:
            {
                var items = CardPath.Resolve(card, P0()).OfType<JsonObject>()
                    .Where(i => k.Values.Any(v => (CardPath.AsString(i["name"]) ?? "").Contains(v, StringComparison.OrdinalIgnoreCase))).ToList();
                var doseField = k.Fields.FirstOrDefault() ?? "dose";
                targets = ItemTargets(card, P0() + ".name", n => k.Values.Any(v => n.Contains(v, StringComparison.OrdinalIgnoreCase)), "." + doseField);
                if (items.Count == 0) { targets = new() { P0() }; return (false, "Препарат не назначен."); }
                var total = items.Sum(i => CardPath.AsNumber(i[k.Fields[0]]) ?? 0);
                bool ok = Math.Abs(total - (k.Number ?? 0)) < 1e-6;
                return (ok, ok ? null : $"Указанная суммарная доза: {(total == 0 ? "не заполнена" : total.ToString())}.");
            }

            case CheckType.ItemCountAtLeast:
            {
                int n = CardPath.Resolve(card, P0()).OfType<JsonObject>()
                    .Count(i => k.Values.Count == 0 || k.Values.Any(v => (CardPath.AsString(i["name"]) ?? "").Contains(v, StringComparison.OrdinalIgnoreCase)));
                bool ok = n >= (k.Number ?? 1);
                return (ok, ok ? null : $"Найдено: {n}.");
            }

            case CheckType.Fail:
                return (false, null);
        }
        throw new InvalidOperationException($"Неизвестный тип проверки {k.Type}");
    }

    /// <summary>Пути элементов массива «arr[].field», значение которых подходит под условие: «arr[3].field».</summary>
    private static List<string>? ItemTargets(JsonNode card, string path, Func<string, bool> match, string suffix = "")
    {
        int i = path.IndexOf("[].", StringComparison.Ordinal);
        if (i < 0) return null;
        string arr = path[..i], field = path[(i + 3)..];
        var items = CardPath.Resolve(card, arr + "[]");
        var res = new List<string>();
        for (int j = 0; j < items.Count; j++)
            if (items[j] is JsonObject o && CardPath.AsString(o[field]) is { } v && match(v))
                res.Add(suffix.Length > 0 ? $"{arr}[{j}]{suffix}" : $"{arr}[{j}].{field}");
        return res;
    }

    private static bool KindMatches(Check k, JsonObject item)
    {
        if (k.ItemKinds.Count == 0) return true;
        var kind = CardPath.AsString(item["kind"]);
        return kind is null || k.ItemKinds.Contains(kind, StringComparer.OrdinalIgnoreCase);
    }
}
