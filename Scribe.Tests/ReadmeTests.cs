using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests;

/// <summary>Compiles the examples at the top of <c>README.md</c> as one library, and uses each of them.</summary>
public class ReadmeTests
{
    private static readonly Assembly s_library = DocumentLibrary.Compile("README.md", "What You Can Do with It");

    private const string Contracts = """
        using System; using Shop;
        namespace Shop
        {
            public class IdAttribute : Attribute; public interface IClock; public interface IRequest; public interface IHandler<T>;
            public static class Locator { public static Infrastructure.Database Find() => new(); }
        }
        namespace Shop.Infrastructure { public class Database { public void Save() { } } }

        """;

    [Fact]
    public async Task The_architecture_rules_report_what_the_page_says()
    {
        var project = new TestProject(Contracts + """
            namespace Shop.Domain { class Order { void Pay() => Locator.Find().Save(); object Paid = DateTime.UtcNow; } }
            namespace Shop.Time { class Clock : IClock { object Now => DateTime.UtcNow; } }
            """);

        (await project.AnalyzeAsync(Create<DiagnosticAnalyzer>("ArchitectureRulesAnalyzer")))
            .Select(static found => $"error {found.Id}: {found.GetMessage(CultureInfo.InvariantCulture)}")
            .ShouldBe(
                ["error SHOP001: Domain type 'Order' must not use 'Database.Save'", "error SHOP002: Use IClock instead of 'DateTime.UtcNow'"],
                ignoreOrder: true);
    }

    [Fact]
    public Task A_request_needs_a_handler() =>
        new TestProject(Contracts + "class {|SHOP011:Lost|} : IRequest; class Pay : IRequest; {|SHOP010:class|} PayHandler : IHandler<Pay>;")
            .AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("RequestRulesAnalyzer"));

    [Fact]
    public async Task The_editor_can_create_the_handler()
    {
        var rules = Create<DiagnosticAnalyzer>("RequestRulesAnalyzer");

        var changed = await new TestProject(Contracts + "class Lost : IRequest;").FixAsync(Create<CodeFixProvider>("RequestRulesFixes"), rules);

        await changed.AssertDiagnosticsAsync(rules);
    }

    [Fact]
    public void The_generator_writes_the_id() =>
        new TestProject(Contracts + "[Id] public readonly partial record struct OrderId(Guid Value) { static bool Smaller(OrderId a) => a < Parse(\"\", null); }")
            .Generate(Create<IIncrementalGenerator>("IdGenerator")).AssertCompiles();

    private static T Create<T>(string name) => (T)Activator.CreateInstance(s_library.GetType(name)!)!;
}
