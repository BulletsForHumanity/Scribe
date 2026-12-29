using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     How generated code turns a value into text and back when .NET's interfaces and <c>System.Text.Json</c> don't
///     cover its type. <see cref="ValueImplementations.Implement"/> uses it. You need it only for code of your own that
///     has to agree with that, such as another JSON converter.
/// </summary>
/// <remarks>
///     <para>
///         Covers <c>char</c>, <c>Version</c>, <c>IPAddress</c> and <c>Rune</c>, and from NodaTime <c>AnnualDate</c>,
///         <c>DateTimeZone</c>, <c>Duration</c>, <c>Instant</c>, <c>LocalDate</c>, <c>LocalDateTime</c>,
///         <c>LocalTime</c>, <c>Offset</c>, <c>OffsetDate</c>, <c>OffsetDateTime</c>, <c>OffsetTime</c>, <c>Period</c>,
///         <c>YearMonth</c> and <c>ZonedDateTime</c>.
///     </para>
///     <para>
///         The text is the same as in NodaTime's own JSON converters, and never depends on the culture. Those refuse
///         what the text would lose, such as another calendar. Here such a value gets a longer text instead.
///     </para>
/// </remarks>
public sealed record TextForm
{
    private const string Text = "global::NodaTime.Text.";
    private const string Zones = "global::NodaTime.DateTimeZoneProviders.Tzdb";
    private const string Zoned = "\"uuuu'-'MM'-'dd'T'HH':'mm':'ss;FFFFFFFFFo<G> z\"";
    private const string ZonedWithCalendar = "\"uuuu'-'MM'-'dd'T'HH':'mm':'ss;FFFFFFFFFo<G> z '('c')'\"";
    private const string IsIso = "{0}.Calendar == global::NodaTime.CalendarSystem.Iso";

    // How to write and read each type. {0} is the value or the text, and {1} what comes after 'out'.
    private static readonly Dictionary<string, Form> s_forms = new(StringComparer.Ordinal)
    {
        ["System.Char"] = new("{0}.ToString()", "char.TryParse({0}, out {1})"),
        ["System.Version"] = new("{0}.ToString()", "global::System.Version.TryParse({0}, out {1})"),
        ["System.Net.IPAddress"] = new("{0}.ToString()", "global::System.Net.IPAddress.TryParse({0}, out {1})"),
        ["System.Text.Rune"] = new(
            "{0}.ToString()",
            "(global::System.Text.Rune.DecodeFromUtf16({0}, out {1}, out var length) == global::System.Buffers.OperationStatus.Done && length == {0}!.Length)"),
        ["NodaTime.AnnualDate"] = Pattern("AnnualDatePattern", "Iso"),
        ["NodaTime.DateTimeZone"] = new("{0}.Id", $"({{0}} is not null && {Zones}.GetZoneOrNull({{0}}) is {{{{ }}}} {{1}})"),
        ["NodaTime.Duration"] = Pattern("DurationPattern", "JsonRoundtrip"),
        ["NodaTime.Instant"] = Pattern("InstantPattern", "ExtendedIso"),
        ["NodaTime.LocalDate"] = Pattern("LocalDatePattern", "Iso", IsIso, "FullRoundtrip"),
        ["NodaTime.LocalDateTime"] = Pattern("LocalDateTimePattern", "ExtendedIso", IsIso, "FullRoundtrip"),
        ["NodaTime.LocalTime"] = Pattern("LocalTimePattern", "ExtendedIso"),
        ["NodaTime.Offset"] = Pattern("OffsetPattern", "GeneralInvariant"),
        ["NodaTime.OffsetDate"] = Pattern("OffsetDatePattern", "GeneralIso", IsIso, "FullRoundtrip"),
        // The usual text has no seconds in the offset, which old times can have.
        ["NodaTime.OffsetDateTime"] = Pattern(
            "OffsetDateTimePattern", "Rfc3339", $"{IsIso} && {{0}}.Offset.Seconds % 60 == 0", "FullRoundtrip"),
        ["NodaTime.OffsetTime"] = Pattern("OffsetTimePattern", "ExtendedIso"),
        ["NodaTime.Period"] = Pattern("PeriodPattern", "Roundtrip"),
        ["NodaTime.YearMonth"] = Pattern(
            "YearMonthPattern", "Iso", IsIso, "CreateWithInvariantCulture", "\"uuuu'-'MM '('c')'\""),
        // Without a pattern in a property, because that needs a place for the zones. Formatting by text is cached.
        ["NodaTime.ZonedDateTime"] = new(
            $"{{0}}.ToString({IsIso} ? {Zoned} : {ZonedWithCalendar}, global::System.Globalization.CultureInfo.InvariantCulture)",
            $"({Text}ZonedDateTimePattern.CreateWithInvariantCulture({Zoned}, {Zones}).Parse({{0}}!).TryGetValue(default, out {{1}})"
                + $" || {Text}ZonedDateTimePattern.CreateWithInvariantCulture({ZonedWithCalendar}, {Zones}).Parse({{0}}!).TryGetValue(default, out {{2}}))",
            "ZonedDateTimePattern", ["CreateWithInvariantCulture"]),
    };

