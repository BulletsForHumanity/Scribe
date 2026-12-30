using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Output;

/// <summary>
///     The editor runs generators and analyzers while someone types. An exception then takes away the
///     generated code of the whole project.
/// </summary>
public class UnfinishedCodeTests
{
    private const string Attributes = """
        #nullable enable
        using System;
        class KeyAttribute : Attribute;
        class RuleAttribute(string? name = null) : Attribute { public string? Name => name; }
        class NormalizeAttribute(string? name = null) : Attribute { public string? Name => name; }
        class InvariantAttribute : Attribute;
        class OrderAttribute(int position = 0) : Attribute { public int Position => position; public bool Descending { get; set; } }
        class LengthAttribute : Attribute { public int Min { get; set; } public int Max { get; set; } }
        class RangeAttribute(long min, long max) : Attribute { public long Min => min; public long Max => max; }
        class PatternAttribute(string pattern) : Attribute { public string Pattern => pattern; }
        class CharactersAttribute(string more = "") : Attribute { public string More => more; public bool Digits { get; set; } }
        class FormatAttribute(string format) : Attribute { public string Format => format; }
        class AllowDefaultAttribute : Attribute;
        class NoteAttribute(object value, params Type[] types) : Attribute { public object Value => value; public Type[] Types => types; }
        """;

    // Nobody touches this file, so it has to go on compiling.
    private const string Untouched = """
        [Key] public partial record Name([Length(Max = 9)] string Value);
        [Key] public readonly partial record struct Id(int Value);
        class Uses { Name _name = Name.Create("x"); Id _id = Id.Create(1); }
        """;

    private static readonly TypeShape s_keys = Stencil.Types().WithAttribute("KeyAttribute");

    private static readonly ValueChecks s_checks = new()
    {
        Rule = "RuleAttribute",
        Normalize = "NormalizeAttribute",
        Invariant = "InvariantAttribute",
        Order = "OrderAttribute",
        Length = "LengthAttribute",
        Range = "RangeAttribute",
        Pattern = "PatternAttribute",
        Characters = "CharactersAttribute",
        Format = "FormatAttribute",
        AllowDefault = "AllowDefaultAttribute",
        Comparable = s_keys,
    };

    [Theory]
    [InlineData("[Key] public partial record Email([Pattern(\"[a-z]+\"), Characters(\"@\", Digits = true)] string Value);")]
    [InlineData("[Key] public partial record Address([Length(Min = 1, Max = 50)] string Street, [Order(1), Range(1, 99)] int Number = 5);")]
    [InlineData("[Key] public partial record Code(string Value) { [Rule(\"Value\")] static string? Check(string value) => null; [Normalize] static string Trim(string value) => value; }")]
    [InlineData("[Key] public readonly partial record struct Day([property: Note(\"a\", typeof(int)), Format(\"yyyy\")] DateOnly Value) { [Invariant] string? Fine() => null; }")]
    [InlineData("partial class Outer<T> { [Key, AllowDefault] public partial class Inner { public Inner(T value) => Value = value; public T Value { get; } } }")]
    public async Task Typing_never_breaks_the_rest_of_the_project(string code)
    {
        for (var length = 1; length <= code.Length; length++)
        {
            var typed = code.Substring(0, length);
            Generate(typed).Exception.ShouldBeNull(typed);
            await RulesShouldSurvive(typed);
        }
    }

