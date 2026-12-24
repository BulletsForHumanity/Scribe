using System.Globalization;
using Scribe.Shapes;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Rules about calls and <c>new</c>.</summary>
public class UsageShapeTests
{
    private const string Contracts = """
        using System;
        using Shop;
        namespace Shop
        {
            interface IStore { void Append(object e); void Load(); }
            class Store : IStore { public void Append(object e) { } public void Load() { } }
            static class Extensions { public static void AppendAll(this IStore store) { } }
            interface ICommand { }
            interface IEvent { }
            abstract class Handler<T> { }
            [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] class RaisesAttribute<T> : Attribute { }
            class Added : IEvent { }
            class Gone : IEvent { }
        }

        """;

    private static readonly TypeShape s_command = Stencil.Types().Implementing("Shop.ICommand").CalledA("command");
    private static readonly TypeShape s_event = Stencil.Types().Implementing("Shop.IEvent").CalledA("event");
    private static readonly TypeShape s_handler = Stencil.Types().DerivedFrom("Shop.Handler`1").CalledA("handler");
    private static readonly CallShape s_append = Stencil.Calls().On("Shop.IStore").Named("^Append");

    [Fact]
    public Task Calls_can_be_forbidden() =>
        Check(
            s_append.MustNotExist("T1"),
            """
            class A
            {
                void M(IStore i, Store s)
                {
                    i.{|T1:Append|}(1); s.{|T1:Append|}(2); s?.{|T1:Append|}(3); i.{|T1:AppendAll|}();
                    i.Load(); Append(4); Action a = () => i.{|T1:Append|}(5);
                }
                void Append(int x) { }
            }
            """);

    [Fact]
    public Task Code_has_its_place() =>
        Check(
            s_append.MustBeInside(s_handler, "T1"),
            """
            class H : Handler<int> { void M(IStore s) => s.Append(1); class Inner { void M(IStore s) => s.Append(1); } }
            class A { void M(IStore s) => s.{|T1:Append|}(1); }
            """);

    [Fact]
    public Task Places_choose_what_to_look_at() =>
        Check(
            new ShapeSet(
                Stencil.Creations().Of(s_event).Inside(s_handler).MustNotExist("T1"),
                Stencil.Creations().Of(s_event).NotInside(s_handler, Stencil.Methods().Named("^Test")).MustNotExist("T2")),
            """
            class H : Handler<int> { object M() => new {|T1:Added|}(); }
            class A { Added _added = {|T2:new|}(); object M() => new {|T2:Gone|}(); object TestM() => new Gone(); object N() => new A(); }
            """);

    [Fact]
    public Task What_is_created_has_to_be_declared()
    {
        var handles = s_handler.RelatedTo(s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));
        var raises = s_command.RelatedTo(s_event, via => via.Attribute("Shop.RaisesAttribute`1").TypeArgument(0));

        return Check(
            Stencil.Creations().Of(s_event).MustBeDeclaredBy([handles, raises], "T1"),
            """
            [Raises<Added>] class Add : ICommand { }
            class AddHandler : Handler<Add> { object M() => new Added(); object N() => new {|T1:Gone|}(); }
            class Outside { object M() => new Gone(); }
            """);
    }

    [Fact]
    public Task A_method_shape_chooses_calls() =>
        Check(
            Stencil.Calls().Of(Stencil.Methods().Static().WithAttribute<ObsoleteAttribute>()).MustNotExist("T1"),
            "class A { [Obsolete] static void Old<T>() { } static void New() { } void M() { {|T1:Old<int>|}(); New(); } }");

    [Fact]
    public Task Your_own_rule_gets_the_operation() =>
        Check(
            Stencil.Calls().Matching(call => call.Arguments.Length == 1)
                .Check((call, member) => member.Name == "Fine", "T1", "Title", "{0} in {1}"),
            "class A { void One(int a) { } void Fine() => One(1); void Other() => {|T1:One|}(1); }");

    [Fact]
    public async Task Messages_say_what_and_where()
    {
        var project = new TestProject(Contracts + "class A { object M(IStore s) { s.Append(1); return new Added(); } }");
        var rules = new ShapeSet(
            s_append.MustBeInside(s_handler),
            Stencil.Creations().Of(s_event).ShouldNotExist());

        (await project.AnalyzeAsync(rules.ToAnalyzer()))
            .Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .ShouldBe(["'Append' must only be called in a handler", "'Added' should not be created here"], ignoreOrder: true);
    }

    [Fact]
    public void Relations_have_to_connect()
    {
        var handles = s_handler.RelatedTo(s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));

        Should.Throw<ArgumentException>(() => Stencil.Creations().MustBeDeclaredBy([handles, handles]));
        Should.Throw<ArgumentException>(() => Stencil.Creations().MustBeDeclaredBy([]));
    }

    private static Task Check(RuleSource rules, string source) =>
        new TestProject(Contracts + source).AssertDiagnosticsAsync(rules.ToAnalyzer());
}
