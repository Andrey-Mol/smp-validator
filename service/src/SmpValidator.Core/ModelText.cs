namespace SmpValidator.Core;

/// <summary>
/// Текст, который подаётся нейросети: «Жалобы: … Анамнез: … [Эпиданамнез: …]».
/// Один и тот же код собирает текст и для проверки карты, и для выгрузки размеченного датасета,
/// поэтому смещения фрагментов в датасете совпадают с тем, что видит модель.
/// </summary>
public sealed class ModelText
{
    public static readonly (string Field, string Prefix)[] Parts =
    {
        ("complaints", "Жалобы: "),
        ("anamnesis", " Анамнез: "),
        ("epidAnamnesis", " Эпиданамнез: "),
    };

    public string Text { get; }
    /// <summary>Начало каждого поля в общем тексте и его длина.</summary>
    public IReadOnlyDictionary<string, (int Start, int Length)> Fields { get; }

    public ModelText(string complaints, string anamnesis, string? epidAnamnesis = null)
    {
        var values = new[] { complaints ?? "", anamnesis ?? "", epidAnamnesis ?? "" };
        var sb = new System.Text.StringBuilder();
        var fields = new Dictionary<string, (int, int)>();
        for (int i = 0; i < Parts.Length; i++)
        {
            // эпиданамнез добавляется только если он есть — так текст обычной карты совпадает с обучающим
            if (i == 2 && string.IsNullOrWhiteSpace(values[i])) continue;
            sb.Append(Parts[i].Prefix);
            fields[Parts[i].Field] = (sb.Length, values[i].Length);
            sb.Append(values[i]);
        }
        Text = sb.ToString();
        Fields = fields;
    }

    /// <summary>Переводит позицию [start, end) общего текста в поле карты; null — если фрагмент выходит за поле.</summary>
    public (string Field, int Start)? Locate(int start, int end)
    {
        foreach (var (field, (s, len)) in Fields)
            if (start >= s && end <= s + len) return (field, start - s);
        return null;
    }

    /// <summary>Позиция фрагмента поля в общем тексте.</summary>
    public int? Offset(string field, int start) => Fields.TryGetValue(field, out var f) ? f.Start + start : null;
}
