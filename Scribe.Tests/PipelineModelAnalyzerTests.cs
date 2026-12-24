using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Ink;
using Shouldly;
using Xunit;

namespace Scribe.Tests;

public class PipelineModelAnalyzerTests
{
    [Theory]
    [InlineData("ISymbol Symbol", "SCRIBE400")]
    [InlineData("ImmutableArray<Location> Where", "SCRIBE400")]
    [InlineData("Inner Nested", "SCRIBE400")]
    [InlineData("ImmutableArray<string> Names", "SCRIBE401")]
    [InlineData("List<string> Names", "SCRIBE401")]
    [InlineData("IReadOnlyList<string> Names", "SCRIBE401")]
    [InlineData("Dictionary<string, int> Counts", "SCRIBE401")]
    [InlineData("string[] Names", "SCRIBE401")]
    [InlineData("PlainClass Part", "SCRIBE401")]
    [InlineData("Holder Nested", "SCRIBE401")]
    public async Task Reports_a_member_that_breaks_caching(string member, string id)
    {
        var diagnostics = await RunAsync(HandWritten($"record Model({member});", "Model"));

        diagnostics.Select(d => d.Id).ShouldBe([id]);
        diagnostics[0].Location.SourceTree!.ToString()
            .Substring(diagnostics[0].Location.SourceSpan.Start, 1).ShouldNotBe("c", "reported on the call, not the member");
    }

    [Theory]
    [InlineData("string Name, int Count, bool? Flag")]
    [InlineData("EquatableArray<string> Names, LocationInfo? Where")]
    [InlineData("EqualClass Part, EqualList Items")]
    [InlineData("System.Version Version, Tree Root")]
    public async Task Accepts_members_that_compare_by_value(string members) =>
        (await RunAsync(HandWritten($"record Model({members});", "Model"))).ShouldBeEmpty();

    [Fact]
    public async Task Accepts_a_list_in_a_record_with_its_own_Equals() =>
        (await RunAsync(HandWritten(
            "record Model(List<string> Names) { public virtual bool Equals(Model? other) => true; public override int GetHashCode() => 0; }",
            "Model"))).ShouldBeEmpty();

    [Theory]
    [InlineData("INamedTypeSymbol", "SCRIBE400")]
    [InlineData("ImmutableArray<string>", "SCRIBE401")]
    [InlineData("PlainClass", "SCRIBE401")]
    public async Task Reports_the_step_when_the_model_itself_breaks_caching(string model, string id) =>
        (await RunAsync(HandWritten("", model))).Select(d => d.Id).ShouldBe([id]);

    [Fact]
    public async Task Checks_every_kind_of_step()
    {
        var diagnostics = await RunAsync(Generator("record Model(string Name);", """
            var a = context.SyntaxProvider.ForAttributeWithMetadataName("X", (_, _) => true, (c, _) => c.TargetSymbol);
            var b = context.CompilationProvider.Select((c, _) => c.Assembly);
            var c = context.CompilationProvider.SelectMany((c, _) => c.SyntaxTrees);
            var d = context.CompilationProvider.Select((c, _) => c.AssemblyName);
            """));

        diagnostics.Select(d => d.Id).ShouldBe(["SCRIBE400", "SCRIBE400", "SCRIBE400"]);
    }

    [Fact]
    public async Task Accepts_a_step_with_its_own_comparer() =>
        (await RunAsync(Generator("", """
            var a = context.CompilationProvider.Select((c, _) => new List<string>()).WithComparer(null!);
            """))).ShouldBeEmpty();

    [Fact]
    public async Task Reports_shapes_for_equality_only()
    {
        var diagnostics = await RunAsync("""
            using System; using System.Collections.Generic; using Microsoft.CodeAnalysis; using Scribe.Shapes;
            record Model(ISymbol Symbol, List<string> Names);
            class Use { object M() => Stencil.ExposeClass().Etch<Model>((in ShapeEtchContext c) => null!); }
            """);

        diagnostics.Select(d => (d.Id, d.GetMessage(CultureInfo.InvariantCulture))).ShouldBe([(
            "SCRIBE401",
            "Member 'Names' of type 'Model' contains 'List<string>', which compares by reference, so an unchanged result looks new after every edit. Use EquatableArray.")]);
    }

    private static string HandWritten(string declaration, string model) => Generator(declaration,
        $"context.SyntaxProvider.CreateSyntaxProvider<{model}>((_, _) => true, (_, _) => default!);");

    private static string Generator(string declaration, string body) => $$"""
        using System; using System.Collections.Generic; using System.Collections.Immutable;
        using Microsoft.CodeAnalysis; using Scribe.Cache;
        record Inner(ISymbol Symbol);
        record Holder(List<int> Items);
        record Tree(string Name, Tree? Child);
        class PlainClass { }
        class EqualClass { public override bool Equals(object? o) => true; public override int GetHashCode() => 0; }
        class EqualList : List<int> { public override bool Equals(object? o) => true; public override int GetHashCode() => 0; }
        {{declaration}}
        class G : IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context)
            {
                {{body}}
            }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source) =>
        AnalyzerRunner.RunAsync(new PipelineModelAnalyzer(), source);
}
