using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Scribe.Fixes;
using Scribe.Shapes;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>
///     Validates that <see cref="CodeFixes.ToCodeFixes"/> dispatches
///     each <see cref="FixKind"/> to the correct code action and produces the
///     expected source transformation.
/// </summary>
public class ShapeFixProviderTests
{
    private static readonly string[] _allThreeIds = ["SCRIBE001", "SCRIBE005", "SCRIBE007"];

    private readonly record struct Collected(string Fqn);

    [Fact]
    public async Task AddPartialModifier_adds_partial_keyword()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustBePartial()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var result = await ApplyFirstFix(shape, "public class Widget { }");
        result.ShouldContain("partial class Widget");
    }

    [Fact]
    public async Task AddSealedModifier_adds_sealed_keyword_before_partial()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustBeSealed()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var result = await ApplyFirstFix(shape, "public partial class Widget { }");
        result.ShouldContain("sealed partial class Widget");
    }

    [Fact]
    public async Task AddInterfaceToBaseList_appends_interface_when_base_list_absent()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustImplement("System.IDisposable")
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var result = await ApplyFirstFix(shape, "public sealed class Widget { public void Dispose() { } }");
        result.ShouldContain(": System.IDisposable");
    }

    [Fact]
    public async Task AddInterfaceToBaseList_appends_to_existing_base_list()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustImplement("System.IDisposable")
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var source = "public class Widget : System.IComparable { public int CompareTo(object o) => 0; public void Dispose() { } }";
        var result = await ApplyFirstFix(shape, source);
        result.ShouldContain("IComparable");
        result.ShouldContain("IDisposable");
    }

    [Fact]
    public async Task AddAttribute_prepends_attribute_without_Attribute_suffix()
    {
        // Primary selector is ThingAttribute; Marker is the secondary must-have that fires.
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .WithAttribute("ThingAttribute")
            .MustHaveAttribute("MarkerAttribute")
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var source = @"
public sealed class ThingAttribute : System.Attribute { }
public sealed class MarkerAttribute : System.Attribute { }
[Thing] public class Widget { }
";
        var result = await ApplyFirstFix(shape, source);
        result.ShouldContain("[Marker]");
        result.ShouldContain("class Widget");
    }

    [Fact]
    public async Task ToCodeFixes_reports_all_check_ids_as_fixable()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustBePartial()
            .MustBeSealed()
            .MustImplement("System.IDisposable")
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var provider = shape.ToCodeFixes();
        provider.FixableDiagnosticIds.ShouldBe(_allThreeIds);
    }

    [Theory]
    [InlineData("class Widget { }", "sealed class Widget { }")]
    [InlineData("partial class Widget { }", "sealed partial class Widget { }")]
    [InlineData("[System.Obsolete]\nclass Widget { }", "[System.Obsolete]\nsealed class Widget { }")]
    public async Task AddModifier_keeps_doc_comment_above_the_declaration(string declaration, string expected)
    {
        const string Doc = "/// <summary>A widget.</summary>\n";
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustBeSealed()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        (await ApplyFirstFix(shape, Doc + declaration)).ShouldBe(Doc + expected);
    }

    [Theory]
    [InlineData("sealed class Widget { }", "class Widget { }")]
    [InlineData("static class Widget { }", "class Widget { }")]
    [InlineData("abstract class Widget { }", "class Widget { }")]
    [InlineData("partial class Widget { }", "class Widget { }")]
    [InlineData("sealed partial class Widget { }", "partial class Widget { }")]
    public async Task RemoveModifier_keeps_doc_comment(string declaration, string expected)
    {
        const string Doc = "/// <summary>A widget.</summary>\n";
        var modifier = declaration.Substring(0, declaration.IndexOf(' ', StringComparison.Ordinal));
        var shape = Stencil.Types().OfKind(TypeKinds.Class);
        shape = modifier switch
        {
            "sealed" => shape.MustNotBeSealed(),
            "static" => shape.MustNotBeStatic(),
            "abstract" => shape.MustNotBeAbstract(),
            _ => shape.MustNotBePartial(),
        };

        var etched = shape.Select<Collected>(ctx => new Collected(ctx.FileName));
        (await ApplyFirstFix(etched, Doc + declaration)).ShouldBe(Doc + expected);
    }

    [Theory]
    [InlineData("class Widget { }", "public class Widget { }")]
    [InlineData("sealed internal class Widget { }", "public sealed class Widget { }")]
    [InlineData("[System.Obsolete]\nclass Widget { }", "[System.Obsolete]\npublic class Widget { }")]
    public async Task SetVisibility_keeps_doc_comment_above_the_declaration(string declaration, string expected)
    {
        const string Doc = "/// <summary>A widget.</summary>\n";
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustBePublic()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        (await ApplyFirstFix(shape, Doc + declaration)).ShouldBe(Doc + expected);
    }

    [Fact]
    public async Task AddAttribute_keeps_doc_comment_above_the_attribute()
    {
        const string Doc = "/// <summary>A widget.</summary>\n";
        var shape = Stencil.Types().OfKind(TypeKinds.Record)
            .Implementing("System.IDisposable")
            .Check(
                static (_, _, _) => false, "TEST001", "t", "m",
                fix: FixKind.AddAttribute,
                properties: static _ => ImmutableDictionary<string, string?>.Empty.Add("attribute", "System.ObsoleteAttribute"))
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var result = await ApplyFirstFix(shape, Doc + "record Widget : System.IDisposable { public void Dispose() { } }");
        result.ShouldStartWith(Doc + "[System.Obsolete]");
    }

    [Fact]
    public async Task RemoveAttribute_keeps_doc_comment()
    {
        const string Doc = "/// <summary>A widget.</summary>\n";
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustNotHaveAttribute("System.ObsoleteAttribute")
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        (await ApplyFirstFix(shape, Doc + "[System.Obsolete]\nclass Widget { }"))
            .ShouldBe(Doc + "class Widget { }");
    }

    private static async Task<string> ApplyFirstFix<TModel>(Shape<TModel> shape, string source)
        where TModel : IEquatable<TModel>
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("P", LanguageNames.CSharp)
            .WithMetadataReferences(AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
                .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location)));
        var document = project.AddDocument("T.cs", SourceText.From(source));
        project = document.Project;

        var compilation = await project.GetCompilationAsync().ConfigureAwait(false)
            ?? throw new InvalidOperationException("Compilation unavailable.");
        var analyzer = shape.ToAnalyzer();
        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzer));
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(CancellationToken.None)
            .ConfigureAwait(false);

        var first = diagnostics.OrderBy(d => d.Location.SourceSpan.Start).First();

        var fixProvider = shape.ToCodeFixes();
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            first,
            (action, _) => actions.Add(action),
            CancellationToken.None);
        await fixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);

        actions.Count.ShouldBeGreaterThan(0);

        var operations = await actions[0].GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        var applied = operations.OfType<ApplyChangesOperation>().First();
        var newDoc = applied.ChangedSolution.GetDocument(document.Id)!;
        var text = await newDoc.GetTextAsync().ConfigureAwait(false);
        return text.ToString();
    }
}
