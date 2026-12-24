using Scribe.Ink;
using Shouldly;
using Xunit;

namespace Scribe.Tests;

public class GeneratedCodePerformanceAnalyzerTests
{
    [Theory]
    [InlineData("""q.Line("dynamic x = value;");""")]
    [InlineData("""q.Line("return Call((dynamic)value);");""")]
    [InlineData("""q.Line($"return global::System.@Activator.CreateInstance(typeof({name}));");""")]
    [InlineData("""q.Line("var t = open.MakeGenericType(arg);");""")]
    [InlineData("""q.Line($"foreach (var p in typeof({name}).GetProperties())");""")]
    [InlineData("""q.Line($"typeof({name}).GetProperty(\"X\");");""")]
    [InlineData("""q.Line("var a = type.GetCustomAttribute<Foo>();");""")]
    [InlineData("""q.Line("if (new global::System.Text.RegularExpressions.@Regex(\"a\").IsMatch(s))");""")]
    [InlineData("""q.Lines("static void M()\n{\n    var o = new JsonSerializerOptions();\n}");""")]
    [InlineData("""q.Line("static Regex Create() => new Regex(\"a\");");""")]
    [InlineData("""q.LinesFor(new[] { 1 }, i => $"var r = new Regex(\"{i}\");");""")]
    [InlineData("""using (q.Block("foreach (var m in typeof(X).GetMethods())")) { }""")]
    public async Task Reports_a_slow_pattern(string statement) =>
        (await RunAsync(statement)).ShouldBe(["SCRIBE402"]);

    [Theory]
    [InlineData("""q.Line("private static readonly Regex Pattern = new Regex(\"a\");");""")]
    [InlineData("""q.Lines("private static readonly Regex Pattern =\n    new Regex(\"a\");");""")]
    [InlineData("""q.Line("static readonly JsonSerializerOptions O = new JsonSerializerOptions { WriteIndented = true };");""")]
    [InlineData("""q.Line("// dynamic x = Activator.CreateInstance(t);");""")]
    [InlineData("""q.Summary("Avoids Activator.CreateInstance.");""")]
    [InlineData("""q.Line("var name = command.GetType().Name;");""")]
    [InlineData("""q.Line("var p = element.GetProperty(\"id\");");""")]
    [InlineData("""q.Line("int dynamicCount = 1;");""")]
    [InlineData("""Other.Line("dynamic x = 1;");""")]
    public async Task Accepts_other_code(string statement) =>
        (await RunAsync(statement)).ShouldBeEmpty();

    private static async Task<IEnumerable<string>> RunAsync(string statement)
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new GeneratedCodePerformanceAnalyzer(), $$"""
            using Scribe;
            static class Other { public static void Line(string s) { } }
            class Renderer { void M(Quill q, string name) { {{statement}} } }
            """);
        return diagnostics.Select(static d => d.Id);
    }
}
