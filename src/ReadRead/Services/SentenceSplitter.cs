using System.Text;
using System.Text.RegularExpressions;

namespace ReadRead.Services;

public static partial class SentenceSplitter
{
    private const int SoftMaxLength = 100;
    private const int HardMaxLength = 140;

    /// <summary>
    /// 清洗 PDF 文本中的断行噪声：把中文段落内的单换行合并，保留真正的空行和段落边界。
    /// </summary>
    public static string NormalizePdfPageText(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return string.Empty;

        var lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder(rawText.Length);

        for (int i = 0; i < lines.Length; i++)
        {
            string line = CleanLine(lines[i]);
            if (line.Length == 0)
            {
                if (sb.Length > 0 && sb[^1] != '\n')
                    sb.Append('\n');
                continue;
            }

            if (sb.Length == 0)
            {
                sb.Append(line);
                continue;
            }

            char prev = sb[^1];
            char next = line[0];

            if (prev == '\n')
            {
                sb.Append(line);
            }
            else if (IsSentenceEndPunct(prev) || line.Length <= 24 && IsHeadingLike(line))
            {
                sb.Append('\n').Append(line);
            }
            else if (prev == '-' && IsAsciiLetter(next))
            {
                // 英文连字符断词合并
                sb.Length -= 1;
                sb.Append(line);
            }
            else if (IsCjk(prev) || IsCjk(next) || IsCjkPunct(prev))
            {
                // 中文硬换行直接拼接，不插多余空格
                sb.Append(line);
            }
            else
            {
                sb.Append(' ').Append(line);
            }
        }

        return sb.ToString();
    }

    public static List<string> SplitToSentences(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var rawPara in paragraphs)
        {
            var para = CleanLine(rawPara);
            if (string.IsNullOrWhiteSpace(para)) continue;
            if (!ContainsSpeakableContent(para)) continue;

            SplitParagraph(para, result);
        }

        return result;
    }

    public static int CountMeaningfulChars(string text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (IsCjk(c) || char.IsLetterOrDigit(c)) count++;
        }
        return count;
    }

    private static void SplitParagraph(string para, List<string> output)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < para.Length; i++)
        {
            char c = para[i];
            sb.Append(c);

            bool isEnd = IsStrongSentenceBreak(para, i);
            if (isEnd)
            {
                // 吸收紧随其后的右引号/右括号
                while (i + 1 < para.Length && IsClosingQuoteOrBracket(para[i + 1]))
                {
                    i++;
                    sb.Append(para[i]);
                }

                FlushWithLengthCheck(sb.ToString(), output);
                sb.Clear();
            }
        }

        if (sb.Length > 0)
            FlushWithLengthCheck(sb.ToString(), output);
    }

    private static void FlushWithLengthCheck(string raw, List<string> output)
    {
        string s = raw.Trim();
        if (s.Length == 0 || !ContainsSpeakableContent(s)) return;

        if (s.Length <= HardMaxLength)
        {
            output.Add(s);
            return;
        }

        // 超长句按逗号/顿号/冒号温和切分，保证响应速度和自然停顿
        int start = 0;
        while (start < s.Length)
        {
            int remaining = s.Length - start;
            if (remaining <= HardMaxLength)
            {
                var tail = s[start..].Trim();
                if (tail.Length > 0 && ContainsSpeakableContent(tail))
                    output.Add(tail);
                break;
            }

            int cut = -1;
            int searchEnd = Math.Min(start + HardMaxLength, s.Length - 1);
            int searchStart = Math.Min(start + SoftMaxLength / 2, searchEnd);
            for (int k = searchEnd; k >= searchStart; k--)
            {
                if (IsWeakBreak(s[k]))
                {
                    cut = k + 1;
                    break;
                }
            }

            if (cut <= start)
                cut = start + SoftMaxLength;

            var chunk = s[start..cut].Trim();
            if (chunk.Length > 0 && ContainsSpeakableContent(chunk))
                output.Add(chunk);
            start = cut;
        }
    }

    private static bool IsStrongSentenceBreak(string s, int i)
    {
        char c = s[i];
        if (c is '。' or '！' or '？' or '；' or '!' or '?' or ';')
            return true;

        if (c == '.')
        {
            // 避免切开小数点 (3.14) 或英文缩写 (U.S.)
            bool prevDigit = i > 0 && char.IsDigit(s[i - 1]);
            bool nextDigit = i + 1 < s.Length && char.IsDigit(s[i + 1]);
            if (prevDigit && nextDigit) return false;
            if (i + 1 < s.Length && char.IsLetter(s[i + 1])) return false;
            return true;
        }

        return false;
    }

    private static bool IsWeakBreak(char c)
        => c is '，' or '、' or '：' or ',' or ':' or '—' or ' ' or '\t';

    private static bool IsSentenceEndPunct(char c)
        => c is '。' or '！' or '？' or '；' or '!' or '?' or ';' or '”' or '」' or '》' or '】' or ':';

    private static bool IsClosingQuoteOrBracket(char c)
        => c is '”' or '’' or '」' or '』' or '》' or '）' or ')' or '"' or '\'' or '】' or ']';

    private static bool IsCjk(char c)
        => (c >= '\u4E00' && c <= '\u9FFF') || (c >= '\u3400' && c <= '\u4DBF') || (c >= '\uF900' && c <= '\uFAFF');

    private static bool IsCjkPunct(char c)
        => (c >= '\u3000' && c <= '\u303F') || (c >= '\uFF00' && c <= '\uFFEF');

    private static bool IsAsciiLetter(char c)
        => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static bool IsHeadingLike(string line)
        => HeadingRegex().IsMatch(line);

    private static bool ContainsSpeakableContent(string s)
    {
        foreach (char c in s)
        {
            if (IsCjk(c) || char.IsLetterOrDigit(c)) return true;
        }
        return false;
    }

    private static string CleanLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return string.Empty;
        var sb = new StringBuilder(line.Length);
        bool lastSpace = false;
        foreach (char c in line)
        {
            if (c is '\u0000' or '\uFEFF' or '\u200B' or '\u200C' or '\u200D' or '\u00AD')
                continue;
            if (char.IsControl(c) && c != '\t')
                continue;
            if (char.IsWhiteSpace(c))
            {
                if (!lastSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                lastSpace = false;
            }
        }
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"^(第[0-9一二三四五六七八九十百千万零两]+[章节回卷篇部]|Chapter\s+\d+|Part\s+\d+|\d+(\.\d+)*\s+\S)", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingRegex();
}
