using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Testing;
using Shouldly;

namespace Scribe.Tests.Shapes;

/// <summary>Rules that read code share their work, which must not change what each of them finds.</summary>
public sealed class SharedWorkTests
{
    private const string Library = "namespace Shop; class Store { public void Save() { } public static Store Open() => new(); } class Page { } class Box<T> { public void Send() { } }";

    private static readonly TypeShape s_fails =
        Stencil.Types().Matching(static type => type.Name == "Store" ? throw new InvalidOperationException("mine") : false);

    private static readonly TypeShape s_page = Stencil.Types().Named("^Page$");

    public static TheoryData<string, RuleSource[], int> Failing => new()
    {
        {
            "namespace App; class C { Shop.Store? A; Shop.Page? B; } class D { Shop.Page? C; }",
            [App.MustNotUse(s_fails, "T1"), App.MustNotUse(s_page, "T2")],
            2
        },
        {
            "namespace App; class Store { Shop.Page? A; }",
            [s_fails.MustNotUse(s_page, "T1"), App.MustNotUse(s_page, "T2")],
            1
        },
        {
            "namespace App; class C { void M() { new Shop.Store().Save(); } void N() { Shop.Store.Open(); } }",
            [
                Stencil.Calls().Named("^Save$").Matching(static _ => throw new InvalidOperationException("mine")).MustNotExist("T1"),
                Stencil.Calls().On("Shop.Store").MustNotExist("T2"),
            ],
            2
        },
        {
            "namespace App; class C { Shop.Store? A; }",
            [Stencil.TypeUses().Of(s_fails).MustNotExist("T1"), Stencil.TypeUses().Of("Shop.Store").Inside(App).MustNotExist("T2"), Stencil.TypeUses().Of(Stencil.Types().Named("^Store$")).Inside(App).MustNotExist("T2")],
            2
        },
    };

    private static TypeShape App => Stencil.Types().InNamespace("^App$");

    [Theory]
    [MemberData(nameof(Failing))]
    public async Task A_filter_that_throws_stops_only_its_own_rule(string code, RuleSource[] rules, int expected)
    {
        var compilation = new TestProject(code).WithFile("Library.cs", Library).ToCompilation();

        var reported = await compilation.WithAnalyzers([new ShapeAnalyzer(rules)]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        reported.Count(static diagnostic => diagnostic.Id == "T2").ShouldBe(expected);
        reported.ShouldContain(static diagnostic => diagnostic.Id == "AD0001");
    }

    [Theory]
    [InlineData("new Shop.Box<string>().Send(); new Shop.Box<string?>().{|T1:Send|}();")]
    [InlineData("new Shop.Box<string?>().{|T1:Send|}(); new Shop.Box<string>().Send();")]
    public Task A_filter_can_look_at_nullability(string code) =>
        new TestProject("class C { void M() { " + code + " } }")
            .WithFile("Library.cs", Library)
            .AssertDiagnosticsAsync(Stencil.Calls()
                .On(Stencil.Types().Matching(static type => type.TypeArguments.Any(static argument => argument.NullableAnnotation == NullableAnnotation.Annotated)))
                .MustNotExist("T1")
                .ToAnalyzer());
}
