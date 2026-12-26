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
        class RangeAttribute : Attribute { public RangeAttribute(long min, long max) { } public RangeAttribute(double minimum) { } public RangeAttribute(string unit, int min, int maxExclusive) { } }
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
    [InlineData("Issues(\"b913\") == \"There is no floor 9.|There is no room 13.\" && Issues(\"913131313\") == \"Must have at most 8 characters.|Has the wrong format.\"")]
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
    [InlineData("!Grade.TryCreate(6, out _) && Grade.TryCreate(5, out _) && Grade.TryCreate(0, out _) && Message<ArgumentException>(() => new Grade(6)).StartsWith(\"Must be at least 0 and less than 6.\")")]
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
    public void The_generated_checks_work(string check) => Evaluate(check).ShouldBeTrue(check);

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
    [InlineData("[Thing, Range(-1, 2)] partial record struct A(ulong Value);", "the range doesn't fit 'ulong'")]
    [InlineData("[Thing, Characters] partial record struct A(string Value);", "[Characters] allows no character")]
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
        [Thing, Range("points", 0, 6)] readonly partial record struct Grade(int Value);
        enum Day { Never, Today } enum Hour { One = 1 }
        [Thing] readonly partial record struct Later(Day Value);
        [Thing] readonly partial record struct Soon(Hour Value);
        [Thing, DisableTrim] readonly partial record struct Spaced(string Value);
        [Thing, DisableTrim, AllowWhiteSpace] readonly partial record struct Blank(string Value);
        [Thing, AllowEmpty] readonly partial record struct Empty(string Value);
        [Thing, AllowDefault] readonly partial record struct Unset(string Value);
        [Thing, Characters(Lower = true, Digits = true, Extra = "-")] readonly partial record struct Slug(string Value);
        [Thing, Length(4, MinLength = 4)] readonly partial record struct Pin(string Value);
        [Thing] partial record Name(string Value);
        [Thing] sealed partial record Copied(string Value) { private Copied(Copied other) => Value = other.Value; }
        [Thing] sealed partial record Link(Uri Value);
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
        partial class Outer<T> { [Thing] internal partial record struct Inner(int Number); }
        namespace Shop { class Type; class List; class Regex; [Thing] partial record struct Json(int @int); }
        """);

    private static bool Evaluate(string check)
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
                static string Web<T>(T value) => JsonSerializer.Serialize(value, WebOptions);
                static T ReadWeb<T>(string json) => JsonSerializer.Deserialize<T>(json, WebOptions)!;
                static int Changed() { var changed = new Mutable(1); changed.Value = 7; return changed.Value; }
                static string Issues(string text) => Code.CheckValue(text, out _, out var issues) ? "" : string.Join("|", issues);
                static string Message<TException>(Func<object?> action) where TException : Exception
                {
                    try { action(); return ""; }
                    catch (TException error) { return error.Message; }
                }
            }
            """).Generate(new Generator()).AssertCompiles();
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

    private sealed class Generator(ValueFeatures features = ValueFeatures.All | ValueFeatures.WherePossible) : IIncrementalGenerator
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
