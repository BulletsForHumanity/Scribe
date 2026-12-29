using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Output;

public class ValueChecksTests
{
    private const string Attributes = """
        using System;
        using System.Collections.Generic;
        using System.Text.Json;
        class ThingAttribute : Attribute;
        class RuleAttribute(string? name = null) : Attribute { public string? Name => name; }
        class InvariantAttribute : Attribute;
        class MadeAttribute : Attribute;
        class OrderAttribute(int position = 0) : Attribute { public int Position => position; public bool Descending { get; set; } }
        class NormalizeAttribute : Attribute;
        class LengthAttribute(int max = int.MaxValue) : Attribute { public int Max => max; public int MinLength { get; set; } }
        class RangeAttribute : Attribute { public RangeAttribute(long min, long max) { } public RangeAttribute(double minimum) { } public RangeAttribute(double minimum, double maximum) { } public RangeAttribute(string unit, int min, int maxExclusive) { } public bool MinimumIsExclusive { get; set; } public bool MaximumIsExclusive { get; set; } public bool ExclusiveMaximum { get; set; } public bool IsMinExclusive { get; set; } public bool Exclusive { get; set; } }
        class MinAttribute : Attribute { public MinAttribute(long limit) { } public MinAttribute(double limit) { } public MinAttribute() { } public bool Exclusive { get; set; } }
        class MaxAttribute : Attribute { public MaxAttribute(long limit) { } public MaxAttribute(double limit) { } }
        class PatternAttribute(string pattern) : Attribute { public string Pattern => pattern; }
        class CharactersAttribute : Attribute { public bool Lower { get; set; } public bool Upper { get; set; } public bool Digits { get; set; } public string? Extra { get; set; } }
        class DisableTrimAttribute : Attribute;
        class AllowEmptyAttribute : Attribute;
        class AllowWhiteSpaceAttribute : Attribute;
        class AllowDefaultAttribute : Attribute;
        class FormatAttribute(string format) : Attribute { public string Format => format; }

        """;

