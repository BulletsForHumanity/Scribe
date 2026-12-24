namespace Scribe;

/// <summary>
///     Finds the string and character literals in C# text, so that <see cref="Quill"/> can leave
///     their contents alone when it shortens type references.
/// </summary>
/// <remarks>
///     Works on fragments as well as whole files. Comments and preprocessor lines are not literals:
///     an apostrophe or quote in one doesn't open a string. An unterminated regular string ends at
///     the end of its line.
/// </remarks>
internal static class CSharpLiterals
{
    /// <summary>
    ///     Returns the literal parts of <paramref name="text"/> in order, as start and exclusive end.
    ///     The holes of an interpolated string are code, so they are left out.
    /// </summary>
    public static List<(int Start, int End)> Find(string text)
    {
        var literals = new List<(int Start, int End)>();
        var i = 0;
        while (i < text.Length)
        {
            var next = SkipComment(text, i);
            if (next == i)
                next = SkipLiteral(text, i, literals);

            i = next > i ? next : i + 1;
        }

        return literals;
    }

    /// <summary>The end of the comment or preprocessor line at <paramref name="i"/>, or <paramref name="i"/>.</summary>
    private static int SkipComment(string text, int i)
    {
        if (StartsWith(text, i, "//") || (text[i] == '#' && IsFirstOnLine(text, i)))
            return EndOfLine(text, i);

        if (StartsWith(text, i, "/*"))
        {
            var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
            return close < 0 ? text.Length : close + 2;
        }

        return i;
    }

    /// <summary>
    ///     Adds the literal at <paramref name="i"/> to <paramref name="literals"/> and returns its end,
    ///     or returns <paramref name="i"/> when there is none.
    /// </summary>
    private static int SkipLiteral(string text, int i, List<(int Start, int End)> literals)
    {
        if (text[i] == '\'')
            return Add(SkipEscaped(text, i + 1, '\''));

        var dollars = 0;
        var verbatim = false;
        var quote = i;
        while (quote < text.Length && text[quote] is '$' or '@')
        {
            if (text[quote] == '$')
                dollars++;
            else
                verbatim = true;
            quote++;
        }

        if (quote >= text.Length || text[quote] != '"')
            return i;

        var quotes = CountRun(text, quote, '"');
        var raw = quotes >= 3 && !verbatim;
        if (dollars > 0)
            return SkipInterpolated(text, i, quote + (raw ? quotes : 1), raw ? quotes : 0, dollars, verbatim, literals);
        if (raw)
            return Add(SkipRaw(text, quote + quotes, quotes));

        return Add(verbatim ? SkipVerbatim(text, quote + 1) : SkipEscaped(text, quote + 1, '"'));

        int Add(int end)
        {
            literals.Add((i, end));
            return end;
        }
    }

    private static int SkipRaw(string text, int i, int quotes)
    {
        while (i < text.Length)
        {
            var run = CountRun(text, i, '"');
            i += Math.Max(run, 1);
            if (run >= quotes)
                return i;
        }

        return i;
    }

    private static int SkipEscaped(string text, int i, char close)
    {
        while (i < text.Length && text[i] is not ('\r' or '\n'))
        {
            if (text[i] == close)
                return i + 1;
            i += text[i] == '\\' ? 2 : 1;
        }

        return Math.Min(i, text.Length);
    }

    private static int SkipVerbatim(string text, int i)
    {
        while (i < text.Length)
        {
            if (text[i] != '"')
                i++;
            else if (StartsWith(text, i, "\"\""))
                i += 2;
            else
                return i + 1;
        }

        return i;
    }

    /// <summary>
    ///     Skips an interpolated string that begins at <paramref name="start"/> and whose content
    ///     begins at <paramref name="i"/>. A raw string is delimited by <paramref name="rawQuotes"/>
    ///     quotes, which is zero otherwise, and needs <paramref name="dollars"/> braces to open a hole.
    /// </summary>
    private static int SkipInterpolated(
        string text, int start, int i, int rawQuotes, int dollars, bool verbatim, List<(int Start, int End)> literals)
    {
        var holeBraces = rawQuotes > 0 ? dollars : 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '{')
            {
                // In a raw string, extra braces are text. Elsewhere, a doubled brace is an escape.
                var run = CountRun(text, i, '{');
                i += run;
                if (rawQuotes > 0 ? run < holeBraces : run % 2 == 0)
                    continue;

                literals.Add((start, i));
                start = i = SkipHole(text, i, literals);
            }
            else if (c == '"')
            {
                var run = CountRun(text, i, '"');
                if (rawQuotes > 0)
                {
                    i += run;
                    if (run >= rawQuotes)
                        break;
                }
                else if (verbatim && run >= 2)
                {
                    i += 2;
                }
                else
                {
                    i++;
                    break;
                }
            }
            else if (rawQuotes == 0 && !verbatim && c is '\r' or '\n')
            {
                break;
            }
            else
            {
                i += rawQuotes == 0 && !verbatim && c == '\\' ? 2 : 1;
            }
        }

        i = Math.Min(i, text.Length);
        literals.Add((start, i));
        return i;
    }

    /// <summary>Returns the position of the brace that closes the hole whose code starts at <paramref name="i"/>.</summary>
    private static int SkipHole(string text, int i, List<(int Start, int End)> literals)
    {
        var depth = 1;
        while (i < text.Length)
        {
            var end = SkipLiteral(text, i, literals);
            if (end > i)
            {
                i = end;
                continue;
            }

            depth += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0;
            if (depth == 0)
                return i;
            i++;
        }

        return i;
    }

    private static int CountRun(string text, int i, char c)
    {
        var end = i;
        while (end < text.Length && text[end] == c)
            end++;
        return end - i;
    }

    private static bool StartsWith(string text, int i, string value) =>
        string.CompareOrdinal(text, i, value, 0, value.Length) == 0;

    private static bool IsFirstOnLine(string text, int i)
    {
        for (i--; i >= 0 && text[i] != '\n'; i--)
        {
            if (!char.IsWhiteSpace(text[i]))
                return false;
        }

        return true;
    }

    private static int EndOfLine(string text, int i)
    {
        var end = text.IndexOf('\n', i);
        return end < 0 ? text.Length : end;
    }
}
