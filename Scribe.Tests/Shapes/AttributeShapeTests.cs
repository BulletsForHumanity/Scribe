using System.Globalization;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Rules about how an attribute is used, shared between shapes.</summary>
public class AttributeShapeTests
{
    private const string Contracts = """
        using System;
        using Shop;
        namespace Shop
        {
            interface IKey { }
            class TableAttribute<T>(string name = "x", params Type[] parts) : Attribute
            { public string Schema { get; set; } public Type Owner { get; set; } public string Name => name; public Type[] Parts => parts; }
            struct Id : IKey { }
        }

        """;

    private static readonly TypeShape s_key = Stencil.Types().Implementing("Shop.IKey").CalledA("key");
    private static readonly AttributeShape s_table = Stencil.Attribute("Shop.TableAttribute`1");

    [Fact]
    public Task Type_arguments_have_to_match_a_shape() =>
        Check(
            s_table.TypeArgumentMustBe(0, s_key, "T1"),
            "[Table<Id>] class A { } [Table<{|T1:int|}>] class B { } [Table<{|T1:int[]|}>] class C { }");

    [Fact]
    public Task Typeof_arguments_have_to_match_a_shape() =>
        Check(
            s_table.ArgumentMustBe(1, s_key, "T1").ArgumentMustBe("Owner", s_key, "T2"),
            """
            [Table<int>("a", typeof(Id), {|T1:typeof(string)|})] class A { }
            [Table<int>(Owner = {|T2:typeof(A)|})] class B { }
            [Table<int>(Owner = typeof(Id))] class C { }
            """);

    [Fact]
    public Task Strings_can_be_checked() =>
        Check(
            s_table.ArgumentMustNotBeEmpty(0, "T1").ArgumentMustNotBeEmpty("Schema", "T2").ArgumentMustMatch(0, "^[a-z ]*$", "T3"),
            """
            [Table<int>] class Default { }
            [Table<int>({|T1:" "|})] class Blank { }
            [Table<int>(Schema = {|T2:null|})] class NoSchema { }
            [Table<int>(name: {|T3:"Big"|}, Schema = "s")] class Big { }
            """);

    [Fact]
    public Task Your_own_rule_gets_the_value() =>
        Check(
            s_table.CheckArgument<string>(0, name => name.Length < 3, "T1", "Short", "'{0}' is too long for [{1}]")
                .CheckArgument<string>("Schema", schema => schema != "x", "T2", "Schema", "'{0}'"),
            """[Table<int>({|T1:"long"|}, Schema = {|T2:"x"|})] class A { }""");

    [Fact]
    public Task Your_own_rule_can_name_the_enum() =>
        new TestProject("""
            using System;
            class OnAttribute(params DayOfWeek[] days) : Attribute { public DayOfWeek But { get; set; } public int Hour { get; set; } }
            [On(DayOfWeek.Monday, {|T1:DayOfWeek.Sunday|}, But = {|T2:DayOfWeek.Sunday|}, Hour = 0)] class A { }
            """).AssertDiagnosticsAsync(Stencil.Attribute("OnAttribute")
                .CheckArgument<DayOfWeek>(0, day => day != DayOfWeek.Sunday, "T1", "Day", "Not on {0}")
                .CheckArgument<DayOfWeek>("But", day => day != DayOfWeek.Sunday, "T2", "Day", "Not on {0}")
                .CheckArgument<DayOfWeek>("Hour", _ => false, "T3", "Day", "A number isn't a day")
                .ToAnalyzer());

    [Fact]
    public Task Without_a_shape_it_looks_at_everything() =>
        Check(
            s_table.TypeArgumentMustBe(0, s_key, "T1"),
            """
            [Table<{|T1:int|}>] class A
            {
                [Table<{|T1:int|}>] int _field;
                [Table<{|T1:int|}>] void M([Table<{|T1:int|}>] int p) { }
            }
            """);

    [Fact]
    public Task Shapes_share_it()
    {
        var table = s_table.TypeArgumentMustBe(0, s_key, "T1");
        return Check(
            new ShapeSet(
                Stencil.Types().OfKind(TypeKinds.Class).WithAttribute(table).MustBeSealed("T2"),
                Stencil.Types().OfKind(TypeKinds.Struct).MustHaveAttribute(table, "T3"),
                Stencil.Fields().WithAttribute(table)),
            """
            [Table<{|T1:int|}>] {|T2:class|} A { [Table<{|T1:long|}>] int _field; }
            [Table<{|T1:int|}>] struct S { }
            struct {|T3:None|} { }
            [Table<int>] interface INotCovered { }
            """,
            contracts: Contracts.Replace("struct Id : IKey", "[Table<Id>] struct Id : IKey", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Messages_name_the_attribute()
    {
        var project = new TestProject(Contracts + """[Table<int>("")] class A { }""");
        var rules = s_table.TypeArgumentMustBe(0, s_key).ArgumentMustNotBeEmpty(0);

        (await project.AnalyzeAsync(rules.ToAnalyzer()))
            .Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .ShouldBe(["'int' in [Table] must be a key", "The argument number 1 of [Table] must not be empty"], ignoreOrder: true);
    }

    private static Task Check(RuleSource rules, string source, string contracts = Contracts) =>
        new TestProject(contracts + source).AssertDiagnosticsAsync(rules.ToAnalyzer());
}