    // Every line is C# that has to be true in a project with the generated code.
    [Theory]
    // Every way in cleans up and checks.
    [InlineData("new Code(\" b204 \").Value == \"B204\" && (new Code(\"b204\") with { Value = \" c1 \" }).Value == \"C1\"")]
    [InlineData("Message<ArgumentException>(() => new Code(\"  \")) == \"Must not be empty. (Parameter 'Value')\"")]
    [InlineData("Message<ArgumentException>(() => new Code(\"a1\") with { Value = \"\" }) == \"Must not be empty. (Parameter 'Value')\"")]
    [InlineData("Message<ArgumentException>(() => new Code(null!)) == \"Must not be empty. (Parameter 'Value')\"")]
    [InlineData("Code.Create(\" a1\").Value == \"A1\" && Message<ArgumentException>(() => Code.Create(\"\")).StartsWith(\"Must not be empty.\")")]
    [InlineData("Code.TryCreate(\" a1\", out var code) && code.Value == \"A1\" && !Code.TryCreate(\"\", out _) && !Code.TryCreate(null, out _)")]
    [InlineData("Code.CheckValue(\" a1\", out var value, out var issues) && value == \"A1\" && issues is null")]
    // Every rule reports, but only when the built-in checks found nothing.
    [InlineData("Issues(\"b913\") == \"There is no floor 9.|There is no room 13.\" && Issues(\"913131313\") == \"Must have at most 8 characters.\" && Issues(\"9131\") == \"Has the wrong format.\"")]
    // Parsing and JSON say what is wrong.
    [InlineData("Code.Parse(\" a1\", null).Value == \"A1\" && Code.Parse(\" a1\".AsSpan(), null).Value == \"A1\" && Code.Parse(\" a1\"u8, null).Value == \"A1\"")]
    [InlineData("Message<FormatException>(() => Code.Parse(\"b13\", null)) == \"'b13' is not a valid Code. There is no room 13.\"")]
    [InlineData("Message<FormatException>(() => Code.Parse(\"b13\".AsSpan(), null)) == \"'b13' is not a valid Code. There is no room 13.\"")]
    [InlineData("Message<FormatException>(() => Code.Parse(\"b13\"u8, null)) == \"'b13' is not a valid Code. There is no room 13.\"")]
    [InlineData("!Code.TryParse(\"b13\", null, out _) && !Code.TryParse(\"b13\".AsSpan(), null, out _) && !Code.TryParse(\"b13\"u8, null, out _) && !Code.TryParse((string?)null, null, out _)")]
    [InlineData("Read<Code>(\"\\\" a1\\\"\").Value == \"A1\" && Json(new Code(\"a1\")) == \"\\\"A1\\\"\"")]
    [InlineData("Message<JsonException>(() => Read<Code>(\"\\\"b13\\\"\")).StartsWith(\"The value is not a valid Code. There is no room 13.\")")]
    [InlineData("Message<JsonException>(() => Read<Code>(\"null\")).StartsWith(\"The value is not a valid Code. Must not be empty.\") && Read<Code?>(\"null\") is null")]
    [InlineData("Read<Dictionary<Code, int>>(\"{\\\"a1\\\":1}\")[new(\"A1\")] == 1 && Message<JsonException>(() => Read<Dictionary<Code, int>>(\"{\\\"b13\\\":1}\")).Contains(\"no room 13\")")]
    // Numbers.
    [InlineData("Message<ArgumentException>(() => new OrderId(0)).StartsWith(\"Must be set.\") && new OrderId(-1).Value == -1 && !OrderId.TryParse(\"0\", null, out _)")]
    [InlineData("Message<FormatException>(() => OrderId.Parse(\"0\", null)) == \"'0' is not a valid OrderId. Must be set.\" && Message<FormatException>(() => OrderId.Parse(\"x\", null)) == \"'x' is not a valid OrderId.\"")]
    [InlineData("Message<FormatException>(() => OrderId.Parse(\"0\"u8, null)).Contains(\"Must be set.\") && Message<FormatException>(() => OrderId.Parse(new byte[] { 0xFF }, null)).Length > 0")]
    [InlineData("Message<JsonException>(() => Read<OrderId>(\"0\")).Contains(\"Must be set.\") && Message<JsonException>(() => Read<Dictionary<OrderId, int>>(\"{\\\"0\\\":1}\")).Contains(\"Must be set.\")")]
    [InlineData("new Percent(0).Value == 0 && new Percent(100).Value == 100 && Message<ArgumentException>(() => new Percent(101)).StartsWith(\"Must be between 0 and 100.\")")]
    [InlineData("new Rate(0.5m).Value == 0.5m && Message<ArgumentException>(() => new Rate(0.4m)).StartsWith(\"Must be at least 0.5.\") && !Ratio.TryCreate(double.NaN, out _) && Ratio.TryCreate(1, out _)")]
    [InlineData("new Flag(false).Value == false && new Zero(0).Value == 0 && Message<ArgumentException>(() => new Token(Guid.Empty)).StartsWith(\"Must be set.\")")]
    [InlineData("Maybe.TryCreate(null, out _) && Maybe.TryCreate(0, out var maybe) && maybe.Value == 0 && Read<Maybe>(\"null\").Value is null && !Maybe.TryCreate(7, out _) && Json(new Maybe(3)) == \"3\" && new Later(0).Value == 0 && !Soon.TryCreate(0, out _)")]
    // What the attributes change.
    [InlineData("new Spaced(\" a \").Value == \" a \" && Message<ArgumentException>(() => new Spaced(\"  \")).StartsWith(\"Must not be only white space.\") && new Blank(\"  \").Value == \"  \" && new Empty(\" \").Value == \"\"")]
    [InlineData("new Slug(\"a-1\").Value == \"a-1\" && Message<ArgumentException>(() => new Slug(\"a-B_\")).StartsWith(\"Must not contain 'B'.\")")]
    [InlineData("Message<ArgumentException>(() => new Pin(\"12\")).StartsWith(\"Must have 4 characters.\") && new Pin(\"1234\").Value == \"1234\"")]
    [InlineData("Read<Unset>(\"null\") == default && Json(default(Unset)) == \"\\\"\\\"\" && !Unset.TryCreate(null, out _) && new Unset(\" \") == default && default(Unset).Value == \"\" && new Unset(\"a\").Value == \"a\"")]
    [InlineData("$\"{new Month(new(2027, 1, 5))}\" == \"2027-01\" && new Month(new(2027, 1, 5)).ToString(\"dd\", null) == \"05\" && Month.Parse(\"2027-01-05\", null).ToString() == \"2027-01\"")]
    // Text in the user's format can be read again.
    [InlineData("new GermanDay(new(2026, 2, 1)) is var day && GermanDay.Parse(day.ToString(), null) == day && GermanDay.TryParse(\"27.12.2026\".AsSpan(), null, out var span) && span.Value == new DateOnly(2026, 12, 27) && GermanDay.Parse(\"01.02.2026\"u8, null) == day")]
    [InlineData("GermanDay.Parse(\"2026-02-01\", null).Value == new DateOnly(2026, 2, 1) && !GermanDay.TryParse(\"x\", null, out _) && !GermanDay.TryParse((string?)null, null, out _) && Message<FormatException>(() => GermanDay.Parse(\"32.12.2026\", null)) == \"'32.12.2026' is not a valid GermanDay.\"")]
    [InlineData("GermanDay.Parse(new GermanDay(new(2026, 2, 1)).ToString(null, new System.Globalization.CultureInfo(\"th-TH\")), new System.Globalization.CultureInfo(\"th-TH\")).Value == new DateOnly(2026, 2, 1)")]
    [InlineData("InCulture(\"th-TH\", () => GermanDay.Parse(new GermanDay(new(2026, 2, 1)).ToString(), null).Value == new DateOnly(2026, 2, 1))")]
    [InlineData("new Clock(new(14, 5)) is var clock && Clock.Parse(clock.ToString(), null) == clock && Clock.Parse(\"14.05\"u8, null) == clock")]
    [InlineData("new Stamp(new(2026, 2, 1, 14, 5, 0)) is var stamp && Stamp.Parse(stamp.ToString(), null) == stamp && Stamp.Parse(\"2026-02-01T14:05:00Z\", null).Value.Kind == DateTimeKind.Utc")]
    [InlineData("new Moment(new(2026, 2, 1, 14, 5, 0, TimeSpan.FromHours(7))) is var moment && Moment.Parse(moment.ToString(), null) == moment && Moment.Parse(moment.ToString(), null).Value.Offset == TimeSpan.FromHours(7)")]
    [InlineData("new Lap(new(0, 5, 30)) is var lap && lap.ToString() == \"05:30\" && Lap.Parse(\"05:30\", null) == lap && Lap.Parse(\"05:30\"u8, null) == lap && Lap.Parse(\"00:05:30\", null) == lap")]
    [InlineData("!GermanDay.TryParse(\"1.2.2026\", null, out _) && !GermanDay.TryParse(\"01.13.2026\", null, out _) && !Stamp.TryParse(\"1.2.2026 14:05\", null, out _) && !Lap.TryParse(\"5:30\", null, out _) && !Clock.TryParse(\"2 PM\", null, out _)")]
    [InlineData("Stamp.Parse(\"2026-02-01\", null).Value.Day == 1 && Stamp.Parse(\"2026-02-01T14:05\", null).Value.Minute == 5 && Stamp.Parse(\"2026-02-01T14:05:00.1234567\", null).Value.Ticks % 10000000 == 1234567 && Clock.Parse(\"14:05:01.5\", null).Value.Millisecond == 500 && Lap.Parse(\"1.00:05:30.5\", null).Value == new TimeSpan(1, 0, 5, 30, 500)")]
    [InlineData("Moment.Parse(\"2026-02-01T14:05:00+07:00\", null).Value.Offset.Hours == 7 && Moment.Parse(\"2026-02-01T14:05:00Z\", null).Value == Noon.AddMinutes(125)")]
    [InlineData("new Sortable(Noon.UtcDateTime) is var time && Sortable.Parse(time.ToString(), null) is var again && again == time && again.Value.Kind == DateTimeKind.Utc")]
    [InlineData("new Rfc(Noon.UtcDateTime) is var time && Rfc.Parse(time.ToString(), null) is var again && again == time && again.Value.Kind == DateTimeKind.Utc")]
    [InlineData("new Quoted(Noon.UtcDateTime) is var time && Quoted.Parse(time.ToString(), null) is var again && again == time && again.Value.Kind == DateTimeKind.Utc")]
    [InlineData("new Plain(Noon.UtcDateTime) is var time && Plain.Parse(time.ToString(), null) is var again && again == time && again.Value.Kind == DateTimeKind.Utc")]
    [InlineData("new Full(Noon.UtcDateTime) is var time && Full.Parse(time.ToString(), null) is var again && again == time && again.Value.Kind == DateTimeKind.Utc")]
    [InlineData("SortableOffset.Parse(new SortableOffset(Noon).ToString(), null).Value == Noon && SortableOffset.Parse(\"2026-02-01 12:00:00Z\", null).Value.Offset == TimeSpan.Zero")]
    [InlineData("new Hex(16).ToString() == \"10\" && Hex.Parse(\"10\", null).Value == 16 && Hex.Parse(\"10\".AsSpan(), null).Value == 16 && Hex.Parse(\"10\"u8, null).Value == 16 && Hex.Parse(new Hex(-1).ToString(), null).Value == -1 && !Hex.TryParse(\"1G\", null, out _)")]
    [InlineData("new Bits(5).ToString() == \"00000101\" && Bits.Parse(\"00000101\", null).Value == 5 && !Bits.TryParse(\"2\", null, out _)")]
    [InlineData("new Portion(0.29).ToString() == \"29 %\" && Portion.Parse(\"29 %\", null).Value == 0.29 && Portion.Parse(\"29%\"u8, null).Value == 0.29 && Portion.Parse(\"0.29\".AsSpan(), null).Value == 0.29 && Portion.Parse(\"-29 %\", null).Value == -0.29 && !Portion.TryParse(\"%\", null, out _) && !Portion.TryParse((string?)null, null, out _)")]
    [InlineData("Portion.Parse(new Portion(0.29).ToString(null, new System.Globalization.CultureInfo(\"fr-FR\")), new System.Globalization.CultureInfo(\"fr-FR\")).Value == 0.29")]
    [InlineData("System.Linq.Enumerable.All(System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.SpecificCultures), culture => Portion.Parse(new Portion(0.29).ToString(null, culture), culture).Value == 0.29 && Portion.Parse(new Portion(-12.5).ToString(null, culture), culture).Value == -12.5)")]
    [InlineData("Discount.Parse(new Discount(0.125m).ToString(), null).Value == 0.125m && new Quoted100(5m).ToString() == \"5%\" && !Quoted100.TryParse(\"5%\", null, out _)")]
    [InlineData("InCulture(\"de-DE\", () => Cost.Parse(new Cost(1234.5m).ToString(), null).Value == 1234.5m && Grouped.Parse(new Grouped(1234567).ToString(), null).Value == 1234567 && Custom.Parse(new Custom(1234567).ToString(), null).Value == 1234567)")]
    [InlineData("Science.Parse(new Science(1200m).ToString(), null).Value == 1200m && ScienceInt.Parse(new ScienceInt(1200).ToString(), null).Value == 1200 && Fixed.Parse(new Fixed(12).ToString(), null).Value == 12 && Money2.Parse(new Money2(-12.5m).ToString(), null).Value == -12.5m && Padded.Parse(new Padded(7).ToString(), null).Value == 7")]
    [InlineData("JsonSerializer.Serialize(new Dictionary<Hex, int> { [new(16)] = 1 }) is var hex && hex == \"{\\\"16\\\":1}\" && Read<Dictionary<Hex, int>>(hex).ContainsKey(new(16)) && Json(new Hex(16)) == \"16\"")]
    [InlineData("Lap.Parse(\"-00:05:30\", null).Value == -new TimeSpan(0, 5, 30) && Lap.Parse(\"-1.00:05:30.5\", null).Value == -new TimeSpan(1, 0, 5, 30, 500) && !Lap.TryParse(\"-5:30\", null, out _)")]
    [InlineData("System.Linq.Enumerable.All(System.Linq.Enumerable.Range(1, 10000), i => new Exact(i / 10000.0) is var exact && Exact.Parse(exact.ToString(), null) == exact) && Tiny.Parse(new Tiny((Half)700).ToString(), null).Value == (Half)700")]
    [InlineData("System.Linq.Enumerable.All(System.Linq.Enumerable.Range(0, 12), pattern => new System.Globalization.NumberFormatInfo { PercentNegativePattern = pattern } is var numbers && Exact.Parse(new Exact(-0.07).ToString(null, numbers), numbers).Value == -0.07)")]
    [InlineData("new Booked(-1234).ToString() == \"(1,234)\" && Booked.Parse(\"(1,234)\", null).Value == -1234 && Booked.Parse(\"1,234\", null).Value == 1234")]
    [InlineData("KeyIsValue(new Stamp(new(2026, 2, 1, 14, 5, 6))) && KeyIsValue(new Stamp(Noon.UtcDateTime.AddTicks(1200))) && KeyIsValue(new Moment(Noon)) && KeyIsValue(new Moment(Noon.ToOffset(TimeSpan.FromHours(7)))) && KeyIsValue(new Clock(new(14, 5))) && KeyIsValue(new Clock(new(14, 5, 6, 500))) && KeyIsValue(new GermanDay(new(2026, 2, 1)))")]
    [InlineData("JsonSerializer.Serialize(new Dictionary<Flag, int> { [new(true)] = 1 }) is var flags && flags == \"{\\\"True\\\":1}\" && Read<Dictionary<Flag, int>>(flags).ContainsKey(new(true)) && Read<Dictionary<Flag, int>>(\"{\\\"false\\\":1}\").ContainsKey(new(false))")]
    [InlineData("Json(default(Empty)) == \"null\" && Read<Empty>(\"null\") == default && JsonSerializer.Serialize(new Dictionary<Empty, int> { [default] = 1 }) == \"{\\\"\\\":1}\" && Message<JsonException>(() => Read<Name>(\"\\\"\\\"\")).Length > 0")]
    [InlineData("JsonSerializer.Serialize(new Dictionary<Access, int> { [new(Role.Member)] = 1 }) is var roles && roles == \"{\\\"Member\\\":1}\" && Read<Dictionary<Access, int>>(roles).ContainsKey(new(Role.Member))")]
    [InlineData("JsonSerializer.Serialize(new Dictionary<Link, int> { [new(new Uri(\"http://a.b\"))] = 1 }) is var links && links == \"{\\\"http://a.b\\\":1}\" && Read<Dictionary<Link, int>>(links).ContainsKey(new(new Uri(\"http://a.b\")))")]
    // Without a provider, text is the same on every computer. With one, it is what .NET writes and reads.
    [InlineData("Everywhere(() => new Rate(1.5m).ToString() == \"1.5\" && Rate.Parse(\"1.5\", null).Value == 1.5m && ReadsBack(new Rate(1234.5m)) && ReadsBack(new OrderId(-1234)) && ReadsBack(new Double(-1.5e300)))")]
    [InlineData("Everywhere(() => ReadsBack(new Cost(1234.5m)) && ReadsBack(new Portion(0.29)) && ReadsBack(new Portion(-7)) && ReadsBack(new Grouped(1234567)) && ReadsBack(new GermanDay(new(2026, 2, 1))) && ReadsBack(new Swapped(new(2026, 2, 1))) && ReadsBack(new Sortable(Noon.UtcDateTime)) && ReadsBack(new Slashed(new(2026, 2, 1))))")]
    [InlineData("Everywhere(() => new Due(new(2026, 2, 1)).ToString() == \"2026-02-01\" && ReadsBack(new Due(new(2026, 2, 1))) && ReadsBack(new Opens(new TimeOnly(18, 30).Add(new(1)))) && ReadsBack(new Took(new(1, 2, 3, 4, 5))) && ReadsBack(new Sent(Noon.UtcDateTime.AddTicks(1))) && Sent.Parse(\"2026-02-01T04:05:06Z\", null).Value.Kind == DateTimeKind.Utc)")]
    [InlineData("Everywhere(() => $\"{new Cost(1234.5m)}|{new Cost(1234.5m):0.0}|{new Rate(1.5m)}|{new Due(new(2026, 2, 1)):yyyy}\" == \"1,234.50|1234.5|1.5|2026\" && string.Format(\"{0}|{1}\", new Rate(1.5m), new Due(new(2026, 2, 1))) == \"1.5|2026-02-01\" && new System.Text.StringBuilder().Append($\"{new Rate(1.5m)}\").AppendFormat(\"{0}\", new Rate(1.5m)).ToString() == \"1.51.5\" && string.Concat(new Rate(1.5m), \"\", new Rate(2.5m)) == \"1.52.5\")")]
    [InlineData("Everywhere(() => new Slashed(new(2026, 2, 1)).ToString() == \"01/02/2026\" && !Slashed.TryParse(\"1.2.2026\", null, out _) && !Slashed.TryParse(\"1/2/2026\", null, out _) && Slashed.Parse(\"2026-02-01\", null).Value.Month == 2)")]
    [InlineData("Everywhere(() => Json(new Rate(1.5m)) == \"1.5\" && Json(new Due(new(2026, 2, 1))) == \"\\\"2026-02-01\\\"\" && KeyIsValue(new Due(new(2026, 2, 1))) && KeyIsValue(new Sent(Noon.UtcDateTime.AddTicks(1))) && KeyIsValue(new Opens(new(18, 30, 5))) && KeyIsValue(new Took(new(1, 2, 3, 4, 5))) && JsonSerializer.Serialize(new Dictionary<Rate, int> { [new(1.5m)] = 1 }) == \"{\\\"1.5\\\":1}\")")]
    [InlineData("new Rate(1.5m).ToString(null, German) == \"1,5\" && Rate.Parse(\"1,5\", German).Value == 1.5m && string.Create(German, $\"{new Cost(1234.5m)}|{new Due(new(2026, 2, 1))}|{new Opens(new(18, 30, 5))}|{new GermanDay(new(2026, 2, 1))}\") == \"1.234,50|01.02.2026|18:30|01.02.2026\" && Due.Parse(\"01.02.2026\", German).Value.Month == 2 && Slashed.Parse(\"01.02.2026\", German).Value.Month == 2")]
    [InlineData("new Due(new(2026, 2, 1)).ToString(null, new System.Globalization.CultureInfo(\"th-TH\")) == new DateOnly(2026, 2, 1).ToString(new System.Globalization.CultureInfo(\"th-TH\")) && new Due(new(2026, 2, 1)).ToString(\"yyyy\", new System.Globalization.CultureInfo(\"th-TH\")) == \"2569\"")]
    // Whoever passes the invariant culture wants the same text as without one.
    [InlineData("string.Create(System.Globalization.CultureInfo.InvariantCulture, $\"{new Due(new(2026, 2, 1))}|{new Sent(Noon.UtcDateTime)}|{new Rate(1.5m)}\") == \"2026-02-01|2026-02-01T12:00:00.0000000Z|1.5\"")]
    [InlineData("JsonSerializer.Serialize(new Dictionary<Swapped, int> { [new(new(2026, 2, 1))] = 1 }) is var keys && keys == \"{\\\"2026-02-01\\\":1}\" && Read<Dictionary<Swapped, int>>(keys).ContainsKey(new(new(2026, 2, 1))) && Read<Swapped>(\"\\\"2026-02-01\\\"\").Value.Month == 2")]
    [InlineData("!Grade.TryCreate(6, out _) && Grade.TryCreate(5, out _) && Grade.TryCreate(0, out _) && Message<ArgumentException>(() => new Grade(6)).StartsWith(\"Must be at least 0 and less than 6.\")")]
    [InlineData("!Below.TryCreate(1, out _) && Below.TryCreate(0.99, out _) && Below.TryCreate(0, out _) && Message<ArgumentException>(() => new Below(1)).StartsWith(\"Must be at least 0 and less than 1.\")")]
    [InlineData("!Between.TryCreate(1, out _) && Between.TryCreate(2, out _) && Between.TryCreate(3, out _) && Message<ArgumentException>(() => new Between(4)).StartsWith(\"Must be more than 1 and at most 3.\")")]
    [InlineData("!Inside.TryCreate(1, out _) && Inside.TryCreate(2, out _) && !Inside.TryCreate(3, out _)")]
    [InlineData("!Page.TryCreate(0, out _) && Page.TryCreate(1, out _) && Page.TryCreate(int.MaxValue, out _) && Message<ArgumentException>(() => new Page(-1)).StartsWith(\"Must be at least 1.\")")]
    [InlineData("AtMost.TryCreate(-5, out _) && AtMost.TryCreate(0, out _) && AtMost.TryCreate(1.5m, out _) && Message<ArgumentException>(() => new AtMost(1.6m)).StartsWith(\"Must be at most 1.5.\")")]
    [InlineData("Both.TryCreate(1, -1, out _) && Both.TryCreate(9, 0, out _) && Message<ArgumentException>(() => new Both(10, 1)) == \"X: Must be between 1 and 9. Y: Must be at most 0.\"")]
    [InlineData("!Positive.TryCreate(0, out _) && Positive.TryCreate(0.1, out _) && !Positive.TryCreate(double.NaN, out _)")]
    // Several values.
    [InlineData("Book().Room.Value == \"B204\" && Book().Guest == \"Ada L\" && Book() == Book() && Book().GetHashCode() == Book().GetHashCode() && Book().ToString().Contains(\"Guest = Ada L\")")]
    [InlineData("Message<ArgumentException>(() => new Booking(new(\"b204\"), \"Ada\", 3, 2)) == \"Guest: Please enter first and last name.\"")]
    [InlineData("Message<ArgumentException>(() => new Booking(default, \"\", 0, 2)) == \"Room: Must be set. Guest: Must not be empty. From: Must be set.\"")]
    [InlineData("Message<ArgumentException>(() => new Booking(new(\"b204\"), \"Ada L\", 40, 3)) == \"To must be after From. Too early.\"")]
    [InlineData("Booking.TryCreate(new(\"b204\"), \" Ada L\", 1, 2, out var booking) && booking.Guest == \"Ada L\" && !Booking.TryCreate(new(\"b204\"), null, 1, 2, out _) && !Booking.TryCreate(new(\"b204\"), \"Ada L\", 2, 1, out _)")]
    [InlineData("Booking.CheckGuest(\" Ada L \", out var guest, out _) && guest == \"Ada L\" && !Booking.CheckTo(0, out _, out var issues) && issues[0] == \"Must be set.\"")]
    [InlineData("typeof(Booking).GetProperty(\"To\")!.SetMethod!.IsPrivate && typeof(Address).GetProperty(\"Zip\")!.SetMethod!.IsPublic && Book().Extend(9).To == 9")]
    [InlineData("Json(Book()) == \"{\\\"Room\\\":\\\"B204\\\",\\\"guest\\\":\\\"Ada L\\\",\\\"From\\\":1,\\\"To\\\":2}\" && Read<Booking>(Json(Book())) == Book()")]
    [InlineData("Read<Booking>(\"{\\\"To\\\":2,\\\"x\\\":[{}],\\\"From\\\":1,\\\"guest\\\":\\\"Ada L\\\",\\\"Room\\\":\\\"b204\\\"}\") == Book()")]
    [InlineData("Message<JsonException>(() => Read<Booking>(\"{}\")).StartsWith(\"The value is not a valid Booking. Room: Must be set. Guest: Must not be empty. From: Must be set. To: Must be set.\")")]
    [InlineData("Message<JsonException>(() => Read<Booking>(\"3\")).Contains(\"Must be an object.\") && Message<JsonException>(() => Read<Booking>(Json(Book()).Replace(\"\\\"To\\\":2\", \"\\\"To\\\":1\"))).Contains(\"To must be after From.\")")]
    [InlineData("Web(Home()) == \"{\\\"street\\\":\\\"S 1\\\",\\\"line2\\\":null,\\\"zip\\\":{\\\"number\\\":5,\\\"area\\\":\\\"a\\\"}}\" && ReadWeb<Address>(Web(Home()).ToUpperInvariant().Replace(\"NULL\", \"null\")).Zip.Number == 5")]
    [InlineData("(Home() with { Street = \" T \" }).Street == \"T\" && Message<ArgumentException>(() => Home() with { Street = \"\" }) == \"Must not be empty. (Parameter 'Street')\" && Home().Line2 is null")]
    [InlineData("Address.TryCreate(\"a\", \" b\", new(1, \"a\"), out var address) && address.Line2 == \"b\" && (address with { }) == address && Read<Address?>(\"null\") is null")]
    [InlineData("new Zip(1, \"b\").CompareTo(new Zip(2, \"a\")) > 0 && new Zip(1, \"a\").CompareTo(new Zip(1, \"b\")) < 0 && new Zip(1, \"a\").CompareTo(new Zip(1, \"a\")) == 0 && new Zip(2, \"a\") < new Zip(1, \"a\")")]
    [InlineData("Home().CompareTo(Home() with { Zip = new(6, \"a\") }) > 0 && Home().CompareTo(Home() with { Street = \"T\" }) < 0 && !typeof(IComparable).IsAssignableFrom(typeof(Booking))")]
    // What the user says about JSON.
    [InlineData("Json(new User(\"max\", \"secret\", null, 0, null)) == \"{\\\"Name\\\":\\\"max\\\",\\\"Note\\\":null}\" && Json(new User(\"max\", null, 1, 2, \"n\")) == \"{\\\"Name\\\":\\\"max\\\",\\\"Age\\\":1,\\\"Score\\\":2,\\\"Note\\\":\\\"n\\\"}\"")]
    [InlineData("Read<User>(\"{\\\"Name\\\":\\\"max\\\",\\\"Password\\\":\\\"x\\\",\\\"Age\\\":1,\\\"Score\\\":2}\") == new User(\"max\", null, 1, 2, null)")]
    [InlineData("JsonSerializer.Serialize(new User(\"max\", null, null, 0, null), new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }) == \"{\\\"Name\\\":\\\"max\\\",\\\"Note\\\":null}\"")]
    [InlineData("JsonSerializer.Serialize(new Points(0, null), new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault }) == \"{}\" && Json(new Points(0, null)) == \"{\\\"Count\\\":0,\\\"Note\\\":null}\"")]
    [InlineData("JsonSerializer.Serialize(new Dictionary<Month, int> { [new(new(2027, 1, 5))] = 1 }) == \"{\\\"2027-01-05\\\":1}\"")]
    [InlineData("Json(new Login(\"max\", \"in\", \"out\")) == \"{\\\"Name\\\":\\\"max\\\",\\\"Out\\\":\\\"out\\\"}\" && Read<Login>(\"{\\\"Name\\\":\\\"max\\\",\\\"In\\\":\\\"in\\\",\\\"Out\\\":\\\"out\\\"}\") == new Login(\"max\", \"in\", null)")]
    // Names that generated code uses too.
    [InlineData("new Clash(\"a\", 1, true, 2, \"b\", 3, 4, 5).IsValid && Clash.TryCreate(\"a\", 1, true, 2, \"b\", 3, 4, 5, out _) && !Clash.TryCreate(\"a\", 1, true, 2, \"b\", 3, 4, 9, out _) && new Found(1).Valid == 1 && new Twice(1, 2, 3).Name == 2")]
    [InlineData("new Permissions(true, false).Create && Permissions.TryCreate(true, false, out _) && Read<Permissions>(Json(new Permissions(true, false))).Create && new Made2(3).Create == 3")]
    // Attributes that C# drops from the property.
    [InlineData("typeof(Tagged).GetProperty(\"Value\")!.IsDefined(typeof(ManyAttribute), false) && ((TagAttribute)Attribute.GetCustomAttribute(typeof(Tagged).GetProperty(\"Value\")!, typeof(TagAttribute))!).All == \"a,b|0.5|Infinity|System.Int64|System.String|Today|\"")]
    // Limits.
    [InlineData("new Share(0.1f).Value == 0.1f && !Share.TryCreate(0.2f, out _) && new Commented(\"12\").Value == \"12\" && !Commented.TryCreate(\"12a\", out _)")]
    // Classes, and what the user wrote.
    [InlineData("new Name(\" a \") == Name.Create(\"a\") && Name.TryCreate(\" a\", out var name) && name.Value == \"a\" && (name with { }).Value == \"a\" && (name with { Value = \" b\" }).Value == \"b\"")]
    [InlineData("Message<ArgumentException>(() => new Name(\"a\") with { Value = \"\" }).StartsWith(\"Must not be empty.\") && !Name.TryCreate(\"\", out _) && Read<Name?>(\"null\") is null")]
    [InlineData("Name.Parse(\" a \", null).ToString() == \"a\" && new Copied(\"a\").Value == \"a\" && Copied.TryCreate(\" b\", out var copied) && copied.Value == \"b\"")]
    [InlineData("new Link(new Uri(\"http://a.b\")).Value.Host == \"a.b\" && Message<ArgumentException>(() => new Link(null!)).StartsWith(\"Must be set.\")")]
    [InlineData("Own.Create(\"x\").Value == \"own\" && Message<ArgumentException>(() => new Own(\"\")).StartsWith(\"Must not be empty.\") && Own.TryCreate(\"a\", out var own) && own.Value == \"a\"")]
    [InlineData("Valid.TryCreate(2, out _) && Message<ArgumentException>(() => new Valid(3)).StartsWith(\"Is not valid.\")")]
    [InlineData("Constant.First.Value == \"a1\"")]
    [InlineData("Changed() == 7 && new Outer<string>.Inner(3).Number == 3 && !Outer<string>.Inner.TryCreate(0, out _) && new Shop.Json(3).@int == 3 && !Shop.Json.TryCreate(0, out _)")]
    [InlineData("typeof(Code).GetProperty(\"Value\")!.IsDefined(typeof(ObsoleteAttribute), false)")]
    // A slow pattern gives up, and text with the wrong length doesn't get there.
    [InlineData("Within(10, () => !Slow.TryCreate(new string('a', 40) + \"!\", out _)) && Within(10, () => Message<JsonException>(() => Read<Slow>($\"\\\"{new string('a', 40)}!\\\"\")).Contains(\"Has the wrong format.\"))")]
    [InlineData("Within(2, () => !Slow.TryCreate(new string('a', 50) + \"!\", out _)) && Slow.TryCreate(\"aaa\", out _)")]
    // A character that takes two chars is one character.
    [InlineData("Message<ArgumentException>(() => new Slug(\"a\U0001F600\")).StartsWith(\"Must not contain '\U0001F600'.\") && Message<ArgumentException>(() => new Slug(\"a\\uD83D\")).StartsWith(\"Must not contain '\\uD83D'.\")")]
    [InlineData("Faces.TryCreate(\"\U0001F600a\U0001F680\", out _) && !Faces.TryCreate(\"\U0001F601\", out _) && !Faces.TryCreate(\"\U0001F601a\", out _) && !Faces.TryCreate(\"b\", out _) && Face.TryCreate(\"\U0001F600\", out _) && !Face.TryCreate(\"a\", out _)")]
    // A normalizing method can say that nothing is left.
    [InlineData("!Cleared.TryCreate(\"x\", out _) && Message<ArgumentException>(() => new Cleared(\"x\")).StartsWith(\"Must not be empty.\") && new Cleared(\"y\").Value == \"yy\"")]
    [InlineData("new Optional(\"x\").Value is null && new Optional(\"y\").Value == \"y\" && Message<ArgumentException>(() => new Moved(new(\"http://x\"))).StartsWith(\"Must be set.\")")]
    // The options for JSON mean the same as for an ordinary record.
    [InlineData("SameJson<int, OrderId>(\"\\\"5\\\"\", \"\\\"-5\\\"\", \"\\\" 5\\\"\", \"\\\"5.0\\\"\", \"\\\"\\\"\", \"\\\"1,000\\\"\", \"\\\"x\\\"\", \"5\", \"true\", \"\\\"99999999999\\\"\")")]
    [InlineData("SameJson<double, Double>(\"\\\"5\\\"\", \"\\\"-5.5e1\\\"\", \"\\\"nan\\\"\", \"\\\"1e999\\\"\", \"\\\"-1e999\\\"\", \"\\\"infinity\\\"\", \"\\\" 5\\\"\", \"\\\"1,000\\\"\", \"\\\"\\\"\") && SameJson<decimal, Rate>(\"\\\"5.10\\\"\", \"\\\"(5)\\\"\") && SameJson<byte, Small>(\"\\\"5\\\"\", \"\\\"256\\\"\")")]
    [InlineData("SameJson<PlainPlayer, Player>(\"{\\\"Name\\\":\\\"a\\\",\\\"Level\\\":\\\"5\\\",\\\"Best\\\":\\\"6\\\",\\\"Rank\\\":\\\"7\\\"}\", \"{\\\"Name\\\":\\\"a\\\",\\\"Level\\\":5,\\\"X\\\":[1]}\", \"{\\\"Name\\\":\\\"a\\\",\\\"Level\\\":5,\\\"Secret\\\":{}}\", \"{\\\"Name\\\":\\\"a\\\",\\\"Level\\\":5,\\\"Written\\\":\\\"b\\\"}\")")]
    [InlineData("SameJson<PlainTrip, Trip>(\"{\\\"Start\\\":\\\"2026-02-01T00:00:00Z\\\",\\\"Price\\\":1.50,\\\"Seats\\\":2,\\\"Weight\\\":1E+20,\\\"App\\\":null,\\\"Row\\\":\\\"A\\\"}\")")]
    // Converters in the options.
    [InlineData("Converted(new Sent(DateTime.UnixEpoch.AddSeconds(5)), \"5\", new Odd<DateTime>(value => (long)(value - DateTime.UnixEpoch).TotalSeconds, value => DateTime.UnixEpoch.AddSeconds(value)))")]
    [InlineData("Converted(new Rate(1.5m), \"150\", new Odd<decimal>(value => (long)(value * 100), value => value / 100m)) && Converted(new Small(5), \"-5\", new Odd<byte>(value => -value, value => (byte)-value))")]
    [InlineData("Converted(new Letter('A'), \"65\", new Odd<char>(value => value, value => (char)value)) && Converted(new Release(new(3, 0)), \"3\", new Odd<Version>(value => value.Major, value => new((int)value, 0)))")]
    [InlineData("Converted(new Trip(DateTime.UnixEpoch, 1.5m, 2, 0.5, new(3, 0), 'A'), \"{\\\"Start\\\":\\\"1970-01-01T00:00:00Z\\\",\\\"Price\\\":1.5,\\\"Seats\\\":2,\\\"Weight\\\":0.5,\\\"App\\\":3,\\\"Row\\\":\\\"A\\\"}\", new Odd<Version>(value => value.Major, value => new((int)value, 0)))")]
    public void The_generated_checks_work(string check) => Evaluate(check).ShouldBeTrue(check);

