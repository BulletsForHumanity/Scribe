using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Fixes;
using Scribe.Ink;
using Scribe.Shapes;
using Scribe.Testing;

namespace Scribe.Tests;

public class RulesGeneratorTests
{
    private const string Widget = """
        using Scribe.Shapes;
        namespace Shop;
        [ScribeRules]
        public static class WidgetRules
        {
            private static readonly TypeShape s_widgets = Stencil.Types().Named("^Widget").MustBeAbstract();
            public static readonly TypeShape Sealed = Stencil.Types().Named("^Widget").MustBeSealed("SHOP1");
            internal static Shape<string> Partial { get; } =
                Stencil.Types().Named("^Widget").MustBePartial("SHOP2").Select<string>(static found => found.Symbol.Name);
            public static readonly string Text = "";
        }
        """;

    [Fact]
    public async Task Rules_become_an_analyzer_and_code_fixes_that_work()
    {
        var compilation = Generate(Library(Widget, fixes: true), out var diagnostics);
        diagnostics.ShouldBeEmpty();
        var assembly = Load(compilation);
        var analyzer = (DiagnosticAnalyzer)Activator.CreateInstance(assembly.GetType("Shop.WidgetRulesAnalyzer")!)!;
        var fixes = (CodeFixProvider)Activator.CreateInstance(assembly.GetType("Shop.WidgetRulesFixes")!)!;

        analyzer.SupportedDiagnostics.Select(static rule => rule.Id).Order().ShouldBe(["SHOP1", "SHOP2"]);
        analyzer.GetType().GetCustomAttribute<DiagnosticAnalyzerAttribute>()!.Languages.ShouldBe(["C#"]);
        fixes.GetType().GetCustomAttribute<ExportCodeFixProviderAttribute>()!.Languages.ShouldBe(["C#"]);
        var changed = await new TestProject("partial class Widget { }").FixAsync(fixes, analyzer);
        changed.Source.ShouldBe("sealed partial class Widget { }");
    }

    [Fact]
    public void Without_the_fixes_package_there_is_only_an_analyzer() =>
        Types(Library(Widget, fixes: false)).ShouldBe(["WidgetRules", "WidgetRulesAnalyzer"]);

    [Fact]
    public void A_class_you_write_yourself_is_left_out() =>
        Types(Library(Widget + """
            public sealed class WidgetRulesFixes() : Scribe.Fixes.ShapeCodeFixProvider(WidgetRules.Sealed);
            """, fixes: true)).ShouldBe(["WidgetRules", "WidgetRulesFixes", "WidgetRulesAnalyzer"], ignoreOrder: true);

    [Fact]
    public void A_project_with_the_fixes_package_gets_the_fixes_for_the_rules_it_references()
    {
        const string friend = """[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Fixes")] """;
        var rules = Library(Widget.Replace("namespace", friend + "namespace", StringComparison.Ordinal), fixes: false).WithAssemblyName("Rules");
        var hidden = Library(Widget.Replace("public", "internal", StringComparison.Ordinal), fixes: false).WithAssemblyName("Hidden");
        var complete = Library(Widget + "public sealed class WidgetRulesFixes;", fixes: false).WithAssemblyName("Complete");

        Types(Library("", fixes: true).WithAssemblyName("Fixes").WithReference(rules)).ShouldBe(["WidgetRulesFixes"]);
        Types(Library("", fixes: true).WithAssemblyName("Fixes").WithReference(hidden)).ShouldBeEmpty();
        Types(Library("", fixes: true).WithAssemblyName("Fixes").WithReference(complete)).ShouldBeEmpty();
        Types(Library("", fixes: false).WithAssemblyName("Fixes").WithReference(rules)).ShouldBeEmpty();
        Library("", fixes: true).WithAssemblyName("Fixes").WithReference(rules).AssertCached(new RulesGenerator());
    }

    [Fact]
    public void Nested_classes_in_the_global_namespace_keep_their_names_apart() =>
        Types(Library("""
            using Scribe.Shapes;
            static class A { [ScribeRules] internal static class Rules { internal static readonly TypeShape @class = Stencil.Types().MustBeSealed(); } }
            static class B { [ScribeRules] internal static class Rules { internal static readonly TypeShape One = Stencil.Types().MustBeSealed(); } }
            """, fixes: false)).ShouldBe(["A", "B", "ARulesAnalyzer", "BRulesAnalyzer"], ignoreOrder: true);

    [Fact]
    public void A_class_split_over_two_files_is_generated_once() =>
        Types(Library("""
            using Scribe.Shapes;
            [ScribeRules] static partial class Rules { internal static readonly TypeShape One = Stencil.Types().MustBeSealed(); }
            static partial class Rules { internal static readonly TypeShape Two = Stencil.Types().MustBePartial(); }
            """, fixes: false)).ShouldBe(["Rules", "RulesAnalyzer"]);

    [Fact]
    public void A_class_without_visible_rules_gets_a_warning()
    {
        Generate(Library("""
            using Scribe.Shapes;
            [ScribeRules] static class Rules { static readonly TypeShape s_one = Stencil.Types().MustBeSealed(); }
            """, fixes: false), out var diagnostics);

        var warning = diagnostics.ShouldHaveSingleItem();
        warning.Id.ShouldBe("SCRIBE904");
        warning.Location.SourceSpan.Length.ShouldBe("Rules".Length);
    }

    [Fact]
    public void An_unrelated_edit_generates_nothing_again()
    {
        Library(Widget, fixes: true).AssertCached(new RulesGenerator());
        Library(Widget, fixes: true).AssertCachedWhenMoved(new RulesGenerator());
    }

    private static TestProject Library(string source, bool fixes)
    {
        var project = new TestProject(source)
            .WithReference(typeof(Stencil)).WithReference(typeof(Compilation)).WithReference(typeof(CSharpCompilation));
        return fixes
            ? project.WithReference(typeof(ShapeCodeFixProvider)).WithReference(typeof(CodeFixProvider))
                .WithReference(typeof(System.Composition.SharedAttribute))
            : project;
    }

    private static Compilation Generate(TestProject project, out IReadOnlyList<Diagnostic> diagnostics)
    {
        var input = project.ToCompilation();
        CSharpGeneratorDriver.Create(
                [new RulesGenerator().AsSourceGenerator()], parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options)
            .RunGeneratorsAndUpdateCompilation(input, out var output, out var reported, TestContext.Current.CancellationToken);
        diagnostics = reported;
        output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        return output;
    }

    private static string[] Types(TestProject project) =>
    [
        .. Generate(project, out _).SyntaxTrees
            .SelectMany(static tree => tree.GetCompilationUnitRoot().DescendantNodes(static node => node is not TypeDeclarationSyntax))
            .OfType<TypeDeclarationSyntax>().Select(static type => type.Identifier.Text).Distinct(),
    ];

    private static Assembly Load(Compilation compilation)
    {
        using var image = new MemoryStream();
        compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        image.Position = 0;
        return AssemblyLoadContext.Default.LoadFromStream(image);
    }
}
