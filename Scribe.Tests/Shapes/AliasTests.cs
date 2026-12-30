using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>A <c>using</c> alias must not hide a type, or anything else, from a rule.</summary>
public class AliasTests
{
    private const string Contracts = """
        namespace Shop
        {
            class Store { public void Save() { } public static Store Open() => new(); }
            struct Row { }
            interface IHandle<T> { }
            interface ICommand { }
            class ForAttribute<T> : System.Attribute { }
            class NeedsAttribute(System.Type type) : System.Attribute { public System.Type Type => type; }
            class Order : ICommand { }
            class Pair<TFirst, TSecond> { }
            class Outer<T> { public class Inner { } }
        }

        """;

    private static readonly TypeShape s_command = Stencil.Types().Implementing("Shop.ICommand");
    private static readonly TypeShape s_storage = Stencil.Types().Named("^(Store|Row)$").InNamespace("^Shop$");
    private static readonly TypeShape s_page = Stencil.Types().Named("^Page$");

    [Theory]
    [InlineData("Shop.Store")]
    [InlineData("System.Collections.Generic.List<Shop.Store>")]
    [InlineData("Shop.Pair<int, Shop.Pair<string, Shop.Store>>")]
    [InlineData("Shop.Store[]")]
    [InlineData("System.Collections.Generic.List<Shop.Store[]>[]")]
    [InlineData("(int Count, Shop.Store Store)")]
    [InlineData("Shop.Row?")]
    [InlineData("(int, (Shop.Row? Row, int))")]
    [InlineData("Shop.Outer<Shop.Store>.Inner")]
    [InlineData("Shop.Pair<Shop.Store, Shop.Store>")]
    public async Task MustNotUse_and_TypeUses_see_what_an_alias_stands_for(string target)
    {
        foreach (var place in new[] { "class Page { {|T1:Hidden|} _a; }", "class Page { object M({|T1:Hidden|} a) { return a; } }" })
        {
            await Check(s_page.MustNotUse(s_storage, "T1"), target, place);
            await Check(Stencil.TypeUses().Of(s_storage).Inside(s_page).MustNotExist("T1"), target, place);
            await Check(Stencil.TypeUses().Of("Shop.Store", "Shop.Row").Inside(s_page).MustNotExist("T1"), target, place);
        }
    }

    [Fact]
    public Task A_function_pointer_counts_too() =>
        new TestProject("using unsafe Hidden = delegate*<Shop.Row, void>;\n" + Contracts + "unsafe class Page { {|T1:Hidden|} _a; }")
            .AllowingCompilerErrors() // It takes a compiler option.
            .AssertDiagnosticsAsync(s_page.MustNotUse(s_storage, "T1").ToAnalyzer());

    [Fact]
    public Task A_type_in_a_message_is_the_one_that_is_forbidden() =>
        MessageIs(s_page.MustNotUse(s_storage), "Type 'Page' must not use 'Store'");

    [Fact]
    public Task An_alias_for_something_else_is_fine() =>
        Check(s_page.MustNotUse(s_storage, "T1"), "System.Collections.Generic.List<int[]>", "class Page { Hidden _a; int Hidden() => 1; }");

    [Fact]
    public async Task Filters_and_relations_look_through_aliases()
    {
        var handles = Stencil.Types().Named("^Page$").RelatedTo(
            s_command,
            via => via.Interface("Shop.IHandle`1").TypeArgument(0),
            via => via.Attribute("Shop.ForAttribute`1").TypeArgument(0),
            via => via.Attribute("Shop.NeedsAttribute").Argument(0));
        var wrong = handles.MustBeNamed(static target => target.Name + "Handler", "T1");

        await Check(wrong, "Shop.IHandle<Shop.Order>", "class {|T1:Page|} : Hidden { }");
        await Check(wrong, "Shop.ForAttribute<Shop.Order>", "[Hidden] class {|T1:Page|} { }");
        await Check(wrong, "Shop.Order", "[Shop.Needs(typeof(Hidden))] class {|T1:Page|} { }");
        await Check(Stencil.Types().Implementing("Shop.IHandle`1").MustBeSealed("T1"), "Shop.IHandle<Shop.Order>", "{|T1:class|} Page : Hidden { }");
        await Check(Stencil.Types().WithAttribute("Shop.NeedsAttribute").MustBeSealed("T1"), "Shop.NeedsAttribute", "[Hidden(typeof(int))] {|T1:class|} Page { }");
    }

    [Fact]
    public async Task Calls_and_creations_look_through_aliases()
    {
        await Check(
            Stencil.Calls().On("Shop.Store").Named("^Open$").MustNotExist("T1"),
            "Shop.Store",
            "class Page { object A => Hidden.{|T1:Open|}(); }");
        await Check(
            Stencil.Creations().Of("Shop.Store").Inside(s_page).MustNotExist("T1"),
            "Shop.Store",
            "class Page { object A => new {|T1:Hidden|}(); }");
    }

    private static async Task MessageIs(TypeShape rule, string message)
    {
        var found = await new TestProject("using Hidden = System.Collections.Generic.List<Shop.Store>;\n" + Contracts + "class Page { Hidden _a; }")
            .AnalyzeAsync(rule.ToAnalyzer());

        found.ShouldHaveSingleItem().GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe(message);
    }

    // In the same file and for the whole project.
    private static async Task Check(RuleSource rules, string target, string code)
    {
        await new TestProject("using Hidden = " + target + ";\n" + Contracts + code).AssertDiagnosticsAsync(rules.ToAnalyzer());
        await new TestProject(Contracts + code).WithFile("Global.cs", "global using Hidden = " + target + ";")
            .AssertDiagnosticsAsync(rules.ToAnalyzer());
    }
}