    [Theory]
    [InlineData("Message<JsonException>(() => Read<Invitation>(\"{\\\"Email\\\":\\\"a\\\"}\")).StartsWith(\"The value is not a valid Invitation. Role: Must be set. IsPaid: Must be set. Seats: Must be set.\")")]
    // Everything else that is wrong is reported too, but not what depends on the missing value.
    [InlineData("Message<JsonException>(() => Read<Invitation>(\"{\\\"Role\\\":77,\\\"Seats\\\":10}\")).StartsWith(\"The value is not a valid Invitation. Email: Must not be empty. Role: Must be a known Role. IsPaid: Must be set. Seats: Must be between 0 and 9.\")")]
    [InlineData("Message<JsonException>(() => Read<Invitation>(\"{\\\"Email\\\":\\\"a\\\",\\\"Role\\\":0,\\\"Seats\\\":0}\")).StartsWith(\"The value is not a valid Invitation. IsPaid: Must be set.\") && !Message<JsonException>(() => Read<Invitation>(\"{\\\"Email\\\":\\\"a\\\",\\\"Role\\\":0,\\\"Seats\\\":0}\")).Contains(\"pay\")")]
    [InlineData("Message<JsonException>(() => Read<Invitation>(\"{\\\"Email\\\":\\\"a\\\",\\\"Role\\\":0,\\\"IsPaid\\\":false,\\\"Seats\\\":0}\")).Contains(\"An admin has to pay.\")")]
    // What was sent as the default is an answer.
    [InlineData("Read<Invitation>(\"{\\\"Email\\\":\\\"a\\\",\\\"Role\\\":1,\\\"IsPaid\\\":false,\\\"Seats\\\":0}\") == new Invitation(\"a\", Role.Member, false, null, 0, false) && Read<Invitation>(\"{\\\"Email\\\":\\\"a\\\",\\\"Role\\\":0,\\\"IsPaid\\\":true,\\\"Seats\\\":0}\").Role == Role.Admin")]
    // What JSON leaves out on purpose isn't missing, so everything that is written can be read.
    [InlineData("Json(new Conditions(true, false, false, false, false)) == \"{\\\"Out\\\":false,\\\"Never\\\":false,\\\"Plain\\\":false}\" && Read<Conditions>(\"{\\\"Never\\\":false,\\\"Plain\\\":false}\") == new Conditions(false, false, false, false, false)")]
    [InlineData("Message<JsonException>(() => Read<Conditions>(\"{}\")).StartsWith(\"The value is not a valid Conditions. Never: Must be set. Plain: Must be set.\")")]
    [InlineData("JsonSerializer.Serialize(new Conditions(false, false, false, false, false), NoDefaults) == \"{\\\"Out\\\":false,\\\"Never\\\":false}\" && JsonSerializer.Deserialize<Conditions>(\"{\\\"Never\\\":false}\", NoDefaults) == new Conditions(false, false, false, false, false)")]
    [InlineData("Json(new Input(true, false)) == \"{\\\"IsNew\\\":false}\" && Read<Input>(\"{\\\"IsNew\\\":false}\") == new Input(false, false)")]
    // The user's own default says what a missing value means.
    [InlineData("SameJson<PlainPreset, Preset>(\"{\\\"Name\\\":\\\"a\\\",\\\"Unset\\\":1}\", \"{\\\"Name\\\":\\\"a\\\",\\\"Unset\\\":1,\\\"News\\\":false,\\\"Role\\\":0,\\\"Next\\\":null,\\\"Note\\\":null}\") && Read<Preset>(\"{\\\"Name\\\":\\\"a\\\",\\\"Unset\\\":1}\").Hidden && Message<JsonException>(() => Read<Preset>(\"{\\\"Name\\\":\\\"a\\\"}\")).Contains(\"Unset: Must be set.\")")]
    [InlineData("JsonSerializer.Serialize(new Kept(\"a\", false, null, Role.Admin), NoDefaults) == \"{\\\"Name\\\":\\\"a\\\",\\\"News\\\":false,\\\"Most\\\":null,\\\"Role\\\":0}\" && JsonSerializer.Deserialize<Kept>(JsonSerializer.Serialize(new Kept(\"a\", false, null, Role.Admin), NoDefaults), NoDefaults) == new Kept(\"a\", false, null, Role.Admin)")]
    // Enums, however the value gets there.
    [InlineData("new Access((Role)1).Value == Role.Member && new Access((Role)5).Value == (Role)5 && new Access(Role.@class).Value == (Role)6 && Message<ArgumentException>(() => new Access((Role)77)).StartsWith(\"Must be a known Role.\") && Message<JsonException>(() => Read<Access>(\"77\")).Contains(\"Must be a known Role.\")")]
    [InlineData("Granted.TryCreate(Rights.Read | Rights.Delete, out _) && !Granted.TryCreate((Rights)4, out _) && !Granted.TryCreate((Rights)5, out _) && !Granted.TryCreate(0, out _) && NoRights.TryCreate(0, out _)")]
    [InlineData("AnyHour.TryCreate(0, out _) && AnyHour.TryCreate(Hour.One, out _) && !AnyHour.TryCreate((Hour)2, out _) && Counted.TryCreate((Token2)5, out _)")]
    public void Missing_values_and_unknown_enums_can_be_refused(string check) => Evaluate(check, isStrict: true).ShouldBeTrue(check);

