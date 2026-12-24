using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Testing;

public class TestProjectTests
{
    [Fact]
    public Task Marked_diagnostics_match() =>
        new TestProject("class {|T001:Widget|} { class {|T001:Inner|} { } } sealed class Ok { }")
            .AssertDiagnosticsAsync(new SealedAnalyzer());

    [Fact]
    public async Task A_missing_diagnostic_fails_and_says_where()
    {
        var failure = await Should.ThrowAsync<TestFailedException>(
            new TestProject("sealed class {|T001:Widget|} { }").AssertDiagnosticsAsync(new SealedAnalyzer()));

        failure.Message.ShouldBe(
            "Expected, but not reported:" + Environment.NewLine + "  Test.cs(1,14): T001  [Widget]");
    }

    [Fact]
    public async Task An_unexpected_diagnostic_fails_and_shows_its_message()
    {
        var failure = await Should.ThrowAsync<TestFailedException>(
            new TestProject("class Widget { }").AssertDiagnosticsAsync(new SealedAnalyzer()));

        failure.Message.ShouldBe(
            "Reported, but not expected:" + Environment.NewLine
            + "  Test.cs(1,7): T001: Widget isn't sealed  [Widget]");
    }

    [Fact]
    public async Task A_diagnostic_in_another_file_does_not_match()
    {
        var project = new TestProject("sealed class {|T001:Aaaa|} { }")
            .WithFile("Other.cs", "       class Bbbb { }");

        await Should.ThrowAsync<TestFailedException>(project.AssertDiagnosticsAsync(new SealedAnalyzer()));
    }

    [Fact]
    public async Task Source_with_errors_has_to_be_allowed()
    {
        var project = new TestProject("class {|T001:Widget|} : Missing { }");

        (await Should.ThrowAsync<TestFailedException>(project.AssertDiagnosticsAsync(new SealedAnalyzer())))
            .Message.ShouldContain("CS0246");
        await project.AllowingCompilerErrors().AssertDiagnosticsAsync(new SealedAnalyzer());
    }

    [Fact]
    public async Task An_analyzer_that_throws_fails_the_test() =>
        (await Should.ThrowAsync<TestFailedException>(
            new TestProject("class Widget { }").AnalyzeAsync(new ThrowingAnalyzer())))
        .InnerException.ShouldBeOfType<InvalidOperationException>();

    [Fact]
    public void Marks_nest_and_other_braces_stay()
    {
        var (code, expected) = Markup.Parse("{|A1:x {|B2:y|}|} {|z|} { | }");

        code.ShouldBe("x y {|z|} { | }");
        expected.ShouldBe(
            [new ExpectedDiagnostic("B2", new TextSpan(2, 1)), new ExpectedDiagnostic("A1", new TextSpan(0, 3))]);
        Should.Throw<ArgumentException>(() => Markup.Parse("{|A1:x"));
    }

    [Fact]
    public void Generated_code_is_returned_and_compiled()
    {
        var output = new TestProject("partial class Widget { }").Generate(new NameGenerator("{0}"));

        output.Files.Keys.ShouldBe(["Widget.g.cs"]);
        output.AssertCompiles().SingleFile().ShouldBe("partial class Widget { public const string Name = \"Widget\"; }");
    }

    [Fact]
    public void Generated_code_that_does_not_compile_fails() =>
        Should.Throw<TestFailedException>(() =>
                new TestProject("partial class Widget { }").Generate(new NameGenerator("\"")).AssertCompiles())
            .Message.ShouldContain("Widget.g.cs");

    [Fact]
    public void Generators_see_project_properties() =>
        new TestProject("partial class Widget { }")
            .WithProperty("Suffix", "Dto")
            .Generate(new NameGenerator("{0}"))
            .SingleFile().ShouldContain("\"WidgetDto\"");

    [Fact]
    public void A_generator_that_throws_fails_the_test() =>
        Should.Throw<TestFailedException>(() =>
                new TestProject("class Widget { }").Generate(new NameGenerator("{1}")))
            .InnerException.ShouldBeOfType<FormatException>();

