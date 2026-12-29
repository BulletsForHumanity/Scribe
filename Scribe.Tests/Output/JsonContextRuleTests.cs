using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Output;

/// <summary>SCRIBE410, which needs the generated code and not only the rules.</summary>
public class JsonContextRuleTests
{
    private const string Declarations = """
        using System;
        using System.Collections.Generic;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        class ThingAttribute : Attribute;
        class PairAttribute : Attribute;
        class InvariantAttribute : Attribute;
        [Thing] public readonly partial record struct ThingId(int Value);
        [Thing] public sealed partial record Code(string Value);
        [Pair] public readonly partial record struct Span(ThingId From, int To);
        [Thing, JsonConverter(typeof(OwnConverter))] public readonly partial record struct Own(int Value);
        public class OwnConverter : JsonConverter<Own>
        {
            public override Own Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(reader.GetInt32());
            public override void Write(Utf8JsonWriter writer, Own value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
        }
        public record Wrapper<T>(T Item);

        """;

    // What the generator of System.Text.Json adds to the context.
    private const string Members = """
         : JsonSerializerContext
        {
            public Context(JsonSerializerOptions? options = null) : base(options) { }
            protected override JsonSerializerOptions? GeneratedSerializerOptions => null;
            public override System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(Type type) => null;
        }

        """;

    [Theory]
    [InlineData("typeof(ThingId)", "", "ThingId")]
    [InlineData("typeof(Code)", "", "Code")]
    [InlineData("typeof(ThingId?)", "", "ThingId")]
    [InlineData("typeof(ThingId[])", "", "ThingId")]
    [InlineData("typeof(Dictionary<ThingId, List<Code>>)", "", "Code ThingId")]
    [InlineData("typeof(IAsyncEnumerable<Code>)", "", "Code")]
    [InlineData("typeof(Memory<ThingId>)", "", "ThingId")]
    [InlineData("typeof(ReadOnlyMemory<ThingId>)", "", "ThingId")]
    [InlineData("typeof(Wrapper<Code>)", "", "Code")]
    [InlineData("typeof(Tuple<int, Code>)", "", "Code")]
    // Its converter asks the context for the value inside.
    [InlineData("typeof(Span)", "", "Span ThingId")]
    [InlineData("typeof(Order)", "public class Order { public ThingId Id { get; set; } public Order? Next { get; set; } }", "ThingId")]
    [InlineData("typeof(Order)", "public class Base { public ThingId Id { get; set; } } public class Order : Base;", "ThingId")]
    [InlineData("typeof(IOrder)", "public interface IBase { ThingId Id { get; } } public interface IOrder : IBase;", "ThingId")]
    [InlineData("typeof(Order)", "[JsonDerivedType(typeof(Big))] public class Order; public class Big : Order { public Code? Code { get; set; } }", "Code")]
    [InlineData("typeof(Order)", "public class Order { [JsonInclude] internal ThingId Id { get; set; } [JsonInclude] public Code? Code; }", "Code ThingId")]
    [InlineData("typeof(Order)", "public class Order { [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Code? Code { get; set; } }", "Code")]
    // Nothing writes this one, but JSON can set it.
    [InlineData("typeof(Order)", "public class Order { public ThingId Id { private get; set; } }", "ThingId")]
    // A name in an attribute doesn't help, because System.Text.Json can't see the type there either.
    [InlineData("typeof(Order)", "public class Order { [JsonConverter(typeof(ThingId.ValueJsonConverter))] public ThingId Id { get; set; } }", "ThingId")]
    [InlineData("typeof(Own)", "", "")]
    [InlineData("typeof(string)", "", "")]
    [InlineData("typeof(Order)", "public class Order { [JsonIgnore] public ThingId Id { get; set; } internal Code? Code { get; set; } public Code? Field; public static Code? Static { get; set; } public Own Own { get; set; } }", "")]
    [InlineData("typeof(Order)", "public class Base { public ThingId Id { get; set; } } public class Order : Base { [JsonIgnore] public new ThingId Id { get; set; } }", "")]
    [InlineData("typeof(Order)", "public class Order { [JsonConverter(typeof(Mine))] public ThingId Id { get; set; } } public class Mine : JsonConverterFactory { public override bool CanConvert(Type type) => true; public override JsonConverter? CreateConverter(Type type, JsonSerializerOptions options) => null; }", "")]
    public async Task Values_that_the_context_reaches_are_reported(string root, string types, string expected)
    {
        var found = await Analyze($"[JsonSerializable({root})] public partial class Context{Members}{types}");

        string.Join(" ", found.Select(NameIn).Order(StringComparer.Ordinal)).ShouldBe(expected);
        found.ShouldAllBe(diagnostic => diagnostic.Id == "SCRIBE410" && diagnostic.Severity == DiagnosticSeverity.Warning);
        found.ShouldAllBe(diagnostic => TextAt(diagnostic) == root.Substring("typeof(".Length, root.Length - "typeof()".Length));
    }

