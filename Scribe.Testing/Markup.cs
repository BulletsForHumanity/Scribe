using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace Scribe.Testing;

/// <summary>A diagnostic that a source marks as expected, with <c>{|ID:code|}</c>.</summary>
internal readonly record struct ExpectedDiagnostic(string Id, TextSpan Span);

internal static class Markup
{
    /// <summary>
    ///     Split a marked source into plain code and the diagnostics it expects. Marks can nest.
    ///     Anything that isn't a complete mark stays as it is.
    /// </summary>
    public static (string Code, ImmutableArray<ExpectedDiagnostic> Expected) Parse(string source)
    {
        var code = new StringBuilder(source.Length);
        var expected = ImmutableArray.CreateBuilder<ExpectedDiagnostic>();
        var open = new Stack<(string Id, int Start)>();

        for (var i = 0; i < source.Length; i++)
        {
            if (TryReadOpening(source, i, out var id))
            {
                open.Push((id, code.Length));
                i += id.Length + 2;
            }
            else if (open.Count > 0 && source[i] == '|' && i + 1 < source.Length && source[i + 1] == '}')
            {
                var (closedId, start) = open.Pop();
                expected.Add(new ExpectedDiagnostic(closedId, TextSpan.FromBounds(start, code.Length)));
                i++;
            }
            else
            {
                code.Append(source[i]);
            }
        }

        if (open.Count > 0)
        {
            throw new ArgumentException(
                $"The mark '{{|{open.Peek().Id}:' is never closed with '|}}'.", nameof(source));
        }

        return (code.ToString(), expected.ToImmutable());
    }

    // {|ID: with an ID of letters followed by digits.
    private static bool TryReadOpening(string source, int start, out string id)
    {
        id = string.Empty;
        if (source[start] != '{' || start + 1 >= source.Length || source[start + 1] != '|')
        {
            return false;
        }

        var end = start + 2;
        while (end < source.Length && char.IsAsciiLetter(source[end]))
        {
            end++;
        }

        var digits = end;
        while (end < source.Length && char.IsAsciiDigit(source[end]))
        {
            end++;
        }

        if (digits == start + 2 || end == digits || end >= source.Length || source[end] != ':')
        {
            return false;
        }

        id = source[(start + 2)..end];
        return true;
    }
}
