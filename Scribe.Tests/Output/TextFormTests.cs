using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Output;

/// <summary>Values of types that .NET can't parse, or that System.Text.Json writes as an object.</summary>
public class TextFormTests
{
    private const string Types = """
        global using System;
        global using System.Collections.Generic;
        global using System.Globalization;
        global using System.Net;
        global using System.Text;
        global using System.Text.Json;
        global using NodaTime;
        global using NodaTime.Serialization.SystemTextJson;
        class ThingAttribute : Attribute;
        class PlainAttribute : Attribute;
        class FormatAttribute(string format) : Attribute { public string Format => format; }
        class AllowDefaultAttribute : Attribute;
        class RuleAttribute : Attribute;
        [Thing] readonly partial record struct Release(Version Value);
        [Thing] sealed partial record Host(IPAddress Value);
        [Thing] readonly partial record struct Symbol(Rune Value);
        [Thing] readonly partial record struct Letter(char Value);
        [Thing] readonly partial record struct Birthday(AnnualDate Value);
        [Thing] readonly partial record struct Zone(DateTimeZone Value);
        [Thing] readonly partial record struct Effort(Duration Value);
        [Thing] readonly partial record struct Moment(Instant Value);
        [Thing] readonly partial record struct Day(LocalDate Value) { [Rule] static string? NotThe13th(LocalDate value) => value.Day == 13 ? "Not on the 13th." : null; }
        [Thing] readonly partial record struct Start(LocalDateTime Value);
        [Thing] readonly partial record struct Opens(LocalTime Value);
        [Thing] readonly partial record struct Shift(Offset Value);
        [Thing] readonly partial record struct DayThere(OffsetDate Value);
        [Thing] readonly partial record struct Sent(OffsetDateTime Value);
        [Thing] readonly partial record struct TimeThere(OffsetTime Value);
        [Thing] readonly partial record struct Term(Period Value);
        [Thing] readonly partial record struct Month(YearMonth Value);
        [Thing] readonly partial record struct Meeting(ZonedDateTime Value);
        [Thing, Format("dd.MM.uuuu")] readonly partial record struct GermanDay(LocalDate Value) { public static readonly GermanDay First = new(new(2026, 1, 2)); }
        [Thing, Format("uuuu/MM/dd HH:mm z")] readonly partial record struct ShortMeeting(ZonedDateTime Value);
        [Thing] readonly partial record struct Maybe(LocalDate? Value);
        [Thing, AllowDefault] readonly partial record struct Unset(Version Value);
        [Thing] sealed partial record Trip(LocalDate From, LocalDate? To, Period Stay, Period? Break, Version App, DateTimeZone Zone, LocalDate Booked);
        [Plain] partial record struct PlainDay(LocalDate Value);
        [Plain] partial record PlainRelease(Version? Value);
        """;

    private static readonly TestProject Project = new TestProject(Types)
        .WithReference(typeof(NodaTime.LocalDate))
        .WithReference(typeof(NodaTime.Serialization.SystemTextJson.NodaConverters));