    [Fact]
    public void Missing_values_and_unknown_enums_are_fine_unless_refused() =>
        Evaluate("Read<Invitation>(\"{\\\"Email\\\":\\\"a\\\",\\\"IsPaid\\\":true}\").Role == Role.Admin && new Access((Role)77).Value == (Role)77 && Read<Preset>(\"{\\\"Name\\\":\\\"a\\\",\\\"Unset\\\":1}\").News").ShouldBeTrue();

    [Fact]
    public void An_exception_from_a_rule_is_not_hidden() =>
        Evaluate("Message<DivideByZeroException>(() => Broken.TryCreate(\"a\", out _)).Length > 0").ShouldBeTrue();

    [Theory]
    [InlineData("[Thing] partial record struct A(int X, int Y) { public int Z { get; set; } }",
        "it has to be a record that isn't abstract and has all its values in parentheses, like 'record A(int X, int Y, int Z)'")]
    [InlineData("[Thing] partial record struct A(int X, string Y) { [Rule] static string? {|No|}(int z) => null; }",
        "the parameter of 'No' names the value, so it has to be 'x' or 'y', not 'z'")]
    [InlineData("[Thing] partial record struct A(int X, string Y) { [Rule] static string? {|No|}(int y) => null; }",
        "'No' has to look like 'static string? No(string y)'")]
    [InlineData("[Thing] partial record struct A(int X, string Y) { [Rule(\"Z\")] static string? {|No|}(int y) => null; }",
        "'No' is for 'Z', which isn't a value of the type")]
    [InlineData("[Thing] partial record struct A(int X, int Y) { [Invariant] static string? {|No|}(int x) => null; }",
        "'No' has to look like 'string? No()'")]
    [InlineData("[Thing] partial record struct A(int X) { [Invariant] string? {|No|}() => null; }",
        "'No' checks the whole object, which has only one value. Use a rule for that value")]
    [InlineData("[Thing] partial record struct A(int X, [Length(3)] int {|Y|});", "[Length] is only for text")]
    [InlineData("[Thing] partial struct A(int value) { public int Value { get; } = value; }",
        "it has to be a record that isn't abstract and has its value in parentheses, like 'record A(int Value)'")]
    [InlineData("[Thing] partial record struct A(int Value) { public int Value { get; } = Value; }",
        "it has to be a record that isn't abstract and has its value in parentheses, like 'record A(int Value)'")]
    [InlineData("[Thing] partial record struct A(string Value) { [Rule] static string? {|No|}(string other) => null; }",
        "the parameter of 'No' names the value, so it has to be 'value', not 'other'")]
    [InlineData("[Thing] partial record struct A(string Value) { [Rule] string? {|No|}(string value) => null; }",
        "'No' has to look like 'static string? No(string value)'")]
    [InlineData("[Thing] partial record struct A(int Value) { [Normalize] static long {|No|}(int value) => value; }",
        "'No' has to look like 'static int No(int value)'")]
    [InlineData("[Thing] partial record struct A(int Value) { public static bool {|CheckValue|}(int input, out int value, out IReadOnlyList<string>? issues) { value = input; issues = null; return true; } }",
        "'CheckValue' is always generated. Use a rule or a normalizing method to change what it does")]
    [InlineData("[Thing, Length(3)] partial record struct A(int Value);", "[Length] is only for text")]
    [InlineData("[Thing, Length] partial record struct A(string Value);", null)]
    [InlineData("[Thing, Range(1, 2)] partial record struct A(string Value);", "[Range] is only for numbers")]
    [InlineData("[Thing, Range(-1, 2)] partial record struct A(ulong Value);", null)]
    [InlineData("[Thing, Range(300, 400)] partial record struct A(byte Value);", "the range allows no number")]
    [InlineData("[Thing, Range(-3, -1)] partial record struct A(ulong Value);", "the range allows no number")]
    [InlineData("[Thing, Order(1)] partial record A(string X, string Y);", "[Order] is for one value, so it has to be on a parameter")]
    [InlineData("[Thing] partial record A(int X, int Y) { [Invariant] protected virtual string? {|No|}() => null; }",
        "'No' can't be virtual, because the version of a derived record would never run")]
    [InlineData("[Thing] sealed partial record A(int X, int Y) : IChecked { [Invariant] public string? No() => null; } interface IChecked { string? No(); }", null)]
    [InlineData("[Thing, Characters] partial record struct A(string Value);", "[Characters] allows no character")]
    [InlineData("[Thing, Range(2, 1)] partial record struct A(int Value);", "the range allows no number")]
    [InlineData("[Thing, Range(\"\", 1, 1)] partial record struct A(int Value);", "the range allows no number")]
    [InlineData("[Thing, Min(1)] partial record struct A(string Value);", "[Min] is only for numbers")]
    [InlineData("[Thing, Min] partial record struct A(int Value);", "[Min] needs a number")]
    [InlineData("[Thing, Min(3), Max(2)] partial record struct A(int Value);", "the range allows no number")]
    [InlineData("[Thing, Max(-1)] partial record struct A(byte Value);", "the range allows no number")]
    [InlineData("[Thing, Range(1, 2), Max(3)] partial record struct A(int Value);", "[Range] and [Max] both give the largest number")]
    [InlineData("[Thing, Range(0.5), Max(3)] partial record struct A(int Value);", null)]
    [InlineData("[Thing, Range(1, 1, MaximumIsExclusive = true)] partial record struct A(int Value);", "the range allows no number")]
    [InlineData("[Thing, Range(1, 2, Exclusive = true)] partial record struct A(int Value);", "'Exclusive' of [Range] needs 'min' or 'max' in its name, to say which number it leaves out")]
    [InlineData("[Thing, Min(1)] partial record struct A(int X, int Y);", "[Min] is for one value, so it has to be on a parameter")]
    [InlineData("[Thing, Length(2, MinLength = 3)] partial record struct A(string Value);", "the length allows no text")]
    [InlineData("[Thing, Length(3)] partial record struct A(string X, string Y);", "[Length] is for one value, so it has to be on a parameter")]
    [InlineData("[Thing] sealed partial record A(int X, int Y) { [Invariant] string? No() => null; private {|A|}(A other) => X = other.X; }",
        "a type with 'No' can't have its own copy constructor")]
    public void What_cannot_be_checked_is_an_error(string source, string? error)
    {
        var name = System.Text.RegularExpressions.Regex.Match(source, @"\{\|(\w+)\|\}").Groups[1].Value;
        var output = new TestProject("#nullable enable\n" + Attributes + source.Replace("{|", "", StringComparison.Ordinal).Replace("|}", "", StringComparison.Ordinal))
            .Generate(new Generator(ValueFeatures.Comparison)).AssertCompiles();

        output.Result.Diagnostics.Select(static found => found.GetMessage(null))
            .ShouldBe(error is null ? [] : [$"'A' can't get checks: {error}"]);
        foreach (var found in output.Result.Diagnostics.Where(_ => name.Length > 0))
        {
            var span = found.Location.GetLineSpan().Span;
            (span.End.Character - span.Start.Character).ShouldBe(name.Length);
        }
    }

