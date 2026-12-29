using System.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Scribe;

/// <summary>Reads text in the user's own format, which the usual parsing would refuse or misread.</summary>
internal sealed partial class ValueRenderer
{
    // A date or time in a format of the user's own, such as "dd.MM.yyyy". The usual parsing refuses it, or swaps day and month.
    private bool HasOwnTimeFormat => _check?.Format is not null && (_value.IsTime || _value.Type == "global::System.TimeSpan");

    // Without a provider in the invariant culture, because that is how ToString() writes it.
    private string TryParseValue(string text, string helper)
    {
        if (_value.IsParsedAsText)
        {
            return OwnPattern is { } own ? _value.Text!.TryRead(text, "value", own) : _value.Text!.TryRead(text, "value");
        }

        if (HasOwnNumberFormat)
        {
            return TryParseNumber(text, helper);
        }

        if (!HasOwnTimeFormat)
        {
            return TryParseUsual(text, helper);
        }

        // Never the usual parsing: it reads "1.2.2026" as January 2nd, also when the format has the day first.
        var (styles, iso) = _value.Type switch
        {
            "global::System.DateOnly" => ($"{TimeStyles}.None, ", """ "yyyy-MM-dd" """),
            "global::System.TimeOnly" => ($"{TimeStyles}.None, ", """ "HH:mm:ss.FFFFFFF", "HH:mm" """),
            "global::System.TimeSpan" => ("", """ @"hh\:mm\:ss", @"hh\:mm\:ss\.FFFFFFF", @"d\.hh\:mm\:ss", @"d\.hh\:mm\:ss\.FFFFFFF" """),
            _ => ($"{TimeStyles}.{(IsDateTime ? "RoundtripKind" : "None")}, ",
                """ "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd" """),
        };
        var ownStyles = WritesUtc ? $"{TimeStyles}.AssumeUniversal | {TimeStyles}.AdjustToUniversal, " : styles;
        return $"({_value.Type}.TryParseExact({text}, {_check!.Format}, provider ?? {Invariant}, {ownStyles}out var value)"
            + $" || {_value.Type}.TryParseExact({text}, new[] {{{iso}}}, {Invariant}, {styles}out value)"
            // The format "c" has negative ones too, but reads "5:30" as hours and minutes.
            + (_value.Type == "global::System.TimeSpan"
                ? $" || {_value.Type}.TryParseExact({text}, new[] {{{iso.Replace("@\"", "@\"\\-")}}}, {Invariant}, global::System.Globalization.@TimeSpanStyles.AssumeNegative, out value)" : "")
            + ")";
    }

    private bool IsDateTime => _value.Type == "global::System.DateTime";

    // Exact parsing takes the Z or GMT of these formats for plain text, and forgets that the time is UTC.
    private bool WritesUtc => (IsDateTime || _value.Type == "global::System.DateTimeOffset")
        && (_check?.Format is "\"u\"" or "\"r\"" or "\"R\"" || _check?.Format?.TrimEnd('"', '\'', '\\').EndsWith("Z", StringComparison.Ordinal) == true);

    private const string NumberStyles = "global::System.Globalization.@NumberStyles";

    private bool IsWholeNumber => _value.Type is "sbyte" or "byte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "nint" or "nuint"
        or "global::System.Int128" or "global::System.UInt128" or "global::System.Numerics.BigInteger";

    private bool HasOwnNumberFormat => _check?.Format is not null
        && (IsWholeNumber || _value.Type is "float" or "double" or "decimal" or "global::System.Half");

    private string TryParseNumber(string text, string helper)
    {
        var format = SyntaxFactory.ParseToken(_check!.Format!).ValueText;
        var isStandard = format.Length > 0 && format[0] is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') && format.Skip(1).All(char.IsDigit);
        var kind = isStandard ? char.ToUpperInvariant(format[0]) : '\0';
        if (!IsWholeNumber && (kind == 'P' || (!isStandard && HasPercent(format))))
        {
            return Helper("TryParsePercent", _value.Type, helper == "TryParseSpan" ? text + ".ToString()" : text, provider: $"provider ?? {Invariant}");
        }

        var styles = kind switch
        {
            'X' when IsWholeNumber => $"{NumberStyles}.HexNumber",
            // BinaryNumber, which only exists since .NET 8, like the format.
            'B' when IsWholeNumber => $"({NumberStyles})0x403",
            'C' => $"{NumberStyles}.Currency",
            'N' => $"{NumberStyles}.Number",
            'E' or 'F' or 'G' => $"{UsualStyles} | {NumberStyles}.Float",
            _ when isStandard => UsualStyles,
            _ => UsualStyles
                + (format.Contains(',') ? $" | {NumberStyles}.AllowThousands" : "")
                + (format.Contains('(') ? $" | {NumberStyles}.AllowParentheses" : "")
                + (format.Contains('.') ? $" | {NumberStyles}.AllowDecimalPoint" : "")
                + (format.Contains('E') || format.Contains('e') ? $" | {NumberStyles}.AllowExponent" : ""),
        };
        return $"{_value.Type}.TryParse({text}, {styles}, provider ?? {Invariant}, out var value)";
    }

    // What TryParse without styles accepts.
    private string UsualStyles => IsWholeNumber ? $"{NumberStyles}.Integer"
        : _value.Type == "decimal" ? $"{NumberStyles}.Number"
        : $"{NumberStyles}.Float | {NumberStyles}.AllowThousands";

    // A percent sign that isn't quoted multiplies the number by 100.
    private static bool HasPercent(string format)
    {
        var quote = '\0';
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c == '\\')
            {
                i++;
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '%')
            {
                return true;
            }
        }

        return false;
    }
}