    // The type, a value, its text, and text that isn't one.
    private static readonly (string Type, string Value, string Text, string Wrong)[] Rows =
    [
        ("Release", "new Version(1, 2, 3)", "1.2.3", "1.x"),
        ("Host", "IPAddress.Parse(\"10.0.0.1\")", "10.0.0.1", "10.0.0.x"),
        ("Host", "IPAddress.Parse(\"::1\")", "::1", ""),
        ("Symbol", "new Rune(0x1F600)", "\U0001F600", "ab"),
        ("Symbol", "new Rune('a')", "a", ""),
        ("Letter", "'a'", "a", "ab"),
        ("Birthday", "new AnnualDate(2, 29)", "02-29", "02-30"),
        ("Birthday", "new AnnualDate(1, 1)", "01-01", "1-1"),
        ("Zone", "DateTimeZoneProviders.Tzdb[\"Asia/Bangkok\"]", "Asia/Bangkok", "Asia/Nowhere"),
        ("Effort", "Duration.FromHours(49) + Duration.FromNanoseconds(5)", "49:00:00.000000005", "49"),
        ("Moment", "Instant.FromUtc(2026, 12, 27, 1, 2, 3).PlusNanoseconds(1)", "2026-12-27T01:02:03.000000001Z", "2026-12-27"),
        ("Day", "new LocalDate(2026, 12, 27)", "2026-12-27", "27.12.2026"),
        ("Start", "new LocalDateTime(2026, 12, 27, 18, 30)", "2026-12-27T18:30:00", "2026-12-27"),
        ("Opens", "new LocalTime(18, 30).PlusNanoseconds(1)", "18:30:00.000000001", "25:00:00"),
        ("Shift", "Offset.FromHoursAndMinutes(5, 30)", "+05:30", "5"),
        ("DayThere", "new OffsetDate(new(2026, 12, 27), Offset.FromHours(7))", "2026-12-27+07", "2026-12-27"),
        ("Sent", "new LocalDateTime(2026, 12, 27, 1, 2).WithOffset(Offset.FromHours(7))", "2026-12-27T01:02:00+07:00", "2026-12-27T01:02:00"),
        ("TimeThere", "new OffsetTime(new(1, 2), Offset.FromHours(-3))", "01:02:00-03", "01:02:00"),
        ("Term", "Period.FromMonths(2) + Period.FromDays(3)", "P2M3D", "2 months"),
        ("Month", "new YearMonth(2026, 12)", "2026-12", "2026-13"),
        ("Meeting", "Instant.FromUtc(2026, 12, 27, 1, 2).InZone(DateTimeZoneProviders.Tzdb[\"Asia/Bangkok\"])", "2026-12-27T08:02:00+07 Asia/Bangkok", "2026-12-27T08:02:00+07"),
        // What the usual text would lose.
        ("Day", "new LocalDate(5787, 4, 17, CalendarSystem.HebrewCivil)", "5787-04-17 (Hebrew Civil)", "5787-04-17 (Nope)"),
        ("Start", "new LocalDateTime(5787, 4, 17, 1, 2, CalendarSystem.HebrewCivil)", "5787-04-17T01:02:00.000000000 (Hebrew Civil)", "x"),
        ("DayThere", "new OffsetDate(new(5787, 4, 17, CalendarSystem.HebrewCivil), Offset.Zero)", "5787-04-17Z (Hebrew Civil)", "x"),
        ("Month", "new YearMonth(5787, 4, CalendarSystem.HebrewCivil)", "5787-04 (Hebrew Civil)", "x"),
        ("Sent", "new LocalDateTime(1890, 1, 1, 0, 0).WithOffset(Offset.FromSeconds(3605))", "1890-01-01T00:00:00+01:00:05 (ISO)", "x"),
        ("Meeting", "Instant.FromUtc(2026, 12, 27, 1, 2).InZone(DateTimeZoneProviders.Tzdb[\"Asia/Bangkok\"], CalendarSystem.HebrewCivil)", "5787-04-17T08:02:00+07 Asia/Bangkok (Hebrew Civil)", "x"),
    ];

    // One project for all of them, because compiling takes most of the time.
    [Fact]
    public void A_value_is_text_everywhere() => Evaluate(string.Join("\n", Rows.Select(static row => Check(row.Type, row.Value, row.Text, row.Wrong))));

    private static string Check(string type, string value, string text, string wrong) => $$"""
        InCulture("ar-SA", () =>
        {
            var (made, text, wrong) = (new {{type}}({{value}}), "{{text}}", "{{wrong}}");
            var json = JsonSerializer.Serialize(text);
            // The others have no formats, so the record's own ToString() stays.
            Same((object)made is not IFormattable || (made.ToString() == text && $"{made}" == text), true);
            Same((object)made is IFormattable, (object)made.Value is IFormattable and not (char or Version or Rune or IPAddress));
            Same({{type}}.Parse(text, null), made);
            Same({{type}}.Parse(text.AsSpan(), null), made);
            Same({{type}}.Parse(Encoding.UTF8.GetBytes(text), null), made);
            Same({{type}}.TryParse(wrong, null, out _) || {{type}}.TryParse((string?)null, null, out _) || {{type}}.TryParse(wrong.AsSpan(), null, out _), false);
            Same(Message<FormatException>(() => {{type}}.Parse(wrong, null)), $"'{wrong}' is not a valid {{type}}.");
            Same(JsonSerializer.Serialize(made), json);
            Same(JsonSerializer.Deserialize<{{type}}>(json), made);
            Same(JsonSerializer.Serialize(new Dictionary<{{type}}, int> { [made] = 1 }), "{" + json + ":1}");
            Same(JsonSerializer.Deserialize<Dictionary<{{type}}, int>>("{" + json + ":1}")![made], 1);
            Same(Message<JsonException>(() => JsonSerializer.Deserialize<{{type}}>(JsonSerializer.Serialize(wrong))).Length > 0, true);
            Same(Message<JsonException>(() => JsonSerializer.Deserialize<{{type}}>("5")).Length > 0, true);
        });
        """;

