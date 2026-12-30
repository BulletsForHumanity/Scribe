using Scribe.Testing;
using Shouldly;

namespace Scribe.Tests.Shapes;

/// <summary><c>MustNotUse</c>, which forbids one group of types to depend on another.</summary>
public sealed class MustNotUseTests
{
    private const string Contracts = """
        using System; using System.Collections.Generic;
        using Shop; using Shop.Storage;
        namespace Shop.Storage
        {
            public class Store
            {
                public int Count { get; set; } public int Field; public event Action? Changed; public Action<int> Done = _ => { }; public int this[int i] => i;
                public void Save() { } public static Store Open() => new();
            }
            public class Orders : List<int>;
            public struct Row { public int Id; }
            public enum Mode { Read }
            public class Page<T>;
            public class TableAttribute : Attribute { public string Name { get; set; } = ""; }
            public static class Texts { public static void Persist(this string text) { } }
        }
        namespace Shop
        {
            public interface IStore;
            public class Special : Store { public int Own; }
            public static class Locator
            {
                public static Store Find() => new(); public static Orders All() => new(); public static Mode? Mode => null; public static Row Row;
                public static void Take(Store store) { }
            }
            public static class Dumps { public static void Dump(this Store store) { } }
        }

        """;

    private static readonly TypeShape s_storage = Stencil.Types().InNamespace(@"^Shop\.Storage$");
    private static readonly TypeShape s_domain = Stencil.Types().InNamespace(@"^Shop\.Domain(\.|$)");

    [Theory]
    // By name
    [InlineData("class C : {|T1:Store|};")]
    [InlineData("[{|T1:Table|}(Name = \"x\")] class C;")]
    [InlineData("record C({|T1:Store|} Store);")]
    [InlineData("delegate {|T1:Store|} C();")]
    [InlineData("class C { List<{|T1:Store|}>? _a; {|T1:Page<int>|}? _b; Storage.{|T1:Row|} _c; }")]
    [InlineData("class C { void M() { void Local({|T1:Store|} store) { } } }")]
    [InlineData("class C { object A => typeof({|T1:Store|}); string B => nameof({|T1:Store|}.Save); }")]
    // The type and its member count once
    [InlineData("class C { object A => {|T1:Store|}.Open(); object B => {|T1:Mode|}.Read; object D => Storage.{|T1:Store|}.Open(); }")]
    [InlineData("class C { object A => new {|T1:Store|} { Count = 1 }; bool B(object o) => o is {|T1:Store|} { Count: 1 }; }")]
    // By member, where nothing names the type
    [InlineData("class C { void M() { var store = Locator.Find(); store.{|T1:Save|}(); } }")]
    [InlineData("class C { object A => Locator.Find().{|T1:Count|}; object B => Locator.Find().{|T1:Field|}; object D => Locator.Row.{|T1:Id|}; }")]
    [InlineData("class C { void M() { Locator.Find().{|T1:Count|}++; Locator.Find().{|T1:Changed|} += null; Action a = Locator.Find().{|T1:Save|}; } }")]
    [InlineData("class C { object? A => Locator.Find()?.{|T1:Count|}; object? B => Locator.Mode?.{|T1:ToString|}(); }")]
    [InlineData("class C { object A => Locator.Find(){|T1:[1]|}; object? B => Locator.Find()?{|T1:[1]|}; }")]
    [InlineData("class C { bool A => Locator.Find() is { {|T1:Count|}: 1 }; }")]
    [InlineData("class C { void M() => Locator.Take({|T1:new|}()); }")]
    [InlineData("class C { void M() => \"\".{|T1:Persist|}(); }")]
    [InlineData("class C { void M() => Locator.Find().{|T1:Dump|}(); }")]
    [InlineData("class C { void M() => Locator.All().{|T1:Add|}(1); }")]
    [InlineData("class C { object A => new Special { {|T1:Count|} = 1, Own = 2 }; void M(Special s) => s.{|T1:Save|}(); }")]
    // A delegate that belongs to it is called
    [InlineData("class C { void M() { Locator.Find().{|T1:Done|}(1); Locator.Find()?.{|T1:Done|}.Invoke(1); } }")]
    // Doesn't use it
    [InlineData("class C { object A => Locator.Find(); IStore? _b; int Store; int M() => this.Store; }")]
    [InlineData("/// <see cref=\"Store\"/>\nclass C;")]
    public Task Every_use_is_reported_once(string code) =>
        Check(s_domain.MustNotUse(s_storage, "T1"), "namespace Shop.Domain { " + code + "\n}");

    [Fact]
    public Task Other_types_may_use_it() =>
        Check(s_domain.MustNotUse(s_storage, "T1"), "namespace Shop.Tools { class C { Store? _a; } } namespace Shop.DomainTools { class C : Store; }");

    [Fact]
    public Task Code_of_a_nested_type_is_reported_once() =>
        Check(
            new ShapeSet(
                s_domain.MustNotUse(s_storage, "T1"),
                Stencil.Types().Implementing("Shop.IStore").MustNotUse(s_storage.OfKind(TypeKinds.Enum), "T2")),
            """
            namespace Shop.Domain { class C { {|T1:Store|}? _a; class D { {|T1:Store|}? _b; class E { {|T1:Store|}? _c; } } } }
            namespace Shop.Tools { class C : IStore { class D { {|T2:Mode|} _a; } class E : IStore { {|T2:Mode|} _b; } } }
            """);