    [Theory]
    [InlineData("sbyte", "-129", "128")]
    [InlineData("byte", "-1", "256")]
    [InlineData("short", "-32769", "32768")]
    [InlineData("ushort", "-1", "65536")]
    [InlineData("int", "int.MinValue - 1L", "int.MaxValue + 1L")]
    [InlineData("uint", "-1", "uint.MaxValue + 1L")]
    [InlineData("long", "long.MinValue", "long.MaxValue")]
    [InlineData("ulong", "-1", "long.MaxValue")]
    public void A_limit_that_every_number_passes_is_not_compared_with(string type, string min, string max) =>
        new TestProject($"""
            #nullable enable
            {Attributes}
            [Thing, Range({min}, {max})] partial record struct A({type} Value);
            [Thing, Range({min}, 5)] partial record struct B({type} Value);
            [Thing, Range(5, {max})] partial record struct C({type} Value);
            """)
            .Generate(new Generator()).AssertCompiles().Compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static found => found.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();

    [Theory]
    [InlineData("[Thing] partial record struct A([property: JsonConverter(typeof(JsonStringEnumConverter))] DayOfWeek X, int Y);", "[JsonConverter]", "X")]
    [InlineData("[Thing] partial record struct A(int X, [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] int Y);", "[JsonNumberHandling]", "Y")]
    [InlineData("[Thing] partial record struct A([property: JsonIgnore] int X);", "[JsonIgnore]", "X")]
    [InlineData("[Thing, JsonNumberHandling(JsonNumberHandling.WriteAsString)] partial record struct A(int X);", "[JsonNumberHandling]", "A")]
    [InlineData("[Thing, JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] partial record struct A(int X, int Y);", "[JsonUnmappedMemberHandling]", "A")]
    public void A_json_attribute_is_never_dropped_silently(string source, string attribute, string value) =>
        new TestProject("#nullable enable\nusing System.Text.Json.Serialization;\n" + Attributes + source)
            .Generate(new Generator()).AssertCompiles().Result.Diagnostics.ShouldHaveSingleItem()
            .GetMessage(null).ShouldBe($"'A' can't get a JSON converter: it can't use {attribute} on '{value}'");

