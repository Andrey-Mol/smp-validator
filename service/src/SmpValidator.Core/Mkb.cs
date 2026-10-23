namespace SmpValidator.Core;

/// <summary>Работа с кодами МКБ-10: попадание кода в диапазон вида «I20.0-I22.8», «J00-J21.9», «I64».</summary>
public static class Mkb
{
    public static string Normalize(string code) =>
        code.Trim().ToUpperInvariant()
            .Replace('А', 'A').Replace('В', 'B').Replace('С', 'C').Replace('Е', 'E').Replace('К', 'K')
            .Replace('М', 'M').Replace('Н', 'H').Replace('О', 'O').Replace('Р', 'P').Replace('Т', 'T')
            .Replace('Х', 'X').Replace(',', '.');

    /// <summary>
    /// Код без уточнения (I64) совпадает с самим собой и всеми подрубриками (I64.0 …).
    /// Диапазон включает обе границы; правая граница без точки включает все свои подрубрики.
    /// Сравнение порядковое (ordinal), не зависит от региональных настроек системы.
    /// </summary>
    public static bool InRange(string? code, string range)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(range)) return false;
        code = Normalize(code);
        var parts = range.Split('-', 2);
        string start = Normalize(parts[0]);
        if (parts.Length == 1)
            return code == start || code.StartsWith(start + (start.Contains('.') ? "" : "."), StringComparison.Ordinal);

        string end = Normalize(parts[1]);
        bool afterStart = string.CompareOrdinal(code, start) >= 0;
        bool beforeEnd = string.CompareOrdinal(code, end) <= 0 ||
                         code.StartsWith(end + (end.Contains('.') ? "" : "."), StringComparison.Ordinal) ||
                         (end.Contains('.') && code.StartsWith(end, StringComparison.Ordinal));
        return afterStart && beforeEnd;
    }
}