    [Fact]
    public void The_json_is_the_same_as_from_the_converters_of_NodaTime() => Evaluate("""
        var options = new JsonSerializerOptions().ConfigureForNodaTime(DateTimeZoneProviders.Tzdb);
        var zone = DateTimeZoneProviders.Tzdb["Europe/Zurich"];
        var time = new LocalDateTime(2026, 12, 27, 18, 30, 5).PlusNanoseconds(1200);
        void Check<TPlain, TValue>(TPlain plain, TValue value) => Same(JsonSerializer.Serialize(value), JsonSerializer.Serialize(plain, options));
        foreach (var offset in new[] { Offset.Zero, Offset.FromHours(-7), Offset.FromHoursAndMinutes(5, 45) })
        {
            Check(offset, new Shift2(offset));
            Check(time.WithOffset(offset), new Sent(time.WithOffset(offset)));
            Check(new OffsetDate(time.Date, offset), new DayThere(new(time.Date, offset)));
            Check(new OffsetTime(time.TimeOfDay, offset), new TimeThere(new(time.TimeOfDay, offset)));
        }
        Check(time, new Start(time));
        Check(time.Date, new Day(time.Date));
        Check(time.TimeOfDay, new Opens(time.TimeOfDay));
        Check(time.InUtc().ToInstant(), new Moment(time.InUtc().ToInstant()));
        Check(time.InZoneStrictly(zone), new Meeting(time.InZoneStrictly(zone)));
        Check(zone, new Zone(zone));
        Check(-Duration.FromMilliseconds(90061001), new Effort(-Duration.FromMilliseconds(90061001)));
        Check(Period.FromYears(1), new Term(Period.FromYears(1)));
        Check(time.Date.ToYearMonth(), new Month(time.Date.ToYearMonth()));
        Check(new AnnualDate(12, 27), new Birthday(new(12, 27)));
        """, "[Thing, AllowDefault] readonly partial record struct Shift2(Offset Value);");

    [Fact]
    public void The_users_format_is_for_text_and_not_for_json() => Evaluate("""
        var day = GermanDay.First;
        Same(day.ToString(), "02.01.2026");
        Same(day.ToString("uuuu", null), "2026");
        Same(GermanDay.Parse("02.01.2026", null), day);
        Same(GermanDay.Parse("02.01.2026"u8, null), day);
        Same(GermanDay.Parse("2026-01-02", null), day);
        Same(JsonSerializer.Serialize(day), "\"2026-01-02\"");
        Same(JsonSerializer.Serialize(new Dictionary<GermanDay, int> { [day] = 1 }), "{\"2026-01-02\":1}");
        var meeting = ShortMeeting.Parse("2026/12/27 08:02 Asia/Bangkok", null);
        Same(meeting.ToString(), "2026/12/27 08:02 Asia/Bangkok");
        Same(meeting.Value.ToInstant(), Instant.FromUtc(2026, 12, 27, 1, 2));
        Same(new Day(new(2026, 12, 27)).ToString("dd", null), "27");
        """);

    [Fact]
    public void The_checks_still_run() => Evaluate("""
        Same(Message<FormatException>(() => Day.Parse("2026-12-13", null)), "'2026-12-13' is not a valid Day. Not on the 13th.");
        Same(Message<JsonException>(() => JsonSerializer.Deserialize<Day>("\"2026-12-13\"")).Contains("Not on the 13th."), true);
        Same(Message<ArgumentException>(() => new Day(default)).StartsWith("Must be set."), true);
        Same(Message<JsonException>(() => JsonSerializer.Deserialize<Release>("null")).Contains("Must be set."), true);
        Same(Message<JsonException>(() => JsonSerializer.Deserialize<Birthday>("null")).StartsWith("The value is not a valid Birthday."), true);
        Same(Message<ArgumentException>(() => new Shift(Offset.Zero)).StartsWith("Must be set."), true);
        Same(JsonSerializer.Deserialize<Unset>("null"), default);
        Same(JsonSerializer.Serialize(default(Unset)), "null");
        Same(JsonSerializer.Deserialize<Maybe>("null").Value, null);
        Same(JsonSerializer.Serialize(new Maybe(new LocalDate(2026, 12, 27))) + JsonSerializer.Serialize(new Maybe(null)), "\"2026-12-27\"null");
        Same(JsonSerializer.Deserialize<PlainDay>("\"2026-12-27\""), PlainDay.Parse("2026-12-27", null));
        Same(JsonSerializer.Deserialize<PlainRelease>("\"1.2\""), PlainRelease.Parse("1.2", null));
        Same(JsonSerializer.Serialize(new PlainRelease(null)), "null");
        """);

