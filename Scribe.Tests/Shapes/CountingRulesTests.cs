using System.Globalization;
using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Rules about how many of something a type or a method contains.</summary>
public class CountingRulesTests
{
    [Fact]
    public async Task A_name_reaches_the_messages_of_all_rules()
    {
        var widget = Stencil.Types().Implementing("IWidget");
        var rules = widget.MustBeSealed().CalledA("widget").MustBePartial("SHOP001", "Type it: {0}")
            .MustNotHave(Stencil.Methods().CalledA("handler").MustBeStatic());

        var found = await new Scribe.Testing.TestProject("interface IWidget; class A : IWidget;").AnalyzeAsync(rules.ToAnalyzer());

        found.Select(static diagnostic => diagnostic.GetMessage(null)).ShouldBe(
            ["Widget 'A' must be declared 'sealed'", "Type it: A"], ignoreOrder: true);
        var sealedWidget = widget.MustBeSealed();
        (await new Scribe.Testing.TestProject("interface IWidget; class A : IWidget;")
            .AnalyzeAsync(new ShapeAnalyzer(sealedWidget, sealedWidget.CalledA("widget")))).ShouldHaveSingleItem();
    }

    private static readonly MethodShape s_open = Stencil.Methods().Named("^Open");
    private static readonly MethodShape s_close = Stencil.Methods().Named("^Close");

    [Fact]
    public Task Too_few_is_reported_on_the_container_and_too_many_on_each_one() =>
        Check(
            Stencil.Types().MustHaveExactly(1, s_open, "T1"),
            """
            class {|T1:None|} { }
            class One { void Open() { } }
            class Two { void {|T1:Open|}() { } void {|T1:OpenAll|}() { } }
            """);

    [Fact]
    public Task Several_shapes_are_counted_together() =>
        Check(
            Stencil.Types().MustHaveAtLeast(2, s_open, s_close, "T1"),
            "class {|T1:A|} { void Open() { } } class B { void Open() { } void Close() { } }");

    [Fact]
    public Task A_symbol_that_matches_two_shapes_counts_once() =>
        Check(
            Stencil.Types().MustHaveAtLeast(2, s_open, Stencil.Methods(), "T1"),
            "class {|T1:A|} { void Open() { } }");

    [Fact]
    public Task At_most_allows_none() =>
        Check(
            Stencil.Types().MustHaveAtMost(1, s_open, "T1"),
            "class A { } class B { void {|T1:Open|}() { } void {|T1:Open2|}() { } }");

    [Fact]
    public Task Between_checks_both_ends() =>
        Check(
            Stencil.Types().OfKind(TypeKinds.Enum).MustHaveBetween(1, 2, Stencil.EnumMembers(), "T1"),
            "enum {|T1:A|} { } enum B { X, Y } enum C { {|T1:X|}, {|T1:Y|}, {|T1:Z|} }");

    [Fact]
    public Task Not_have_forbids() =>
        Check(
            Stencil.Constructors().MustNotHave(Stencil.Parameters().OfType("System.Random"), "T1"),
            "class A(System.Random {|T1:random|}, int count); class B { B(int a) { } }");

    [Fact]
    public Task Have_all_reports_each_missing_kind() =>
        Check(
            Stencil.Types().MustHaveAll(s_open, s_close, "T1"),
            """
            class {|T1:{|T1:Neither|}|} { }
            class {|T1:Half|} { void Open() { } }
            class Both { void Open() { } void Close() { } }
            """);

    [Fact]
    public Task Exactly_one_counts_every_alternative_together() =>
        Check(
            Stencil.Types().MustHaveExactly(1, s_open, s_close, "T1"),
            """
            class {|T1:Neither|} { }
            class Opens { void Open() { } }
            class Both { void {|T1:Open|}() { } void {|T1:Close|}() { } }
            """);

    [Fact]
    public Task Nested_types_and_type_parameters_count() =>
        Check(
            Stencil.Types().Named("^Outer")
                .MustHaveExactly(1, Stencil.Types().Named("^Handler$"), "T1")
                .MustNotHave(Stencil.TypeParameters(), "T2"),
            "class OuterA { class Handler { } } class {|T1:OuterB|}<{|T2:T|}> { class Other { } }");

    [Fact]
    public Task Inherited_members_count_when_asked_for() =>
        Check(
            Stencil.Types().Named("^Child$")
                .MustHaveExactly(1, s_open, "T1")
                .MustHaveExactly(1, s_open.IncludingInherited(), "T2"),
            "class Base { protected void Open() { } } class {|T1:Child|} : Base { }");

    [Theory]
    [InlineData("exactly", "'A' must have exactly one method named like '^Open', but has none")]
    [InlineData("atLeast", "'A' must have at least 2 methods named like '^Open' or methods named like '^Close', but has none")]
    [InlineData("named", "'A' must have at most one constructor, but has 2")]
    [InlineData("not", "'A' must not have a load method")]
    [InlineData("oneOf", "'A' must have exactly one method named like '^Open' or method named like '^Close', but has none")]
    public async Task Messages_say_what_was_expected(string rule, string expected)
    {
        var types = Stencil.Types();
        TypeShape shape = rule switch
        {
            "exactly" => types.MustHaveExactly(1, s_open),
            "atLeast" => types.MustHaveAtLeast(2, s_open, s_close),
            "named" => types.MustHaveAtMost(1, Stencil.Constructors()),
            "not" => types.MustNotHave(Stencil.Methods().Named("Load").CalledA("load method")),
            _ => types.MustHaveExactly(1, s_open, s_close),
        };
        var project = new TestProject("class A { A() { } A(int a) { } void Load() { } }");

        (await project.AnalyzeAsync(shape.ToAnalyzer()))[0]
            .GetMessage(CultureInfo.InvariantCulture).ShouldBe(expected);
    }

    [Fact]
    public void Severity_comes_from_the_name()
    {
        Severity(Stencil.Types().ShouldHaveAtLeast(1, s_open)).ShouldBe(DiagnosticSeverity.Warning);
        Severity(Stencil.Types().CouldHaveAtLeast(1, s_open)).ShouldBe(DiagnosticSeverity.Info);

        static DiagnosticSeverity Severity(Shape shape) =>
            shape.Definition.Descriptors.ShouldHaveSingleItem().DefaultSeverity;
    }

    [Fact]
    public void Impossible_rules_throw()
    {
        Should.Throw<ArgumentException>(() => Stencil.Fields().MustHaveExactly(1, s_open))
            .Message.ShouldStartWith("The shape is a field, which can't contain a method named like '^Open'.");
        Should.Throw<ArgumentException>(() => Stencil.Types().MustHaveExactly(1, Array.Empty<Shape>()));
        Should.Throw<ArgumentOutOfRangeException>(() => Stencil.Types().MustHaveBetween(2, 1, s_open));
    }

    private static Task Check(Shape shape, string source) =>
        new TestProject(source).AssertDiagnosticsAsync(shape.ToAnalyzer());
}
