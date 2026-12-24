using Scribe.Shapes;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Rules that depend on what a symbol contains, or on who refers to it.</summary>
public class ConditionsTests
{
    private static readonly MethodShape s_open = Stencil.Methods().Named("^Open$");
    private static readonly MethodShape s_close = Stencil.Methods().Named("^Close$");

    private static readonly TypeShape s_tool = Stencil.Types().Named("^Tool");

    private static readonly Relation s_uses = Stencil.Types().Named("^User")
        .Through(Stencil.Properties())
        .RelatedTo(s_tool, via => via.Type());

    [Fact]
    public Task A_rule_can_depend_on_what_a_type_has() =>
        Check(
            Stencil.Types().When(type => type.Having(s_open), then => then.MustHaveExactly(1, "T1", s_close)),
            "class {|T1:A|} { void Open() { } } class B { void Open() { } void Close() { } } class C { }");

    [Fact]
    public Task Otherwise_covers_the_rest() =>
        Check(
            Stencil.Types().When(
                type => type.Having(s_open),
                then => then.MustBeSealed("T1"),
                otherwise => otherwise.MustBeAbstract("T2")),
            "{|T1:class|} A { void Open() { } } {|T2:class|} B { } abstract class C { }");

    [Fact]
    public Task A_rule_can_depend_on_who_refers_to_the_type() =>
        Check(
            s_tool.When(tool => tool.Having(s_uses), then => then.MustBeSealed("T1")),
            "{|T1:class|} ToolA { } class ToolB { } class User { ToolA A { get; } }");

    [Fact]
    public Task Members_have_conditions_too() =>
        Check(
            Stencil.Methods().When(method => method.Static(), then => then.MustBeNamed("^Create", "T1")),
            "class A { static void {|T1:Make|}() { } static void CreateIt() { } void Run() { } }");

    [Fact]
    public Task Conditions_nest() =>
        Check(
            Stencil.Types().When(
                type => type.Having(s_open),
                then => then.When(type => type.Having(s_close), both => both.MustBeSealed("T1"))),
            "{|T1:class|} A { void Open() { } void Close() { } } class B { void Open() { } } class C { void Close() { } }");

    [Fact]
    public Task Having_is_a_marker() =>
        Check(
            Stencil.Types().Having(s_open, s_close).MustBeSealed("T1"),
            "{|T1:class|} A { void Open() { } void Close() { } } class B { void Open() { } }");

    [Fact]
    public void Markers_and_rules_have_their_places()
    {
        Should.Throw<ArgumentException>(() =>
            Stencil.Types().When(type => type.MustBeSealed(), then => then.MustBePartial()));
        Should.Throw<ArgumentException>(() =>
            Stencil.Types().When(type => type.Concrete(), then => then.Concrete().MustBePartial()));
    }

    private static Task Check(RuleSource rules, string source) =>
        new TestProject(source).AssertDiagnosticsAsync(rules.ToAnalyzer());
}