    [Theory]
    [InlineData("int TryCreate, int Y", "TryCreate")]
    [InlineData("int X, int CheckX", "CheckX")]
    [InlineData("int Parse", "Parse")]
    public void A_value_cannot_have_the_name_of_a_generated_member(string values, string name) =>
        new TestProject("#nullable enable\n" + Attributes + $"[Thing] partial record struct A({values});")
            .Generate(new Generator()).AssertCompiles().Result.Diagnostics.ShouldHaveSingleItem()
            .GetMessage(null).ShouldBe($"'A' can't get generated code: a value can't be called '{name}', because a generated member has that name");

    [Fact]
    public void An_attribute_that_does_not_exist_is_an_error() =>
        new TestProject("class ThingAttribute : System.Attribute; [Thing] partial record struct A(int Value);")
            .Generate(new Generator()).AssertCompiles().Result.Diagnostics.Select(static found => found.GetMessage(null))
            .ShouldContain("'A' can't get checks: the generator looks for 'RuleAttribute', which doesn't exist");

    [Theory]
    [InlineData("Made", null)]
    [InlineData("Made?", null)]
    [InlineData("Plain", "the type of 'Y' can't be compared")]
    public void An_order_needs_values_that_can_be_compared(string type, string? error) =>
        new TestProject("#nullable enable\n" + Attributes + $$"""
            [Made] readonly partial record struct Made(int Value);
            record struct Plain;
            [Thing] partial record struct A([Order] int X, {{type}} Y);
            """)
            .Generate(new Generator()).AssertCompiles().Result.Diagnostics.Select(static found => found.GetMessage(null))
            .ShouldBe(error is null ? [] : [$"'A' can't get a comparison: {error}"]);

    [Fact]
    public void A_pattern_builds_no_code_at_run_time() =>
        string.Concat(new TestProject("#nullable enable\n" + Attributes + "[Thing, Pattern(\"a\")] partial record struct A(string Value);")
            .Generate(new Generator()).AssertCompiles().Result.GeneratedTrees)
            .ShouldSatisfyAllConditions(
                static code => code.ShouldContain("RegexOptions.CultureInvariant"),
                static code => code.ShouldNotContain("RegexOptions.Compiled"));

    [Fact]
    public void A_wrong_pattern_is_an_error() =>
        new TestProject("#nullable enable\n" + Attributes + "[Thing, Pattern(\"(\")] partial record struct A(string Value);")
            .Generate(new Generator()).AssertCompiles().Result.Diagnostics.ShouldHaveSingleItem()
            .GetMessage(null).ShouldStartWith("'A' can't get checks: the pattern isn't a regular expression: ");

    [Fact]
    public void An_edit_elsewhere_writes_nothing_again()
    {
        Project.AssertCached(new Generator());
        Project.AssertCachedWhenMoved(new Generator());
    }

    [Fact]
    public void Another_file_can_use_what_was_found() =>
        Evaluate("Code.Explain(\"b13\") == \":There is no room 13.\" && Code.Explain(\"a1\") == \"\"").ShouldBeTrue();

    [Fact]
    public void Names_of_the_project_do_not_get_in_the_way() =>
        new TestProject("#nullable enable\n" + Attributes + """
            namespace Shop
            {
                class List; class IReadOnlyList; class Regex; class RegexOptions; class ArgumentException;
                [Thing, Pattern("a")] public readonly partial record struct Id(string Value)
                {
                    private static readonly int _value = 1, Checked = _value, CheckOrThrow = Checked, ValuePattern = CheckOrThrow;
                    public static int Sum => ValuePattern;
                }
            }
            """).Generate(new Generator()).AssertCompiles().Result.Diagnostics.ShouldBeEmpty();