    [Fact]
    public void Several_values_are_text_in_their_object() => Evaluate("""
        var zone = DateTimeZoneProviders.Tzdb["Asia/Bangkok"];
        var trip = new Trip(new(2026, 12, 27), null, Period.FromDays(3), null, new(1, 2), zone, new(2026, 1, 2));
        var json = "{\"From\":\"2026-12-27\",\"To\":null,\"Stay\":\"P3D\",\"Break\":null,\"App\":\"1.2\",\"Zone\":\"Asia/Bangkok\",\"Booked\":\"2026-01-02\"}";
        Same(JsonSerializer.Serialize(trip), json);
        Same(JsonSerializer.Deserialize<Trip>(json), trip);
        var longer = trip with { To = new(2027, 1, 3), Break = Period.FromHours(1) };
        Same(JsonSerializer.Deserialize<Trip>(JsonSerializer.Serialize(longer)), longer);
        Same(Message<JsonException>(() => JsonSerializer.Deserialize<Trip>(json.Replace("\"P3D\"", "null"))).Contains("Stay: Must be set."), true);
        Same(Message<JsonException>(() => JsonSerializer.Deserialize<Trip>(json.Replace("P3D", "3"))).Contains("not a valid Trip."), true);
        """);

    [Fact]
    public void Another_type_with_such_a_name_is_left_alone()
    {
        const string Source = """
            [Thing] partial record struct Day(NodaTime.LocalDate Value);
            [Thing] partial record struct Free(NodaTime.Interval Value);
            class ThingAttribute : System.Attribute;
            namespace NodaTime
            {
                public record struct LocalDate(int Day);
                public record struct Interval(int Day);
                namespace Text { public class LocalDatePattern; }
            }
            """;
        new TestProject(Source).Generate(new Generator()).AssertCompiles();
    }

    private static void Evaluate(string statements, string types = "")
    {
        var output = Project.WithFile("Check.cs", $$"""
            #nullable enable
            {{types}}
            public static class Check
            {
                public static void Run()
                {
                    {{statements}}
                }
                static void Same<T>(T actual, T expected, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(actual))] string what = "")
                {
                    if (!EqualityComparer<T>.Default.Equals(actual, expected)) throw new InvalidOperationException($"{what} is '{actual}' ({typeof(T)}) and not '{expected}'");
                }
                static string Message<TException>(Func<object?> action) where TException : Exception
                {
                    try { action(); return ""; }
                    catch (TException error) { return error.Message; }
                }
                static void InCulture(string name, Action action)
                {
                    var before = CultureInfo.CurrentCulture;
                    try { CultureInfo.CurrentCulture = new CultureInfo(name); action(); }
                    finally { CultureInfo.CurrentCulture = before; }
                }
            }
            """).Generate(new Generator()).AssertCompiles();
        output.Result.Diagnostics.ShouldBeEmpty();
        output.Compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static found => found.Severity >= DiagnosticSeverity.Warning && found.Location.SourceTree?.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) == true)
            .ShouldBeEmpty();

        using var image = new MemoryStream();
        output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        image.Position = 0;
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            context.LoadFromStream(image).GetType("Check")!
                .GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.CreateDelegate<Action>()();
        }
        finally
        {
            context.Unload();
        }
    }

    private sealed class Generator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var found = Stencil.Types().WithAttribute("ThingAttribute");
            var hasChecks = new ValueChecks { Format = "FormatAttribute", AllowDefault = "AllowDefaultAttribute", Rule = "RuleAttribute" };
            context.Implement(found.Matching(static type => type.ContainingAssembly.GetTypeByMetadataName("RuleAttribute") is not null),
                ValueFeatures.All | ValueFeatures.WherePossible, hasChecks);
            context.Implement(found.Matching(static type => type.ContainingAssembly.GetTypeByMetadataName("RuleAttribute") is null),
                ValueFeatures.All | ValueFeatures.WherePossible);
            context.Implement(Stencil.Types().WithAttribute("PlainAttribute"), ValueFeatures.All | ValueFeatures.WherePossible);
        }
    }
}