    [Theory]
    [InlineData("[Pattern(5)] string V")]
    [InlineData("[Pattern] string V")]
    [InlineData("[Pattern(Missing.X)] string V")]
    [InlineData("[Length(1, 2)] string V")]
    [InlineData("[Length(Min = \"a\")] string V")]
    [InlineData("[Characters(5)] string V")]
    [InlineData("[Range(\"a\", 1)] int V")]
    [InlineData("[Order(\"a\")] int V")]
    [InlineData("[Format(1)] int V")]
    [InlineData("[property: Note] string V")]
    [InlineData("[property: Note(Missing)] string V")]
    [InlineData("[property: Note(1, typeof(Missing))] string V")]
    [InlineData("[property: Note(1, null)] string V")]
    [InlineData("[property: System.Text.Json.Serialization.JsonPropertyName(5)] string V")]
    [InlineData("[property: System.Text.Json.Serialization.JsonPropertyName(new[] { \"a\" })] string V")]
    [InlineData("[property: System.Text.Json.Serialization.JsonIgnore(Condition = Missing)] string V")]
    [InlineData("string V, ")]
    [InlineData("string V, string V")]
    [InlineData("string")]
    [InlineData("Missing V")]
    [InlineData("ref int V")]
    [InlineData("int V = \"a\"")]
    [InlineData("DayOfWeek V = Missing")]
    public async Task Wrong_code_never_breaks_the_rest_of_the_project(string parameters)
    {
        await ShouldSurvive($"[Key] public partial record A({parameters}) {{ [Rule(5)] static string? Check(string v) => null; }}");
        await ShouldSurvive($"[Key] public partial record A({parameters}, int Other);");
    }

    [Theory]
    [InlineData("[Pattern(5)] string V", "CS1503")]
    [InlineData("[property: Note(1, typeof(Missing))] string V", "SCRIBE494", "[Note(1, typeof(Missing))] on 'V' has a mistake")]
    [InlineData("[property: Note(new[] { Missing })] string V", "SCRIBE494", "[Note(new[] { Missing })] on 'V' has a mistake")]
    [InlineData("[property: Pattern(5)] string V", "SCRIBE494", "[Pattern(5)] on 'V' has a mistake")]
    [InlineData("[property: Missing] string V", "SCRIBE494", "[Missing] on 'V' has a mistake")]
    [InlineData("string", "CS1001")]
    public void Only_the_users_own_mistake_is_reported(string parameters, string id, string message = "")
    {
        var (after, _, reported) = Generate($"[Key] public partial record A({parameters});");
        var errors = Errors(after).Concat(reported).ToArray();

        errors.Select(static error => error.Id).ShouldBe([id]);
        errors[0].GetMessage(null).ShouldContain(message);
        errors[0].Location.GetLineSpan().Path.ShouldBe("Typed.cs");
    }

    private static async Task ShouldSurvive(string code)
    {
        var (after, exception, _) = Generate(code);

        exception.ShouldBeNull(code);
        Errors(after).Where(static error => error.Location.SourceTree?.FilePath == "Untouched.cs").ShouldBeEmpty(code);
        await RulesShouldSurvive(code);
    }

    private static async Task RulesShouldSurvive(string code) =>
        (await Project(code).AnalyzeAsync(new ShapeAnalyzer(s_checks.RulesFor(s_keys)))).ShouldNotContain(static found => found.Id == "AD0001", code);

    private static IEnumerable<Diagnostic> Errors(Compilation compilation) =>
        compilation.GetDiagnostics().Where(static found => found.Severity == DiagnosticSeverity.Error);

    private static (Compilation After, Exception? Exception, IEnumerable<Diagnostic> Reported) Generate(string code)
    {
        var compilation = Project(code).ToCompilation();
        var options = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        var driver = CSharpGeneratorDriver.Create([new Generator().AsSourceGenerator()], parseOptions: options)
            .RunGeneratorsAndUpdateCompilation(compilation, out var after, out var reported);
        return (after, driver.GetRunResult().Results.Single().Exception, reported);
    }

    private static TestProject Project(string code) =>
        new TestProject(Attributes).WithFile("Untouched.cs", Untouched).WithFile("Typed.cs", "using System;\n" + code).AllowingCompilerErrors();

    private sealed class Generator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.Implement(s_keys, ValueFeatures.All | ValueFeatures.WherePossible, s_checks);
    }
}
