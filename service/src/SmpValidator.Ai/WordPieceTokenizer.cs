using System.Globalization;
using System.Text;

namespace SmpValidator.Ai;

/// <summary>Токен с позицией в исходном тексте (для подсветки фрагментов).</summary>
public readonly record struct Token(int Id, int Start, int End);

/// <summary>
/// Токенизатор BERT (WordPiece) для словаря ruBert-base с учётом регистра.
/// Повторяет BertTokenizerFast(do_lower_case=False, strip_accents=False):
/// очистка управляющих символов → разбиение по пробелам и знакам пунктуации → жадный поиск
/// самой длинной части слова в словаре с префиксом «##» для продолжений.
/// </summary>
public class WordPieceTokenizer
{
    private readonly Dictionary<string, int> _vocab;
    private readonly int _unk, _cls, _sep;
    private const int MaxCharsPerWord = 100;

    public WordPieceTokenizer(string vocabPath)
    {
        _vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        int i = 0;
        foreach (var line in File.ReadLines(vocabPath, Encoding.UTF8))
            _vocab.TryAdd(line.TrimEnd('\r', '\n'), i++);
        _unk = _vocab["[UNK]"]; _cls = _vocab["[CLS]"]; _sep = _vocab["[SEP]"];
    }

    public int ClsId => _cls;
    public int SepId => _sep;

    /// <summary>Токены текста без служебных [CLS]/[SEP].</summary>
    public List<Token> Tokenize(string text) =>
        PreTokenize(text).SelectMany(w => WordPiece(w.word, w.start)).ToList();

    /// <summary>Токенизирует текст: [CLS] … [SEP], не длиннее maxLength.</summary>
    public List<Token> Encode(string text, int maxLength = 128)
    {
        var tokens = new List<Token> { new(_cls, 0, 0) };
        tokens.AddRange(Tokenize(text).Take(maxLength - 2));
        tokens.Add(new Token(_sep, 0, 0));
        return tokens;
    }

    private IEnumerable<(string word, int start)> PreTokenize(string text)
    {
        var sb = new StringBuilder();
        int wordStart = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == 0 || c == 0xFFFD || IsControl(c)) continue;
            if (IsWhitespace(c))
            {
                if (sb.Length > 0) { yield return (sb.ToString(), wordStart); sb.Clear(); }
                continue;
            }
            if (IsPunctuation(c) || IsCjk(c))
            {
                if (sb.Length > 0) { yield return (sb.ToString(), wordStart); sb.Clear(); }
                yield return (c.ToString(), i);
                continue;
            }
            if (sb.Length == 0) wordStart = i;
            sb.Append(c);
        }
        if (sb.Length > 0) yield return (sb.ToString(), wordStart);
    }

    private IEnumerable<Token> WordPiece(string word, int offset)
    {
        if (word.Length > MaxCharsPerWord) { yield return new Token(_unk, offset, offset + word.Length); yield break; }
        var pieces = new List<Token>();
        int start = 0;
        while (start < word.Length)
        {
            int end = word.Length, found = -1;
            while (start < end)
            {
                var sub = (start > 0 ? "##" : "") + word[start..end];
                if (_vocab.TryGetValue(sub, out found)) break;
                end--; found = -1;
            }
            if (found < 0) { yield return new Token(_unk, offset, offset + word.Length); yield break; }
            pieces.Add(new Token(found, offset + start, offset + end));
            start = end;
        }
        foreach (var p in pieces) yield return p;
    }

    private static bool IsWhitespace(char c) =>
        c is ' ' or '\t' or '\n' or '\r' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    private static bool IsControl(char c)
    {
        if (c is '\t' or '\n' or '\r') return false;
        var cat = CharUnicodeInfo.GetUnicodeCategory(c);
        return cat is UnicodeCategory.Control or UnicodeCategory.Format;
    }

    private static bool IsPunctuation(char c)
    {
        if (c is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~') return true;
        var cat = CharUnicodeInfo.GetUnicodeCategory(c);
        return cat is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
            or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
            or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
            or UnicodeCategory.OtherPunctuation;
    }

    private static bool IsCjk(char c) =>
        c is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF' or >= '\uF900' and <= '\uFAFF';
}
