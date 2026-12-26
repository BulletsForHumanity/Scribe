using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Scribe.Testing;
using Shouldly;

namespace Scribe.Tests.Shapes;

/// <summary>Rules about every place that names a type.</summary>
public sealed class TypeUseShapeTests
{
    private const string Contracts = """
        using System;
        using System.Collections.Generic;
        using Shop;
        namespace Shop
        {
            interface IEntity;
            class Order : Attribute, IEntity { public static int Count; public class Line; }
            class Special : IEntity;
            class TableAttribute : Attribute;
            class Page<T>;
            class Page<T, TKey>;
        }

        """;

    [Theory]
    [InlineData("class C : {|T1:Order|};")]
    [InlineData("class C { {|T1:Order|} _a; {|T1:Order|}? B { get; } {|T1:Order|}[] M({|T1:Order|} x) => []; event Action<{|T1:Order|}> E; }")]
    [InlineData("class C { Shop.{|T1:Order|} _a; global::Shop.{|T1:Order|} _b; {|T1:Order|}.Line _c; }")]
    [InlineData("class C { void M(object o) { {|T1:Order|} a = new {|T1:Order|}(); var b = ({|T1:Order|})o; _ = o is {|T1:Order|}; _ = o as {|T1:Order|}; } }")]
    [InlineData("class C { object A => typeof({|T1:Order|}); string B => nameof({|T1:Order|}); int D => {|T1:Order|}.Count; }")]
    [InlineData("class C { object M(object o) => o switch { {|T1:Order|} => 1, int and not 3 => 2, ({|T1:Order|} a, 1) => a, _ => new List<{|T1:Order|}>() }; }")]
    [InlineData("class C<T> where T : {|T1:Order|} { void M<U>() { void L({|T1:Order|} x) { } M<{|T1:Order|}>(); } }")]
    [InlineData("[{|T1:Order|}] class C;")]
    [InlineData("record C({|T1:Order|} Order);")]
    public Task A_type_can_be_named_anywhere(string code) => Check(Stencil.TypeUses().Of("Shop.Order").MustNotExist("T1"), code);

    [Theory]
    [InlineData("class C { void M(Special s) { var a = s; } }")]
    [InlineData("class C { int Order; int M() => this.Order + Order; void N(int Order) { N(Order: 1); } }")]
    [InlineData("class C { void Order() { Order(); this.Order(); } }")]
    [InlineData("/// <see cref=\"Order\"/>\nclass C;")]
    [InlineData("namespace Other.Order { class C; }")]
    [InlineData("namespace Other { class Order; class C { Order _a; } }")]
    public Task Other_things_with_the_name_do_not_count(string code) => Check(Stencil.TypeUses().Of("Shop.Order").MustNotExist("T1"), code);

    [Fact]
    public Task An_alias_counts_where_it_is_declared_and_used() =>
        new TestProject(Contracts + "class C { {|T1:Sale|} _a; Local _b; {|T1:Order|} _c; }")
            .WithFile("Global.cs", "global using Sale = Shop.{|T1:Order|};")
            .WithFile("Other.cs", "namespace Inner { using Local = Shop.{|T1:Order|}; class D { {|T1:Local|} _a; } } class Local;")
            .AssertDiagnosticsAsync(Stencil.TypeUses().Of("Shop.Order").MustNotExist("T1").ToAnalyzer());

    [Theory]
    [InlineData("System.String", "class C { {|T1:string|} _a; {|T1:String|} _b; int _c; }")]
    [InlineData("string", "class C { {|T1:string|} _a; {|T1:String|} _b; int _c; }")]
    [InlineData("System.IntPtr", "class C { {|T1:nint|} _a; {|T1:IntPtr|} _b; }")]
    [InlineData("Shop.TableAttribute", "[{|T1:Table|}] class C; [Shop.{|T1:TableAttribute|}] class D;")]
    [InlineData("Shop.Page`1", "class C { {|T1:Page<int>|} _a; Page<int, int> _b; object D => typeof({|T1:Page<>|}); }")]
    [InlineData("Shop.Order+Line", "class C { Order.{|T1:Line|} _a; }")]
    public Task Names_can_be_written_differently(string type, string code) => Check(Stencil.TypeUses().Of(type).MustNotExist("T1"), code);