    private static TestProject Project { get; } = new TestProject("#nullable enable\n" + Attributes + """
        #pragma warning disable CS0657 // the generated property takes the attribute over
        [Thing, Length(8), Pattern("[A-Z][0-9]+")] public readonly partial record struct Code([property: Obsolete("x", DiagnosticId = "X1")] string Value)
        {
            public const int Floors = 8;
            public static implicit operator int(Code code) => code.Value[1] - '0';
            [Normalize] static string Upper(string value) => value.ToUpperInvariant();
            [Rule] static string? NoFloor9(string value) => value[1] == '9' ? "There is no floor 9." : null;
            [Rule] static string? NoRoom13(string value) => value.EndsWith("13") ? "There is no room 13." : null;
        }
        [Thing] readonly partial record struct OrderId(int Value);
        [Thing] readonly partial record struct Percent([Range(0, 100)] int Value);
        [Thing, Range(0.5)] readonly partial record struct Rate(decimal Value);
        [Thing, Range(0.5)] readonly partial record struct Ratio(double Value);
        [Thing] readonly partial record struct Flag(bool Value);
        [Thing, AllowDefault] readonly partial record struct Zero(int Value);
        [Thing] readonly partial record struct Token(Guid Value);
        [Thing] readonly partial record struct Maybe(int? Value) { [Rule] static string? Small(int value) => value > 5 ? "Too big." : null; }
        [Thing, Format("yyyy-MM")] readonly partial record struct Month(DateOnly Value);
        [Thing, Format("dd.MM.yyyy")] readonly partial record struct GermanDay(DateOnly Value);
        [Thing, Format("yyyy-dd-MM")] readonly partial record struct Swapped(DateOnly Value);
        [Thing, Format("HH.mm")] readonly partial record struct Clock(TimeOnly Value);
        [Thing, Format("dd.MM.yyyy HH:mm")] readonly partial record struct Stamp(DateTime Value);
        [Thing, Format("dd.MM.yyyy HH:mm zzz")] readonly partial record struct Moment(DateTimeOffset Value);
        [Thing, Format("u")] readonly partial record struct Sortable(DateTime Value);
        [Thing, Format("R")] readonly partial record struct Rfc(DateTime Value);
        [Thing, Format("dd.MM.yyyy HH:mm:ss'Z'")] readonly partial record struct Quoted(DateTime Value);
        [Thing, Format("dd.MM.yyyy HH:mm:ssZ")] readonly partial record struct Plain(DateTime Value);
        [Thing, Format("U")] readonly partial record struct Full(DateTime Value);
        [Thing, Format("u")] readonly partial record struct SortableOffset(DateTimeOffset Value);
        [Thing, Format("X")] readonly partial record struct Hex(int Value);
        [Thing, Format("B8")] readonly partial record struct Bits(byte Value);
        [Thing, Format("P0")] readonly partial record struct Portion(double Value);
        [Thing, Format("P2")] readonly partial record struct Exact(double Value);
        [Thing, Format("P0")] readonly partial record struct Tiny(Half Value);
        [Thing, Format("#,##0;(#,##0)")] readonly partial record struct Booked(int Value);
        [Thing, Format("0.0%")] readonly partial record struct Discount(decimal Value);
        [Thing, Format("0'%'")] readonly partial record struct Quoted100(decimal Value);
        [Thing, Format("N2")] readonly partial record struct Cost(decimal Value);
        [Thing, Format("N0")] readonly partial record struct Grouped(long Value);
        [Thing, Format("#,##0")] readonly partial record struct Custom(int Value);
        [Thing, Format("E2")] readonly partial record struct Science(decimal Value);
        [Thing, Format("E2")] readonly partial record struct ScienceInt(int Value);
        [Thing, Format("F2")] readonly partial record struct Fixed(System.Int128 Value);
        [Thing, Format("C")] readonly partial record struct Money2(decimal Value);
        [Thing, Format("D5")] readonly partial record struct Padded(ushort Value);
        [Thing, Format("dd/MM/yyyy")] readonly partial record struct Slashed(DateOnly Value);
        [Thing] readonly partial record struct Due(DateOnly Value);
        [Thing] readonly partial record struct Sent(DateTime Value);
        [Thing] readonly partial record struct Opens(TimeOnly Value);
        [Thing] readonly partial record struct Took(TimeSpan Value);
        [Thing, Format("mm\\:ss")] readonly partial record struct Lap(TimeSpan Value);
        [Thing, Range("points", 0, 6)] readonly partial record struct Grade(int Value);
        [Thing, Range(0.0, 1.0, MaximumIsExclusive = true)] readonly partial record struct Below(double Value);
        [Thing, Range(1, 3, MinimumIsExclusive = true, MaximumIsExclusive = false)] readonly partial record struct Between(int Value);
        [Thing, Range(1, 3, IsMinExclusive = true, ExclusiveMaximum = true)] readonly partial record struct Inside(int Value);
        [Thing, Min(1)] readonly partial record struct Page(int Value);
        [Thing, Max(1.5)] readonly partial record struct AtMost(decimal Value);
        [Thing] readonly partial record struct Both([Min(1), Max(9)] int X, [Max(0)] int Y);
        [Thing, Min(0, Exclusive = true)] readonly partial record struct Positive(double Value);
        enum Day { Never, Today } enum Hour { One = 1 }
        [Thing] readonly partial record struct Later(Day Value);
        [Thing] readonly partial record struct Soon(Hour Value);
        [Thing, DisableTrim] readonly partial record struct Spaced(string Value);
        [Thing, DisableTrim, AllowWhiteSpace] readonly partial record struct Blank(string Value);
        [Thing, AllowEmpty] readonly partial record struct Empty(string Value);
        [Thing, AllowDefault] readonly partial record struct Unset(string Value);
        [Thing, Characters(Lower = true, Digits = true, Extra = "-")] readonly partial record struct Slug(string Value);
        [Thing, Length(4, MinLength = 4)] readonly partial record struct Pin(string Value);
        [Thing, Length(45), Pattern("(a+)+")] readonly partial record struct Slow(string Value);
        [Thing, Characters(Extra = "\U0001F600a\U0001F680")] readonly partial record struct Faces(string Value);
        [Thing, Characters(Extra = "\U0001F600")] readonly partial record struct Face(string Value);
        [Thing] readonly partial record struct Cleared(string Value) { [Normalize] static string? Clear(string value) => value == "x" ? null : value; [Normalize] static string Double(string value) => value + value; }
        [Thing] sealed partial record Optional(string? Value) { [Normalize] static string? Clear(string value) => value == "x" ? null : value; }
        [Thing] sealed partial record Moved(Uri Value) { [Normalize] static Uri Clear(Uri value) => null!; }
        [Thing, AllowDefault] readonly partial record struct Double(double Value);
        [Thing, AllowDefault] readonly partial record struct Small(byte Value);
        [Thing] sealed partial record Player(string Name, [AllowDefault] int Level, int? Best, [AllowDefault] decimal Rank,
            [property: System.Text.Json.Serialization.JsonIgnore] string? Secret,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWriting)] string? Written);
        sealed record PlainPlayer(string Name, int Level, int? Best, decimal Rank,
            [property: System.Text.Json.Serialization.JsonIgnore] string? Secret,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWriting)] string? Written);
        [Thing] partial record Name(string Value);
        [Thing] sealed partial record Copied(string Value) { private Copied(Copied other) => Value = other.Value; }
        [Thing] sealed partial record Link(Uri Value);
        [Thing] readonly partial record struct Letter(char Value);
        [Thing] sealed partial record Release(Version Value);
        [Thing] sealed partial record Trip(DateTime Start, decimal Price, int Seats, double Weight, Version? App, char Row);
        sealed record PlainTrip(DateTime Start, decimal Price, int Seats, double Weight, Version? App, char Row);
        [Thing] readonly partial record struct Own(string Value) { public static Own Create(string value) => new("own"); }
        [Thing] readonly partial record struct Valid(int Value) { static bool IsValid(int value) => value % 2 == 0; }
        [Thing] readonly partial record struct Broken(string Value) { [Rule] static string? Fail(string value) => (1 / (value.Length - 1)).ToString(); }
        [Thing, Pattern("^[a-z]1$")] readonly partial record struct Constant(string Value) { public static readonly Constant First = new("a1"); }
        [Thing] partial record struct Mutable(int Value);
        #pragma warning disable CS0657
        [Thing] public readonly partial record struct Booking(Code Room, [property: System.Text.Json.Serialization.JsonPropertyName("guest")] [Length(20)] string Guest, int From, int To)
        {
            [Rule] static string? FullName(string guest) => guest.Contains(' ') ? null : "Please enter first and last name.";
            [Invariant] string? ToAfterFrom() => To <= From ? "To must be after From." : null;
            [Invariant] string? NotTooEarly() => From > 30 ? "Too early." : null;
            public Booking Extend(int to) => new(Room, Guest, From, to);
        }
        [Thing] public sealed partial record Address(string Street, string? Line2, [Order] Zip Zip);
        [Thing] public readonly partial record struct Zip([Order(1, Descending = true)] int Number, [Order(2)] string Area) { [Rule(nameof(Area))] static string? Short(string text) => text.Length > 1 ? "Too long." : null; }
        [Thing] public sealed partial record Reserved(string Result, int Issues, string? @class) { private Reserved(Reserved other) { Result = other.Result; } }
        class TagAttribute(string[] names, float share, object limit, object big, Type type, object day, string? none) : Attribute
        {
            public TagAttribute(string[] names, float share, object limit, object big, Type type, object day, Type? none) : this(names, share, limit, big, type, day, "type") { }
            public string All => $"{string.Join(",", names)}|{share.ToString(System.Globalization.CultureInfo.InvariantCulture)}|{((double)limit).ToString(System.Globalization.CultureInfo.InvariantCulture)}|{big.GetType()}|{type}|{day}|{none}";
        }
        class ManyAttribute(params object?[] values) : Attribute { public object?[] Values => values; public int[]? Numbers { get; set; } }
        [Thing] public readonly partial record struct Tagged([property: Tag(new[] { "a", "b" }, 0.5f, double.PositiveInfinity, long.MinValue, typeof(string), Day.Today, (string?)null), Many(1, "x", null, 'c', Numbers = new[] { 1, -2 }), Many2] string Value);
        class Many2Attribute(params string[] values) : Attribute { public string[] Values => values; }
        [Thing] public sealed partial record User(
            string Name,
            [property: System.Text.Json.Serialization.JsonIgnore] string? Password,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Age,
            [AllowDefault] [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int Score,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] string? Note);
        [Thing] public sealed partial record Login(
            string Name,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWriting)] string? In,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenReading)] string? Out);
        [Thing] public readonly partial record struct Points([AllowDefault] int Count, string? Note);
        [Thing] public sealed partial record Clash(string Values, int Candidate, bool IsValid, int Valid0, string Found1, int Issue0, int Issues, int Result)
        {
            [Invariant] string? Few() => Result > 8 ? "Too many." : null;
        }
        [Thing] public readonly partial record struct Found(int Valid);
        [Thing] public sealed partial record Permissions(bool Create, bool Parse);
        [Thing] public readonly partial record struct Made2(int Create);
        [Thing] public readonly partial record struct Twice(int name, int Name, int Result);
        [Thing, Range(0, 0.1)] readonly partial record struct Share(float Value);
        [Thing, Pattern("(?x) [0-9]{2} # two digits")] readonly partial record struct Commented(string Value);
        enum Role { Admin, Member, Owner = Admin, [Obsolete("Use Member")] Guest = 5, @class = 6 }
        [Flags] enum Rights { Read = 1, Write = 2, Delete = 8 }
        enum Token2;
        [Thing] sealed partial record Invitation(string Email, Role Role, bool IsPaid, Role? Backup, [Range(0, 9)] int Seats, [AllowDefault] bool IsOld)
        {
            [Invariant] string? AdminPays() => Role == Role.Admin && !IsPaid ? "An admin has to pay." : null;
        }
        [Thing] sealed partial record Input([property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWriting)] bool Accepted, bool IsNew);
        [Thing] sealed partial record Kept(string Name, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool News = true, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Most = 0, Role Role = Role.Member, bool Off = false, string? Note = null);
        [Thing] sealed partial record Preset(string Name, bool News = true, Role Role = Role.Member, Role? Next = Role.@class, int Count = 5, int? Most = int.MinValue, decimal Price = 1.10m, float Share = 0.1f, long Big = long.MinValue, char Sign = '\'', string? Note = "a\"b", bool Off = default, [property: System.Text.Json.Serialization.JsonIgnore] bool Hidden = true, int Unset = 0);
        sealed record PlainPreset(string Name, bool News = true, Role Role = Role.Member, Role? Next = Role.@class, int Count = 5, int? Most = int.MinValue, decimal Price = 1.10m, float Share = 0.1f, long Big = long.MinValue, char Sign = '\'', string? Note = "a\"b", bool Off = default, [property: System.Text.Json.Serialization.JsonIgnore] bool Hidden = true, int Unset = 0);
        [Thing] readonly partial record struct Access(Role Value);
        [Thing] readonly partial record struct Granted(Rights Value);
        [Thing, AllowDefault] readonly partial record struct NoRights(Rights Value);
        [Thing, AllowDefault] readonly partial record struct AnyHour(Hour Value);
        [Thing, AllowDefault] readonly partial record struct Counted(Token2 Value);
        [Thing] sealed partial record Conditions(
            [property: System.Text.Json.Serialization.JsonIgnore] bool Always,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenReading)] bool Out,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Default,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] bool Never,
            bool Plain);
        partial class Outer<T> { [Thing] internal partial record struct Inner(int Number); }
        namespace Shop { class Type; class List; class Regex; [Thing] partial record struct Json(int @int); }
        """);