    [Fact]
    public async Task Fields_count_when_the_options_include_them()
    {
        var found = await Analyze($$"""
            [JsonSourceGenerationOptions(IncludeFields = true), JsonSerializable(typeof(Order))] public partial class Context{{Members}}
            public class Order { public ThingId Id; }
            """);

        found.Select(NameIn).ShouldBe(["ThingId"]);
    }

    [Theory]
    [InlineData("public class Order { public ThingId Id => new(1); }", "")]
    [InlineData("public class Order { public ThingId Id { get; private set; } }", "ThingId")]
    [InlineData("public class Order(ThingId id) { public ThingId Id { get; } = id; }", "ThingId")]
    [InlineData("public class Order { public ThingId Id { get; set; } }", "ThingId")]
    public async Task Read_only_properties_do_not_count_when_the_options_ignore_them(string order, string expected)
    {
        var found = await Analyze($"[JsonSourceGenerationOptions(IgnoreReadOnlyProperties = true), JsonSerializable(typeof(Order))] public partial class Context{Members}{order}");

        string.Join(" ", found.Select(NameIn)).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Mine<ThingId>", "ThingId")]
    [InlineData("OfThing", "ThingId")]
    [InlineData("Mine<Order>", "Order")]
    public async Task A_converter_in_the_options_attribute_counts_for_what_it_converts(string converter, string root)
    {
        var found = await Analyze($"""
            [JsonSourceGenerationOptions(Converters = new[] {Braces($"typeof({converter})")}), JsonSerializable(typeof({root})), JsonSerializable(typeof(Code))] public partial class Context{Members}
            public record Order(ThingId Id);
            public class OfThing : Mine<ThingId>;
            {OwnConverter}
            """);

        found.Select(NameIn).ShouldBe(["Code"]);
    }

    private const string OwnConverter = """
        public class Mine<T> : JsonConverter<T>
        {
            public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => default;
            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) { }
        }
        """;

    [Theory]
    [InlineData("class Setup { string M() => nameof(ThingId.ValueJsonConverter); }")]
    [InlineData("class Setup { object M(JsonSerializerOptions options) => (JsonConverter<ThingId>)options.GetConverter(typeof(ThingId)); }")]
    [InlineData("class Setup { object M() => new List<ThingId>(); }")]
    public async Task Code_that_only_names_a_converter_does_not_count(string code)
    {
        var found = await Analyze($"[JsonSerializable(typeof(ThingId))] public partial class Context{Members}{code}");

        found.Select(NameIn).ShouldBe(["ThingId"]);
    }

    [Theory]
    [InlineData("class Setup { object M() => new Context(new() { Converters = { new ThingId.ValueJsonConverter() } }); }")]
    [InlineData("class Setup { JsonConverter M() { ThingId.ValueJsonConverter converter = new(); return converter; } }")]
    [InlineData("class Setup { void Add<T>() where T : JsonConverter, new() { } void M() => Add<ThingId.ValueJsonConverter>(); }")]
    [InlineData("abstract class Another : JsonConverter<ThingId>;")]
    [InlineData("class Setup { object M() => new Mine<ThingId>(); } " + OwnConverter)]
    public async Task A_converter_that_the_project_uses_is_not_missing(string code)
    {
        var found = await Analyze($"[JsonSerializable(typeof(ThingId)), JsonSerializable(typeof(Code))] public partial class Context{Members}{code}");

        found.Select(NameIn).ShouldBe(["Code"]);
    }

    [Fact]
    public async Task A_converter_that_a_generator_uses_is_not_missing()
    {
        var project = new TestProject(Declarations + $"[JsonSerializable(typeof(ThingId))] public partial class Context{Members}")
            .WithFile("Resolver.g.cs", "// <auto-generated/>\nclass Resolver { object M() => new ThingId.ValueJsonConverter(); }")
            .AllowingCompilerErrors();

        (await Analyze(project)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Types_without_checks_can_have_this_rule_alone()
    {
        var project = new TestProject(Declarations + $"[JsonSerializable(typeof(ThingId))] public partial class Context{Members} class Test {{ ThingId M() => default; }}");

        var found = await Analyze(project, new Generator(isChecked: false), ValueImplementations.JsonRulesFor(s_things));

        found.Select(NameIn).ShouldBe(["ThingId"]);
    }

    [Fact]
    public async Task Types_of_another_project_have_a_converter_that_the_context_sees()
    {
        var types = new TestProject(Declarations).WithAssemblyName("Types").Generate(new Generator()).AssertCompiles().Compilation;
        using var stream = new MemoryStream();
        types.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        var project = new TestProject($"""
            using System;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            [JsonSerializable(typeof(ThingId)), JsonSerializable(typeof(Wrapper<Code>))] public partial class Context{Members}
            """).WithReference(MetadataReference.CreateFromImage(stream.ToArray()));

        (await Analyze(project)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Each_context_and_each_value_is_reported_once_with_what_to_do()
    {
        var found = await Analyze($"""
            [JsonSerializable(typeof(ThingId)), JsonSerializable(typeof(ThingId[])), JsonSerializable(typeof(Span))] public partial class Context{Members}
            #pragma warning disable SCRIBE410
            [JsonSerializable(typeof(ThingId))] public partial class Second{Members.Replace("Context(Json", "Second(Json")}
            """);

        found.Select(static diagnostic => diagnostic.GetMessage(null)).Order(StringComparer.Ordinal).ShouldBe(
        [
            "'Context' can't see the JSON converter of 'Span', because it is generated in the same project. It reads the type without the converter, so bad values throw an ArgumentException instead of a JsonException. Add 'new Span.ValueJsonConverter()' to the converters in the options of the context, or move 'Span' to another project.",
            "'Context' can't see the JSON converter of 'ThingId', because it is generated in the same project. It writes an object instead of the value alone, and can't read the value. Add 'new ThingId.ValueJsonConverter()' to the converters in the options of the context, or move 'ThingId' to another project.",
        ]);
    }

    [Theory]
    [InlineData("", "Its code for the type doesn't even compile until the type has '[method: JsonConstructor]'.")]
    [InlineData("[method: JsonConstructor]", "It reads the type without the converter, so bad values throw an ArgumentException instead of a JsonException.")]
    public async Task A_struct_with_an_invariant_needs_its_constructor_too(string attribute, string consequence)
    {
        var found = await Analyze($"""
            [JsonSerializable(typeof(Range))] public partial class Context{Members}
            {attribute} [Pair] public readonly partial record struct Range(int From, int To) {Braces("[Invariant] string? Ends() => null;")}
            """);

        found.ShouldHaveSingleItem().GetMessage(null).ShouldContain(consequence);
    }

    private static string Braces(string code) => "{ " + code + " }";

    private static string NameIn(Diagnostic diagnostic) => diagnostic.GetMessage(null).Split("the JSON converter of '")[1].Split('\'')[0];

    private static string TextAt(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);

    private static Task<Diagnostic[]> Analyze(string code) => Analyze(new TestProject(Declarations + code));

    private static Task<Diagnostic[]> Analyze(TestProject project) => Analyze(project, new Generator(), s_rules);

    private static async Task<Diagnostic[]> Analyze(TestProject project, Generator generator, ShapeSet rules)
    {
        var compilation = project.Generate(generator).AssertCompiles().Compilation;
        Exception? crash = null;
        var options = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions([]), (exception, _, _) => crash = exception, concurrentAnalysis: true, logAnalyzerExecutionTime: false);
        var found = await compilation.WithAnalyzers([rules.ToAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        crash.ShouldBeNull();
        return [.. found.Where(static diagnostic => !diagnostic.IsSuppressed)];
    }

    private static readonly ValueChecks s_checks = new() { Invariant = "InvariantAttribute" };

    private static readonly TypeShape s_things = Stencil.Types().WithAttribute("ThingAttribute");

    private static readonly TypeShape s_pairs = Stencil.Types().WithAttribute("PairAttribute");

    // Two shapes, each with its own rules, like a library with two kinds of values.
    private static readonly ShapeSet s_rules = new(s_checks.RulesFor(s_things), s_checks.RulesFor(s_pairs));

    private sealed class Generator(bool isChecked = true) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.Implement(s_things, ValueFeatures.All, isChecked ? s_checks : null);
            context.Implement(s_pairs, isChecked ? ValueFeatures.Json : ValueFeatures.Comparison, isChecked ? s_checks : null);
        }
    }
}