    [Fact]
    public Task Several_types_and_shapes_can_be_named() =>
        Check(
            new ShapeSet(
                Stencil.TypeUses().Of("Shop.Special", "Shop.Page`2").MustNotExist("T1"),
                Stencil.TypeUses().Of(Stencil.Types().Implementing("Shop.IEntity")).MustNotExist("T2")),
            "class C { {|T1:{|T2:Special|}|} _a; {|T2:Order|} _b; {|T1:Page<int, {|T2:Order|}>|} _c; IEntity _d; }");

    [Fact]
    public Task The_place_can_be_a_type_or_a_member() =>
        Check(
            new ShapeSet(
                Stencil.TypeUses().Of("Shop.Order").MustBeInside(Stencil.Types().Named("^Allowed$"), "T1"),
                Stencil.TypeUses().Of("Shop.Special").Inside(Stencil.Methods().Named("^M$")).MustNotExist("T2"),
                Stencil.TypeUses().Of("Shop.Page`1").NotInside(Stencil.Types().Named("^Allowed$")).ShouldNotExist("T3")),
            """
            [Order] class Allowed : Order { Order _a; Page<int> _b; }
            [{|T1:Order|}] class C : {|T1:Order|}
            {
                Special _a; {|T3:Page<int>|} _b;
                {|T2:Special|} M({|T2:Special|} a) { {|T2:Special|} b = a; return b; }
                Special N(Special a) => a;
            }
            """);

    [Fact]
    public async Task Own_rules_get_the_type_and_the_syntax()
    {
        var rules = new ShapeSet(
            Stencil.TypeUses().Matching(static use => use.Type.Arity == 2)
                .Check(static (use, container) => container.Name == "Fine", "T1", "Title", "{0} in {1}"),
            Stencil.TypeUses().Of("Shop.Page`2").CheckEach(
                static use => use.Syntax is GenericNameSyntax name
                    ? name.TypeArgumentList.Arguments.Where((_, i) => use.Type.TypeArguments[i].SpecialType == SpecialType.System_Int32)
                    : [],
                "T2", "Title", "{0} has {1}",
                static (use, argument) => EquatableArray.Create(use.Type.Name, argument.ToString()),
                DiagnosticSeverity.Error,
                static argument => argument.GetLocation()));
        const string code = "class C { Page<string, long> Fine; {|T1:Page<string, {|T2:int|}>|} Other; {|T1:Page<{|T2:int|}, {|T2:int|}>|} More; }";

        await Check(rules, code);

        (await new TestProject(Contracts + code).AnalyzeAsync(rules.ToAnalyzer()))
            .Select(static found => found.GetMessage(CultureInfo.InvariantCulture)).Distinct()
            .ShouldBe(["Page in Other", "Page has int", "Page in More"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_finding_can_carry_data_for_a_code_fix()
    {
        var rule = Stencil.Creations().CheckEach(
            static creation => creation.Arguments, "T1", "Title", "{0}",
            static (creation, _) => EquatableArray.Create(creation.Type!.Name),
            customFixTag: "remove",
            properties: static (_, argument) => System.Collections.Immutable.ImmutableDictionary<string, string?>.Empty.Add("at", argument.Parameter!.Name));

        var found = (await new TestProject("class C { object M() => new System.Uri(\"a\"); }").AnalyzeAsync(rule.ToAnalyzer())).ShouldHaveSingleItem();

        found.Properties.ShouldBe(
            new Dictionary<string, string?> { ["fixKind"] = "Custom", ["customFixTag"] = "remove", ["at"] = "uriString" }, ignoreOrder: true);
    }

    [Fact]
    public Task The_built_in_message_names_the_type() =>
        Check(Stencil.TypeUses().Of("Shop.Order").MustNotExist(), "class C { {|SCRIBE401:Order|} _a; }");

    private static Task Check(RuleSource rules, string source) =>
        new TestProject(Contracts + source).AssertDiagnosticsAsync(rules.ToAnalyzer());
}
