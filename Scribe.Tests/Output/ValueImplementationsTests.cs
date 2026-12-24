using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Output;

public class ValueImplementationsTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Globalization;
        using System.Text;
        using System.Text.Json;
        class KeyAttribute : Attribute { }

        """;

    // Every line is C# that has to be true in a project with the generated code.
    [Theory]
    [InlineData("OrderId.Parse(\"42\", null) == new OrderId(42)")]
    [InlineData("OrderId.Parse(\"42\".AsSpan(), null).Value == 42")]
    [InlineData("OrderId.Parse(\"42\"u8, null).Value == 42")]
    [InlineData("!OrderId.TryParse(\"x\", null, out _) && !OrderId.TryParse((string?)null, null, out _) && !OrderId.TryParse(\"x\"u8, null, out _)")]
    [InlineData("Throws<FormatException>(() => OrderId.Parse(\"x\", null)) && Throws<ArgumentNullException>(() => OrderId.Parse((string)null!, null))")]
    [InlineData("new OrderId(42).ToString() == \"42\" && new OrderId(42).ToString(\"D4\", null) == \"0042\" && $\"{new OrderId(42):D4}\" == \"0042\"")]
    [InlineData("Utf8(new OrderId(42)) == \"42\" && Utf8(new Name(\"é\")) == \"é\" && Utf8(new Day(new(2026, 1, 2))) == \"2026-01-02\"")]
    [InlineData("new OrderId(1) < new OrderId(2) && new OrderId(2) >= new OrderId(2) && !(new OrderId(1) > new OrderId(2))")]
    [InlineData("((IComparable)new OrderId(1)).CompareTo(null) > 0 && Throws<ArgumentException>(() => ((IComparable)new OrderId(1)).CompareTo(1))")]
    [InlineData("Json(new OrderId(42)) == \"42\" && Read<OrderId>(\"42\").Value == 42 && Throws<JsonException>(() => Read<OrderId>(\"\\\"x\\\"\"))")]
    [InlineData("Json(new Dictionary<OrderId, int> { [new(4)] = 1 }) == \"{\\\"4\\\":1}\" && Read<Dictionary<OrderId, int>>(\"{\\\"4\\\":1}\")[new(4)] == 1")]
    [InlineData("Throws<JsonException>(() => Read<Dictionary<OrderId, int>>(\"{\\\"x\\\":1}\"))")]
    [InlineData("Json(default(Name)) == \"null\" && Read<Name>(\"null\") == default && default(Name).ToString() == \"\"")]
    [InlineData("Read<Name>(\"\\\"a\\\"\") == new Name(\"a\") && Name.Parse(\"a\"u8, null).Value == \"a\"")]
    [InlineData("!Name.TryParse(new byte[] { 0xFF }, null, out _)")]
    [InlineData("new Name(\"B\") < new Name(\"a\") && default(Name) < new Name(\"\")")]
    [InlineData("!Percent.TryParse(\"101\", null, out _) && !Percent.TryParse(\"101\".AsSpan(), null, out _) && !Percent.TryParse(\"101\"u8, null, out _) && Percent.TryParse(\"100\", null, out _)")]
    [InlineData("Throws<JsonException>(() => Read<Percent>(\"101\")) && Throws<JsonException>(() => Read<Dictionary<Percent, int>>(\"{\\\"101\\\":1}\"))")]
    [InlineData("!Code.TryParse(\"\", null, out _) && !Code.TryParse(\"\"u8, null, out _) && Code.Parse(\"a\", null).Text == \"a\"")]
    [InlineData("Read<Code?>(\"null\") is null && Read<Code>(\"\\\"a\\\"\")!.Equals(Code.Parse(\"a\", null)) && Throws<JsonException>(() => Read<Code>(\"\\\"\\\"\"))")]
    [InlineData("(Code?)null < Code.Parse(\"a\", null) && !(Code.Parse(\"a\", null) < null) && (Code?)null <= null && (Code?)null == null")]
    [InlineData("Money.Parse(\"1.5\", CultureInfo.InvariantCulture).ToString() == \"1.5\" && new Money(1.5m).ToString(null, new CultureInfo(\"de-DE\")) == \"1,5\"")]
    [InlineData("At.Parse(new At(Moment).ToString(), null).Value.Equals(Moment) && At.Parse(new At(Moment).ToString(), null).Value.Kind == DateTimeKind.Utc")]
    [InlineData("Read<Dictionary<At, int>>(Json(new Dictionary<At, int> { [new(Moment)] = 1 })).ContainsKey(new(Moment))")]
    [InlineData("Json(new Day(new(2026, 1, 2))) == \"\\\"2026-01-02\\\"\" && Read<Day>(\"\\\"2026-01-02\\\"\") == new Day(new(2026, 1, 2))")]
    [InlineData("Utf8(new Token(Guid.Empty)) == Guid.Empty.ToString() && Token.Parse(Guid.Empty.ToString(), null) == new Token(Guid.Empty)")]
    [InlineData("new Release(1, 10) > new Release(1, 9) && new Release(2, 0) > new Release(1, 9) && new Release(1, 2) == new Release(1, 2) && new Release(1, 2) != new Release(2, 1)")]
    [InlineData("new Release(1, 2).GetHashCode() == new Release(1, 2).GetHashCode() && new Release(1, 2).Equals((object)new Release(1, 2)) && !new Release(1, 2).Equals(null)")]
    [InlineData("new Shouted(\"a\").ToString() == \"A!\" && new Shouted(\"a\").CompareTo(new Shouted(\"b\")) == 7")]
    [InlineData("Outer<string>.Inner.Parse(\"3\", null).Number == 3 && Outer<string>.Inner.Parse(\"3\", null) < Outer<string>.Inner.Parse(\"4\", null)")]
    [InlineData("Shop.Json.Parse(\"3\", null).@int == 3 && Json(new Shop.Json(3)) == \"3\"")]
    public void The_generated_code_works(string check) => Evaluate(check).ShouldBeTrue(check);

    [Theory]
    [InlineData("bool", "new Id(false) < new Id(true) && Id.Parse(\"true\", null).Value && Json(new Id(true)) == \"true\"")]
    [InlineData("char", "new Id('a') < new Id('b') && Id.Parse(\"a\", null).Value == 'a' && Json(new Id('a')) == \"\\\"a\\\"\"")]
    [InlineData("DayOfWeek", "new Id(DayOfWeek.Monday) < new Id(DayOfWeek.Friday) && Read<Id>(Json(new Id(DayOfWeek.Friday))).Value == DayOfWeek.Friday")]
    [InlineData("int?", "new Id(null) < new Id(1) && Read<Id>(\"1\").Value == 1 && Read<Id>(\"null\").Value is null && Json(new Id(null)) == \"null\"")]
    [InlineData("Uri", "Read<Id>(Json(new Id(new Uri(\"http://a.b\")))).Value.Host == \"a.b\"")]
    public void What_a_value_cannot_do_is_left_out_on_request(string value, string check)
    {
        var source = Usings + $$"""
            [Key] public readonly partial record struct Id({{value}} Value);
            public static class Check
            {
                public static bool Run() => {{check}};
                static string Json<T>(T value) => JsonSerializer.Serialize(value);
                static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json)!;
            }
            """;

        var run = new TestProject(source).Generate(new LenientGenerator());

        run.AssertCompiles();
        RunCheck(run.Compilation).ShouldBeTrue();
    }

    private sealed class LenientGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.Implement(Stencil.Types().WithAttribute("KeyAttribute"), ValueFeatures.All | ValueFeatures.WherePossible);
    }

    [Fact]
    public void An_edit_elsewhere_writes_nothing_again()
    {
        Project.AssertCached(new Generator());
        Project.AssertCachedWhenMoved(new Generator());
    }

    [Theory]
    [InlineData("[Key] record struct A(int Value);", "generated code: 'A' has to be partial")]
    [InlineData("class Outer { [Key] partial record struct A(int Value); }", "generated code: 'Outer' has to be partial")]
    [InlineData("[Key] partial interface A;", "generated code: only classes, structs and records can have it")]
    [InlineData("class B; [Key] partial class A : B { int Value; }", "generated code: it has a base class")]
    [InlineData("[Key] partial struct A;", "generated code: it has no field or automatic property")]
    [InlineData("[Key] partial record struct A(object Value);",
        "a comparison: the type of 'Value' can't be compared", "parsing: the type of 'Value' can't be parsed", "formatting: the type of 'Value' can't be formatted")]
    [InlineData("[Key] partial record struct A(int X, int Y);",
        "parsing: it needs exactly one value, but has 2", "formatting: it needs exactly one value, but has 2", "a JSON converter: it needs exactly one value, but has 2")]
    [InlineData("[Key] readonly partial struct A { public readonly int Value; }",
        "parsing: it needs a constructor that takes 'int'", "a JSON converter: it needs a constructor that takes 'int'")]
    [InlineData("[Key] partial record struct A<T>(int Value);", "a JSON converter: generic types aren't supported")]
    public void What_cannot_be_written_is_an_error(string source, params string[] errors)
    {
        var output = new TestProject(Usings + source).Generate(new Generator()).AssertCompiles();

        output.Result.Diagnostics.Select(static found => found.GetMessage(null)).ShouldBe(errors.Select(static error => $"'{(error.Contains("Outer", StringComparison.Ordinal) ? "A" : error.EndsWith("supported", StringComparison.Ordinal) ? "A<T>" : "A")}' can't get {error}"));
        output.Result.Diagnostics.ShouldAllBe(static found => found.Id == "SCRIBE494" && found.Severity == DiagnosticSeverity.Error && found.Location.GetLineSpan().Path != "");
    }

    [Fact]
    public void Only_the_chosen_features_are_written()
    {
        var code = new TestProject(Usings + "namespace Shop { [Key] partial record struct A(int Value); }")
            .Generate(new Generator(ValueFeatures.Comparison)).AssertCompiles().SingleFile();

        code.ShouldContain("partial record struct A : IComparable<A>, IComparable\n");
        code.ShouldNotContain("Parse");
        code.ShouldNotContain("Json");
    }

    [Fact]
    public void Names_of_the_project_do_not_get_in_the_way() =>
        new TestProject("""
            global using Mine;
            class KeyAttribute : System.Attribute;
            [Key] partial record struct Global(int Value);
            namespace Mine { public class CultureInfo; public class FormatException; public class IFormatProvider; public class HashCode; }
            namespace Shop
            {
                class ValueText;
                [Key] public readonly partial record struct Id(int Value);
                [Key] public readonly partial record struct Name(string Value);
            }
            """).Generate(new Generator()).AssertCompiles().Files.Count.ShouldBe(3);

    private static TestProject Project { get; } = new TestProject(Usings + """
        #nullable enable
        [Key] readonly partial record struct OrderId(int Value);
        [Key] public readonly partial record struct Name(string Value);
        [Key] readonly partial record struct Percent(int Value) { static bool IsValid(int value) => value is >= 0 and <= 100; }
        [Key] sealed partial class Code
        {
            Code(string text) => Text = text;
            public string Text { get; }
            static bool IsValid(string text) => text.Length > 0;
        }
        [Key] partial record struct Money(decimal Amount);
        [Key] partial record struct At(DateTime Value);
        [Key] partial record struct Day(DateOnly Value);
        [Key] partial struct Token { public Token(Guid value) => _value = value; private readonly Guid _value; }
        [Compared] readonly partial struct Release(int major, int minor) { public int Major { get; } = major; public int Minor { get; } = minor; }
        [Key] partial record struct Shouted(string Value)
        {
            public override string ToString() => Value.ToUpperInvariant() + "!";
            public int CompareTo(Shouted other) => 7;
        }
        partial class Outer<T> { [Parsed] internal partial record struct Inner { public int Number { get; init; } } }
        class ParsedAttribute : Attribute { }
        class ComparedAttribute : Attribute { }
        namespace Shop
        {
            class Type; class Span; class Encoding;
            [Key] partial record struct Json(int @int);
        }
        """);

    private static bool Evaluate(string check)
    {
        var output = Project.WithFile("Check.cs", Usings.Replace("class KeyAttribute : Attribute { }", "", StringComparison.Ordinal) + $$"""
            #nullable enable
            public static class Check
            {
                static readonly DateTime Moment = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
                public static bool Run() => {{check}};
                static string Json<T>(T value) => JsonSerializer.Serialize(value);
                static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json)!;
                static string Utf8<T>(T value) where T : IUtf8SpanFormattable
                {
                    Span<byte> bytes = stackalloc byte[64];
                    return value.TryFormat(bytes, out var written, default, null) && !value.TryFormat(bytes[..1], out _, default, null)
                        ? Encoding.UTF8.GetString(bytes[..written]) : "failed";
                }
                static bool Throws<TException>(Func<object?> action) where TException : Exception
                {
                    try { action(); return false; }
                    catch (TException) { return true; }
                }
            }
            """).Generate(new Generator()).AssertCompiles();
        output.Result.Diagnostics.ShouldBeEmpty();
        return RunCheck(output.Compilation);
    }

    private static bool RunCheck(Compilation compilation)
    {
        using var image = new MemoryStream();
        compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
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

    private sealed class Generator(ValueFeatures features = ValueFeatures.All) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.Implement(Stencil.Types().WithAttribute("KeyAttribute"), features);
            context.Implement(Stencil.Types().WithAttribute("ComparedAttribute"), ValueFeatures.Equality | ValueFeatures.Comparison);
            context.Implement(Stencil.Types().WithAttribute("ParsedAttribute"), ValueFeatures.Comparison | ValueFeatures.Parsing);
        }
    }
}