    private static bool Evaluate(string check, bool isStrict = false)
    {
        var output = Project.WithFile("Check.cs", $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Text.Json;
            public static class Check
            {
                public static bool Run() => {{check}};
                static string Json<T>(T value) => JsonSerializer.Serialize(value);
                static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json)!;
                static Booking Book() => new(new(" b204"), " Ada L", 1, 2);
                static Address Home() => new("S 1", null, new(5, "a"));
                static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);
                static readonly JsonSerializerOptions NoDefaults = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault };
                static string Web<T>(T value) => JsonSerializer.Serialize(value, WebOptions);
                static T ReadWeb<T>(string json) => JsonSerializer.Deserialize<T>(json, WebOptions)!;
                static int Changed() { var changed = new Mutable(1); changed.Value = 7; return changed.Value; }
                // Only in keys, System.Text.Json escapes the plus sign.
                static bool KeyIsValue<T>(T value) where T : notnull
                {
                    var json = JsonSerializer.Serialize(new Dictionary<T, int> { [value] = 1 });
                    return json.Replace("\\u002B", "+") == "{" + JsonSerializer.Serialize(value) + ":1}" && Read<Dictionary<T, int>>(json).ContainsKey(value);
                }

                static DateTimeOffset Noon => new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);
                // However it is turned into text without a provider.
                static bool ReadsBack<T>(T value) where T : ISpanFormattable, IUtf8SpanFormattable, IParsable<T>, IUtf8SpanParsable<T>
                {
                    var text = value.ToString()!;
                    Span<byte> bytes = new byte[400];
                    return $"{value}" == text && string.Format("{0}", value) == text && value.ToString(null, null) == text && T.Parse(text, null).Equals(value)
                        && value.TryFormat(bytes, out var length, default, null) && T.Parse(bytes[..length], null).Equals(value);
                }

                static readonly System.Globalization.CultureInfo German = new("de-DE");
                static bool Everywhere(Func<bool> isTrue) => InCulture("", isTrue) && InCulture("de-DE", isTrue) && InCulture("th-TH", isTrue) && InCulture("sv-SE", isTrue);
                static bool InCulture(string name, Func<bool> isTrue)
                {
                    var before = System.Globalization.CultureInfo.CurrentCulture;
                    System.Globalization.CultureInfo.CurrentCulture = new(name);
                    try
                    {
                        return isTrue();
                    }
                    finally
                    {
                        System.Globalization.CultureInfo.CurrentCulture = before;
                    }
                }

                static string Issues(string text) => Code.CheckValue(text, out _, out var issues) ? "" : string.Join("|", issues);
                static bool Within(int seconds, Func<bool> check)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    return check() && clock.Elapsed.TotalSeconds < seconds;
                }
                static bool SameJson<TPlain, TValue>(params string[] texts)
                {
                    foreach (var text in texts)
                    foreach (var number in new[] { System.Text.Json.Serialization.JsonNumberHandling.Strict, System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
                        System.Text.Json.Serialization.JsonNumberHandling.WriteAsString, System.Text.Json.Serialization.JsonNumberHandling.WriteAsString | System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString })
                    foreach (var unknown in new[] { System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip, System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow })
                    {
                        var options = new JsonSerializerOptions { NumberHandling = number, UnmappedMemberHandling = unknown };
                        var (plain, value) = (Try<TPlain>(text, options), Try<TValue>(text, options));
                        if (plain != value)
                        {
                            throw new InvalidOperationException($"{text} with {number} and {unknown}: {plain}, but {value}");
                        }
                    }

                    return true;
                }
                static string Try<T>(string text, JsonSerializerOptions options)
                {
                    try { return JsonSerializer.Serialize(JsonSerializer.Deserialize<T>(text, options), options); }
                    catch (JsonException) { return "refused"; }
                }
                static bool Converted<T>(T value, string json, System.Text.Json.Serialization.JsonConverter converter) where T : notnull
                {
                    var options = new JsonSerializerOptions { Converters = { converter } };
                    var written = JsonSerializer.Serialize(value, options);
                    return written == json ? JsonSerializer.Deserialize<T>(json, options)!.Equals(value) : throw new InvalidOperationException(written);
                }
                sealed class Odd<T>(Func<T, long> write, Func<long, T> read) : System.Text.Json.Serialization.JsonConverter<T>
                {
                    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => read(reader.GetInt64());
                    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteNumberValue(write(value));
                }
                static string Message<TException>(Func<object?> action) where TException : Exception
                {
                    try { action(); return ""; }
                    catch (TException error) { return error.Message; }
                }
            }
            """).Generate(new Generator(isStrict: isStrict)).AssertCompiles();
        output.Result.Diagnostics.ShouldBeEmpty();
        output.Compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static found => found.Severity >= DiagnosticSeverity.Warning && found.Id != "X1" && found.Location.SourceTree?.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) == true)
            .ShouldBeEmpty();

        using var image = new MemoryStream();
        output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        image.Position = 0;
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            return (bool)context.LoadFromStream(image).GetType("Check")!
                .GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private sealed class Generator(ValueFeatures features = ValueFeatures.All | ValueFeatures.WherePossible, bool isStrict = false) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var made = Stencil.Types().WithAttribute("MadeAttribute");
            context.Implement(made, ValueFeatures.Comparison);
            var found = context.Implement(Stencil.Types().WithAttribute("ThingAttribute"), features, new ValueChecks
            {
                Comparable = made,
                Rule = "RuleAttribute",
                Invariant = "InvariantAttribute",
                Order = "OrderAttribute",
                Normalize = "NormalizeAttribute",
                Length = "LengthAttribute",
                Range = "RangeAttribute",
                Min = "MinAttribute",
                Max = "MaxAttribute",
                RefuseMissingJson = isStrict,
                RefuseUnknownEnums = isStrict,
                Pattern = "PatternAttribute",
                Characters = "CharactersAttribute",
                DisableTrim = "DisableTrimAttribute",
                AllowEmpty = "AllowEmptyAttribute",
                AllowWhiteSpace = "AllowWhiteSpaceAttribute",
                AllowDefault = "AllowDefaultAttribute",
                Format = "FormatAttribute",
            });

            // What a library adds for its own types.
            context.RegisterSourceOutput(found.Where(static type =>
                type.IsChecked && type.Name == "Code" && (type.Features & ValueFeatures.Parsing) != 0 && !type.Values[0].AllowsEmpty
                && type.Members.Contains("Upper(string)") && type.Members.Contains("Floors") && type.Members.Contains("op_Implicit(Code)~int")), static (output, type) =>
                output.AddSource(type.FileName + ".Explain.g.cs", $$"""
                    #nullable enable
                    {{type.Types[0]}}
                    {
                        public static string Explain({{type.Values[0].Type}}? value)
                        {
                            System.Collections.Generic.List<(string Member, string Message)>? issues = null;
                            return TryCreate(value, out _, ref issues) ? "" : issues![0].Member + ":" + issues[0].Message;
                        }
                    }
                    """));
        }
    }
}