    private readonly string _type;

    private TextForm(string type) => _type = type;

    /// <summary>The form for a type, or <see langword="null"/> when it doesn't need one.</summary>
    public static TextForm? Of(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { ContainingType: null, Arity: 0 } named)
        {
            return null;
        }

        var name = MetadataName.Of(named);
        return s_forms.TryGetValue(name, out var form)
            // An old NodaTime may lack something.
            && (form.Pattern is null
                || (named.ContainingAssembly.GetTypeByMetadataName("NodaTime.Text." + form.Pattern) is { } pattern
                    && form.Members.All(member => !pattern.GetMembers(member).IsEmpty)))
            ? new TextForm(name)
            : null;
    }

    /// <summary>The short name of the type, such as <c>LocalDate</c>.</summary>
    internal string Name => _type.Substring(_type.LastIndexOf('.') + 1);

    /// <summary>An expression with the text of a value.</summary>
    /// <param name="value">
    ///     An expression with the value, which can't be <see langword="null"/>. It is evaluated more than once, so use
    ///     a variable or a property.
    /// </param>
    public string Write(string value) => string.Format(CultureInfo.InvariantCulture, s_forms[_type].Write, value);

    /// <summary>An expression that says whether text is a value, and declares a variable with it.</summary>
    /// <param name="text">The name of a variable with the text, which can be <see langword="null"/>.</param>
    /// <param name="variable">The name of the new variable.</param>
    public string TryRead(string text, string variable) => Read(text, variable, isNew: true);

    /// <summary>Like the other one, but tries the pattern in another variable first.</summary>
    internal string TryRead(string text, string variable, string pattern) =>
        $"({pattern}.Parse({text}!).TryGetValue(default!, out var {variable}) || {Read(text, variable, isNew: false)})";

    /// <summary>The type of a pattern for the user's own format, or <see langword="null"/> when there is none.</summary>
    internal string? PatternType => s_forms[_type] is { Pattern: { } pattern } && _type != "NodaTime.Period" ? Text + pattern : null;

    /// <summary>An expression that creates that pattern.</summary>
    internal string CreatePattern(string format) =>
        $"{PatternType}.CreateWithInvariantCulture({format}{(_type == "NodaTime.ZonedDateTime" ? ", " + Zones : "")})";

    private string Read(string text, string variable, bool isNew)
    {
        var form = s_forms[_type];
        var first = !isNew || form.IsDeclaredByPattern ? variable : "var " + variable;
        return string.Format(CultureInfo.InvariantCulture, form.Read, text, first, variable);
    }

    private static Form Pattern(
        string pattern, string usual, string? isUsual = null, string? other = null, string? format = null)
    {
        var first = $"{Text}{pattern}.{usual}";
        if (other is null)
        {
            return new($"{first}.Format({{0}})", $"{first}.Parse({{0}}!).TryGetValue(default!, out {{1}})", pattern, [usual]);
        }

        var second = $"{Text}{pattern}.{other}{(format is null ? "" : $"({format})")}";
        return new(
            $"({isUsual} ? {first}.Format({{0}}) : {second}.Format({{0}}))",
            $"({first}.Parse({{0}}!).TryGetValue(default, out {{1}}) || {second}.Parse({{0}}!).TryGetValue(default, out {{2}}))",
            pattern, [usual, other]);
    }

    // Pattern, Members: what NodaTime has to have.
    private sealed record Form(string Write, string Read, string? Pattern = null, string[]? Needs = null)
    {
        public string[] Members => Needs ?? [];

        public bool IsDeclaredByPattern => Read.Contains(" is {{ }} ");
    }
}
