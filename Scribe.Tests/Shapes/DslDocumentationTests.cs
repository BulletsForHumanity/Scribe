using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Testing;
using Shouldly;

namespace Scribe.Tests.Shapes;

/// <summary>Compiles all C# examples of <c>docs/dsl.md</c> as one library, and uses it.</summary>
public class DslDocumentationTests
{
    private static readonly Assembly s_library = DocumentLibrary.Compile("docs/dsl.md");

    private const string Contracts = """
        using System;
        using System.Threading.Tasks;
        using Shop;
        namespace Shop
        {
            public interface IWidget; public interface ICommand; public interface IQuery; public interface IEvent;
            public interface IAggregate; public interface IKey; public interface ITable;
            public abstract class Handler<T>;
            public class Store { public void Save() { } }
            public class TableAttribute<T>(string name) : Attribute;
            public class AppliesAttribute<T> : Attribute;
            public class AppliedByAttribute<T> : Attribute;
            public class RaisesAttribute<T> : Attribute;
            public class PolymorphicAttribute : Attribute;
            public interface IService;
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)] public class RegisterAttribute(Type type) : Attribute;
            public class GenerateConvertersAttribute : Attribute { public string Namespace { get; set; } = ""; }
            public static class Locator { public static Storage.Database Find() => new(); }
        }
        namespace Shop.Storage { public class Database { public void Save() { } } }

        """;

