using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Fixes;
using Scribe.Ink;
using Scribe.Shapes;
using Scribe.Testing;

namespace Scribe.Tests.Shapes;

/// <summary>Compiles all C# examples of <c>docs/dsl.md</c> as one library, and uses it.</summary>
public class DslDocumentationTests
{
    private static readonly Assembly s_library = Compile();

    private const string Contracts = """
        using System;
        using System.Threading.Tasks;
        using Shop;
        namespace Shop
        {
            public interface IWidget; public interface ICommand; public interface IQuery; public interface IEvent;
            public interface IAggregate; public interface IKey; public interface ITable;
            public abstract class Handler<T>;
            public class Store { public void Save() { } }
            public class TableAttribute<T>(string name) : Attribute;
            public class AppliesAttribute<T> : Attribute;
            public class AppliedByAttribute<T> : Attribute;
        }

        """;

    [Theory]
    [InlineData("public {|SCRIBE005:class|} Gear : IWidget;")]
    [InlineData("{|SCRIBE011:{|SCRIBE005:class|}|} Gear : IWidget;")]
    [InlineData("public sealed class Gear : IWidget;")]
    public Task The_first_example_reports(string code) =>
        new TestProject(Contracts + code).AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("WidgetRulesAnalyzer"));

    [Fact]
    public async Task The_generated_fixes_repair_the_first_example() =>
        (await new TestProject("namespace Shop; public interface IWidget; public class Gear : IWidget;")
            .FixAsync(Create<CodeFixProvider>("WidgetRulesFixes"), Create<DiagnosticAnalyzer>("WidgetRulesAnalyzer")))
        .Source.ShouldEndWith("public sealed class Gear : IWidget;");

    [Fact]
    public Task Code_that_follows_the_rules_is_clean() =>
        new TestProject(Contracts + """
            sealed class AddCommand : ICommand
            {
                class AddHandler : Handler<AddCommand> { public Task HandleAsync() { new Store().Save(); return Task.CompletedTask; } }
            }
            [AppliedBy<Order>] sealed record Added(int Count) : IEvent;
            class Order : IAggregate { [Applies<Added>] void Apply(Added added) { } }
            class Key : IKey;
            [Table<Key>("orders")] class Orders : ITable;
            sealed class Find : IQuery;
            readonly struct Get : IQuery;
            """).AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("ShopRulesAnalyzer"));

    [Fact]
    public Task Every_example_rule_reports_what_the_page_says() =>
        new TestProject(Contracts + """
            {|SHOP500:class|} {|SHOP511:{|SHOP501:Add|}|} : ICommand;
            sealed class TwoCommand : ICommand;
            class {|SHOP512:Both|} : Handler<TwoCommand> { void {|SHOP505:Handle|}() { } Task {|SHOP505:HandleAsync|}() => Task.CompletedTask; }
            [{|SHOP514:AppliedBy<Order>|}] sealed record Lost : IEvent { public int {|SHOP502:Count|} { get; set; } }
            [{|SHOP513:AppliedBy<string>|}] sealed record Wrong : IEvent;
            class Order : IAggregate;
            class Elsewhere { [Applies<Lost>] {|SHOP507:int|} {|SHOP506:Apply|}() { new Store().{|SHOP515:Save|}(); return 1; } }
            {|SHOP503:class|} Find : IQuery;
            struct {|SHOP504:Get|} : IQuery;
            [Table<{|SHOP508:string|}>({|SHOP509:""|})] class Orders : ITable;
            class {|SHOP510:Plain|} : ITable;
            """).AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("ShopRulesAnalyzer"));

    [Theory]
    [InlineData("EventGenerator", "Fine.g.cs", "Open.g.cs")]
    [InlineData("StrictEventGenerator", "Fine.strict.g.cs")]
    public void The_generators_differ_in_what_they_do_with_a_broken_rule(string generator, params string[] files)
    {
        var project = new TestProject(Contracts + "sealed record Fine : IEvent; record Open : IEvent;");

        project.Generate(Create<IIncrementalGenerator>(generator)).AssertCompiles().Files.Keys.Order().ShouldBe(files);
        project.AssertCached(Create<IIncrementalGenerator>(generator));
        project.AssertCachedWhenMoved(Create<IIncrementalGenerator>(generator));
    }

    private static T Create<T>(string name) => (T)Activator.CreateInstance(s_library.GetType(name)!)!;

    /// <summary>Blocks that declare types stand alone. The others are members of <c>ShopRules</c>.</summary>
    private static Assembly Compile()
    {
        var blocks = Regex.Matches(ReadDocument("dsl.md"), "```csharp\n(.*?)```", RegexOptions.Singleline)
            .Select(static match => match.Groups[1].Value).ToList();
        var types = blocks.Where(static block => Regex.IsMatch(block, @"^(\[|public sealed|public static class)", RegexOptions.None)).ToList();
        var source = $$"""
            using System; using System.Linq; using System.Threading.Tasks;
            using Microsoft.CodeAnalysis; using Microsoft.CodeAnalysis.Diagnostics;
            using Scribe; using Scribe.Cache; using Scribe.Shapes;
            [ScribeRules] public static class ShopRules { {{string.Concat(blocks.Except(types))}} }
            {{string.Concat(types)}}
            """;
        var input = new TestProject(source)
            .WithReference(typeof(Stencil)).WithReference(typeof(Compilation)).WithReference(typeof(CSharpCompilation))
            .WithReference(typeof(ShapeCodeFixProvider)).WithReference(typeof(CodeFixProvider))
            .WithReference(typeof(System.Composition.SharedAttribute))
            .ToCompilation();
        CSharpGeneratorDriver.Create(
                [new RulesGenerator().AsSourceGenerator()], parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options)
            .RunGeneratorsAndUpdateCompilation(input, out var output, out _);

        using var image = new MemoryStream();
        var result = output.Emit(image);
        result.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        return Assembly.Load(image.ToArray());
    }

    private static string ReadDocument(string name)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Scribe.slnx")))
        {
            folder = folder.Parent!;
        }

        return File.ReadAllText(Path.Combine(folder.FullName, "docs", name)).ReplaceLineEndings("\n");
    }
}