    [Fact]
    public void Caching_is_checked()
    {
        var project = new TestProject("partial class Widget { }");

        project.AssertCached(new NameGenerator("{0}"), "Names");
        Should.Throw<TestFailedException>(() => project.AssertCached(new UncachedGenerator()))
            .Message.ShouldContain("ran again");
        Should.Throw<TestFailedException>(() => project.AssertCached(new NameGenerator("{0}"), "Typo"))
            .Message.ShouldContain("Names");
        Should.Throw<TestFailedException>(() =>
                new TestProject("struct Nothing;").AssertCached(new NameGenerator("{0}")))
            .Message.ShouldContain("no output");
    }

    [Fact]
    public async Task A_fix_returns_the_changed_project()
    {
        var project = new TestProject("class {|T001:Widget|} { }").WithFile("B.cs", "class Gear { }");

        var once = await project.FixAsync(new SealFix(), new SealedAnalyzer());
        var all = await project.FixAllAsync(new SealFix(), new SealedAnalyzer());

        // Files are fixed in path order, so B.cs comes first.
        once["B.cs"].ShouldBe("sealed class Gear { }");
        once.Source.ShouldBe("class Widget { }");
        all.Source.ShouldBe("sealed class Widget { }");
        await all.AssertDiagnosticsAsync(new SealedAnalyzer());
        await Should.ThrowAsync<TestFailedException>(all.FixAsync(new SealFix(), new SealedAnalyzer()));
        await Should.ThrowAsync<TestFailedException>(
            project.FixAsync(new SealFix(), new SealedAnalyzer(), title: "Other"));
    }

    [Fact]
    public async Task A_project_can_reference_another()
    {
        var contracts = new TestProject("namespace Shop; public interface IWidget { }").WithAssemblyName("Contracts");

        await new TestProject("sealed class Gear : Shop.IWidget { }")
            .WithReference(contracts)
            .AssertDiagnosticsAsync(new SealedAnalyzer());
    }

#pragma warning disable RS1036, RS1041, RS1042, RS1038 // Components for these tests only, never shipped.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class SealedAnalyzer : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor s_rule =
            new("T001", "Seal", "{0} isn't sealed", "Test", DiagnosticSeverity.Warning, true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [s_rule];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSymbolAction(
                static ctx =>
                {
                    if (!ctx.Symbol.IsSealed)
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(s_rule, ctx.Symbol.Locations[0], ctx.Symbol.Name));
                    }
                },
                SymbolKind.NamedType);
        }
    }

    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class ThrowingAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            new SealedAnalyzer().SupportedDiagnostics;

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSymbolAction(static _ => throw new InvalidOperationException(), SymbolKind.NamedType);
        }
    }

    private sealed class SealFix : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => ["T001"];

        public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

        public override async Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            var root = (await context.Document.GetSyntaxRootAsync(context.CancellationToken))!;
            var type = root.FindNode(context.Span).FirstAncestorOrSelf<ClassDeclarationSyntax>()!;
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Seal",
                    async ct =>
                    {
                        var text = await context.Document.GetTextAsync(ct);
                        return context.Document.WithText(
                            text.WithChanges(new TextChange(new TextSpan(type.SpanStart, 0), "sealed ")));
                    },
                    "Seal"),
                context.Diagnostics);
        }
    }

    [Generator]
    private sealed class NameGenerator(string format) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var suffix = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.Suffix", out var value) ? value : string.Empty);
            var names = context.SyntaxProvider
                .CreateSyntaxProvider(
                    static (node, _) => node is ClassDeclarationSyntax { Identifier.ValueText: not "Unrelated" },
                    static (ctx, _) => ((ClassDeclarationSyntax)ctx.Node).Identifier.ValueText)
                .WithTrackingName("Names");
            context.RegisterSourceOutput(names.Combine(suffix), (output, pair) =>
                output.AddSource(pair.Left + ".g.cs",
                    $"partial class {pair.Left} {{ public const string Name = \""
                    + string.Format(System.Globalization.CultureInfo.InvariantCulture, format, pair.Left)
                    + pair.Right + "\"; }"));
        }
    }

    [Generator]
    private sealed class UncachedGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(context.CompilationProvider, static (output, _) =>
                output.AddSource("Always.g.cs", "// new every time"));
    }
}