    [Theory]
    [InlineData("public {|SCRIBE005:class|} Gear : IWidget;")]
    [InlineData("{|SCRIBE011:{|SCRIBE005:class|}|} Gear : IWidget;")]
    [InlineData("public sealed class Gear : IWidget;")]
    public Task The_first_example_reports(string code) =>
        new TestProject(Contracts + code).AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("WidgetRulesAnalyzer"));

    [Fact]
    public async Task The_generated_fixes_repair_the_first_example() =>
        (await new TestProject("namespace Shop; public interface IWidget; public class Gear : IWidget;")
            .FixAsync(Create<CodeFixProvider>("WidgetRulesFixes"), Create<DiagnosticAnalyzer>("WidgetRulesAnalyzer")))
        .Source.ShouldEndWith("public sealed class Gear : IWidget;");

    [Fact]
    public Task Code_that_follows_the_rules_is_clean() =>
        new TestProject(Contracts + """
            sealed class AddCommand : ICommand
            {
                class AddHandler : Handler<AddCommand> { public Task HandleAsync() { new Store().Save(); return Task.CompletedTask; } }
            }
            [AppliedBy<Order>] sealed record Added(int Count) : IEvent;
            class Order : IAggregate { [Applies<Added>] void Apply(Added added) { } }
            record struct OrderKey : IKey;
            class Key : IKey;
            [Table<Key>("orders")] class Orders : ITable;
            sealed class Find : IQuery;
            readonly struct Get : IQuery;
            """).AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("ShopRulesAnalyzer"));

    [Fact]
    public Task Every_example_rule_reports_what_the_page_says() =>
        new TestProject(Contracts + """
            {|SHOP1000:class|} {|SHOP1011:{|SHOP1001:Add|}|} : ICommand;
            sealed class TwoCommand : ICommand;
            class {|SHOP1012:Both|} : Handler<TwoCommand> { void {|SHOP1005:Handle|}() { } Task {|SHOP1005:HandleAsync|}() => Task.CompletedTask; }
            [{|SHOP1014:AppliedBy<Order>|}] sealed record Lost : IEvent { public int {|SHOP1002:Count|} { get; set; } }
            [{|SHOP1013:AppliedBy<string>|}] sealed record Wrong : IEvent;
            class {|SHOP1019:Order|} : IAggregate;
            namespace Shop.Domain { class Basket { Storage.{|SHOP1027:Database|}? _a; void M() => Locator.Find().{|SHOP1027:Save|}(); } }
            class Elsewhere { [Applies<Lost>] {|SHOP1007:int|} {|SHOP1006:Apply|}() { new Store().{|SHOP1015:Save|}(); return 1; } }
            sealed record Paid : IEvent;
            [Raises<Paid>] sealed class PayCommand : ICommand
            {
                class PayHandler : Handler<PayCommand> { Task HandleAsync() { if (DateTime.MaxValue.Year > 1) { new {|SHOP1020:Paid|}(); } return Task.CompletedTask; } }
            }
            {|SHOP1003:class|} Find : IQuery;
            struct {|SHOP1004:Get|} : IQuery;
            [Table<{|SHOP1008:string|}>({|SHOP1009:""|})] class Orders : ITable;
            class {|SHOP1010:Plain|} : ITable;
            class Careless
            {
                DateTime Now => DateTime.{|SHOP1016:Now|};
                void Fail() => throw {|SHOP1017:new Exception()|};
                Action Lost => {|SHOP1018:async () =>|} await Task.Yield();
                System.Collections.{|SHOP1021:ArrayList|} Old = [];
                {|SHOP1022:Task<Task>|} Nested(Task<int> fine) => null!;
            }
            [Polymorphic] abstract class Shape;
            {|SHOP1023:class|} Circle : Shape;
            class Once : IService; class Twice : IService; class {|SHOP1026:Never|} : IService;
            """)
            .WithFile("Settings.cs", """
                [assembly: Shop.GenerateConverters(Namespace = {|SHOP1024:"Shop Json"|})]
                [assembly: Shop.Register(typeof(Once)), Shop.Register(typeof(Twice)), {|SHOP1025:Shop.Register(typeof(Twice))|}]
                """)
            .AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("ShopRulesAnalyzer"));

    [Theory]
    [InlineData("SubtypeGenerator", "Shape.Subtypes.g.cs", "// Circle, Square", "IFast.Subtypes.g.cs", "// Square")]
    [InlineData("ConverterGenerator", "Converters.g.cs", "// Shop.Json: global::Id")]
    public void The_generators_write_what_the_page_says(string generator, params string[] files)
    {
        var project = new TestProject(Contracts + """
            [Polymorphic] abstract class Shape; [Polymorphic] interface IFast;
            class Circle : Shape; class Square : Shape, IFast; struct Id : IKey;
            """).WithFile("Settings.cs", """[assembly: Shop.GenerateConverters(Namespace = "Shop.Json")]""");

        project.Generate(Create<IIncrementalGenerator>(generator)).AssertCompiles().Files
            .OrderBy(static file => file.Key).SelectMany(static file => new[] { file.Key, file.Value })
            .ShouldBe(files.Chunk(2).OrderBy(static file => file[0]).SelectMany(static file => file));
        project.AssertCached(Create<IIncrementalGenerator>(generator));
        project.AssertCachedWhenMoved(Create<IIncrementalGenerator>(generator));
    }

    [Fact]
    public void The_route_example_lists_every_route()
    {
        const string code = """
            namespace Shop { class Router { public Router Map(string path, System.Action handler) => this; } }
            class Setup { void Add(Shop.Router to) => to.Map("/a", null!).Map("/b", null!).Map("/a", null!); }
            """;

        new TestProject(code).Generate(Create<IIncrementalGenerator>("RouteGenerator"))
            .Result.GeneratedTrees.ShouldHaveSingleItem().ToString().ShouldSatisfyAllConditions(
                static text => text.ShouldContain("/a"), static text => text.Length.ShouldBe("// /a, /b".Length));
    }

    [Theory]
    [InlineData("EventGenerator", "Fine.g.cs", "Open.g.cs")]
    [InlineData("StrictEventGenerator", "Fine.strict.g.cs")]
    public void The_generators_differ_in_what_they_do_with_a_broken_rule(string generator, params string[] files)
    {
        var project = new TestProject(Contracts + "sealed record Fine : IEvent; record Open : IEvent;");

        project.Generate(Create<IIncrementalGenerator>(generator)).AssertCompiles().Files.Keys.Order().ShouldBe(files);
        project.AssertCached(Create<IIncrementalGenerator>(generator));
        project.AssertCachedWhenMoved(Create<IIncrementalGenerator>(generator));
    }

    private static T Create<T>(string name) => (T)Activator.CreateInstance(s_library.GetType(name)!)!;
}