    [Fact]
    public Task Rules_for_different_types_share_a_file() =>
        Check(
            new ShapeSet(
                s_domain.MustNotUse(s_storage.OfKind(TypeKinds.Class), "T1"),
                s_domain.Named("^[CE]$").MustNotUse(s_storage.OfKind(TypeKinds.Enum), "T2"),
                Stencil.Types().Named("^D$").MustNotUse(s_storage.OfKind(TypeKinds.Struct), "T3")),
            """
            namespace Shop.Domain { class C { {|T1:Store|}? _a; {|T2:Mode|} _b; Row _c; class D { {|T1:Store|}? _a; {|T2:Mode|} _b; {|T3:Row|} _c; } } }
            namespace Shop.Tools { class C { Store? _a; class D { Store? _a; Mode _b; {|T3:Row|} _c; class E { {|T3:Row|} _a; } } } class E { Row _a; } }
            """);

    [Fact]
    public Task Top_level_statements_belong_to_Program() =>
        new TestProject("Shop.Storage.{|T1:Store|}.Open(); void Local() { Shop.Locator.Find().{|T1:Save|}(); }\nclass Other { Shop.Storage.{|T1:Store|}? _a; }\n")
            .WithFile("Contracts.cs", Contracts)
            .AllowingCompilerErrors() // The test compiles a library, which has no top-level statements.
            .AssertDiagnosticsAsync(Stencil.Types().Named("^(Program|Other)$").MustNotUse(s_storage, "T1").ToAnalyzer());

    [Fact]
    public async Task Each_type_is_asked_about_once()
    {
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var storage = s_storage.Matching(type => { asked.Enqueue(type.Name); return true; });

        await Check(s_domain.MustNotUse(storage, "T1"), "namespace Shop.Domain { class C { {|T1:Store|}? _a, _b; {|T1:Store|}? _c; class D { {|T1:Store|}? _d; } } }");

        asked.ShouldBe(["Store"]);
    }

    [Fact]
    public Task A_type_may_use_itself() =>
        Check(
            s_domain.MustNotUse(s_domain, "T1"),
            "namespace Shop.Domain { class C { C? _a; D? _b; int M() => _b!.Count; class D { public int Count; C? _c; } } class E { {|T1:C|}? _a; } }");

    [Fact]
    public Task A_partial_type_is_read_everywhere_except_in_generated_files() =>
        new TestProject(Contracts + "namespace Shop.Domain { partial class C { {|T1:Store|}? _a; } }")
            .WithFile("Other.cs", "namespace Shop.Domain; partial class C { Shop.Storage.{|T1:Store|}? _b; }")
            .WithFile("C.g.cs", "namespace Shop.Domain; partial class C { Shop.Storage.Store? _c; }")
            .AssertDiagnosticsAsync(s_domain.MustNotUse(s_storage, "T1").ToAnalyzer());

    [Fact]
    public Task Shapes_with_the_same_rule_report_it_once()
    {
        var domain = s_domain.CalledA("domain type").MustNotUse(s_storage, "T1");
        return Check(new ShapeSet(domain, domain.Concrete().MustBeSealed("T2")), "namespace Shop.Domain { {|T2:class|} C { {|T1:Store|}? _a; } }");
    }

    [Fact]
    public Task It_works_as_a_condition() =>
        Check(
            s_domain.When(static it => it.Named("Order$"), then => then.MustNotUse(s_storage, "T1"), otherwise => otherwise.ShouldNotUse(s_storage, "T2")),
            "namespace Shop.Domain { class Order { {|T1:Store|}? _a; } class Other { {|T2:Store|}? _a; } }");

    [Fact]
    public Task A_pragma_allows_one_place() =>
        Check(s_domain.MustNotUse(s_storage, "T1"), """
            namespace Shop.Domain { class C { {|T1:Store|}? _a;
            #pragma warning disable T1
            Store? _b;
            #pragma warning restore T1
            } }
            """);

    [Fact]
    public async Task Messages_name_both_sides()
    {
        var project = new TestProject(Contracts + "namespace Shop.Domain { class Order { Store? _a; void M() => Locator.Find().Save(); } }");

        (await Messages(s_domain.MustNotUse(s_storage))).ShouldBe(["SCRIBE411 Type 'Order' must not use 'Store'", "SCRIBE411 Type 'Order' must not use 'Store.Save'"]);
        (await Messages(s_domain.CalledA("domain type").ShouldNotUse(s_storage)))[0].ShouldBe("SCRIBE411 Domain type 'Order' should not use 'Store'");
        (await Messages(s_domain.MustNotUse(s_storage, "T1", "{0} is pure, so leave out {1}")))[0].ShouldBe("T1 Order is pure, so leave out Store");

        async Task<string[]> Messages(TypeShape shape) =>
            [.. (await project.AnalyzeAsync(shape.ToAnalyzer())).Select(static found => found.Id + " " + found.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
    }

    [Fact]
    public async Task A_misspelled_type_is_named_when_a_diagnostic_is_missing()
    {
        var rule = s_domain.MustNotUse(Stencil.Types().Implementing("Shop.IStor"), "T1");

        (await Should.ThrowAsync<TestFailedException>(() => Check(rule, "namespace Shop.Domain { class C { {|T1:Store|}? _a; } }")))
            .Message.ShouldContain("Shop.IStor");
    }

    private static Task Check(RuleSource rules, string code) => new TestProject(Contracts + code).AssertDiagnosticsAsync(rules.ToAnalyzer());
}
