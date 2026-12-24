using System.Text;

namespace Scribe;

/// <summary>
///     Makes documentation text safe to place in a <c>///</c> comment while keeping the markup
///     that generators write on purpose, such as <c>&lt;see cref="..."/&gt;</c>.
/// </summary>
internal static class XmlDocText
{
    private static readonly HashSet<string> KnownTags = new(StringComparer.Ordinal)
    {
        "a", "b", "br", "c", "code", "description", "em", "example", "exception", "i", "include",
        "inheritdoc", "item", "list", "listheader", "note", "para", "param", "paramref",
        "permission", "remarks", "returns", "see", "seealso", "strong", "summary", "term", "tt",
        "typeparam", "typeparamref", "u", "value",
    };

    /// <summary>
    ///     Escapes each <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> that isn't part of a documentation
    ///     tag, an entity, a comment or a CDATA section.
    /// </summary>
    public static string Escape(string text)
    {
        if (text.IndexOfAny(['<', '>', '&']) < 0)
            return text;

        var sb = new StringBuilder(text.Length + 16);
        var i = 0;
        while (i < text.Length)
        {
            var markup = MarkupLength(text, i);
            if (markup > 0)
            {
                sb.Append(text, i, markup);
                i += markup;
                continue;
            }

            switch (text[i])
            {
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '&': sb.Append("&amp;"); break;
                default: sb.Append(text[i]); break;
            }

            i++;
        }

        return sb.ToString();
    }

    /// <summary>Writes a <c>cref</c> in the form XML allows: <c>List{T}</c> for <c>List&lt;T&gt;</c>.</summary>
    public static string Cref(string cref) => cref.Replace('<', '{').Replace('>', '}');

    private static int MarkupLength(string text, int i) =>
        text[i] switch
        {
            '&' => EntityLength(text, i),
            '<' => TagLength(text, i),
            _ => 0,
        };

    private static int EntityLength(string text, int i)
    {
        var end = i + 1;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '#'))
            end++;

        return end > i + 1 && end < text.Length && text[end] == ';' ? end + 1 - i : 0;
    }

    private static int TagLength(string text, int i)
    {
        if (Section(text, i, "<![CDATA[", "]]>") is > 0 and var cdata)
            return cdata;
        if (Section(text, i, "<!--", "-->") is > 0 and var comment)
            return comment;

        var nameStart = i + 1 < text.Length && text[i + 1] == '/' ? i + 2 : i + 1;
        var nameEnd = nameStart;
        while (nameEnd < text.Length && char.IsLetter(text[nameEnd]))
            nameEnd++;

        if (nameEnd >= text.Length
            || !(char.IsWhiteSpace(text[nameEnd]) || text[nameEnd] is '/' or '>')
            || !KnownTags.Contains(text.Substring(nameStart, nameEnd - nameStart)))
        {
            return 0;
        }

        var close = text.IndexOf('>', nameEnd);
        return close < 0 ? 0 : close + 1 - i;
    }

    private static int Section(string text, int i, string open, string close)
    {
        if (string.CompareOrdinal(text, i, open, 0, open.Length) != 0)
            return 0;

        var end = text.IndexOf(close, i + open.Length, StringComparison.Ordinal);
        return end < 0 ? 0 : end + close.Length - i;
    }
}
