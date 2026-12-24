namespace Scribe;

/// <summary>What <see cref="ValueImplementations.Implement"/> writes for a type.</summary>
[Flags]
public enum ValueFeatures
{
    /// <summary>
    ///     <c>IEquatable&lt;T&gt;</c>, <c>Equals</c>, <c>GetHashCode</c>, <c>==</c> and <c>!=</c>. Records have
    ///     these already and are left alone.
    /// </summary>
    Equality = 1,

    /// <summary>
    ///     <c>IComparable&lt;T&gt;</c>, <c>IComparable</c> and the comparison operators. Several values are
    ///     compared one after the other, in the order they are declared. Text is compared by character code.
    /// </summary>
    Comparison = 2,

    /// <summary>
    ///     <c>IParsable&lt;T&gt;</c>, <c>ISpanParsable&lt;T&gt;</c> and <c>IUtf8SpanParsable&lt;T&gt;</c>, as far as
    ///     the framework and the value have them. Needs one value and .NET 7.
    /// </summary>
    Parsing = 4,

    /// <summary>
    ///     <c>IFormattable</c>, <c>ISpanFormattable</c> and <c>IUtf8SpanFormattable</c>, as far as the framework and
    ///     the value have them, and a <c>ToString</c> that is the same in every culture. Needs one value.
    /// </summary>
    Formatting = 8,

    /// <summary>
    ///     A converter for <c>System.Text.Json</c> that writes the value alone, also as the key of a dictionary.
    ///     Needs one value.
    /// </summary>
    Json = 16,

    /// <summary>Everything.</summary>
    All = Equality | Comparison | Parsing | Formatting | Json,

    /// <summary>
    ///     Leave out what the type of the value can't do, without an error. With <see cref="All"/>, a key around an
    ///     <c>enum</c> is compared and written as JSON, but not parsed.
    /// </summary>
    WherePossible = 32,
}
