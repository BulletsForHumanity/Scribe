using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Testing;
using Xunit;

namespace Scribe.Tests;

/// <summary>Compiles and runs the examples of the skill that ships in the package.</summary>
public class SkillTests
{
    private static readonly Assembly s_library = DocumentLibrary.Compile("Scribe/skills/scribe/SKILL.md");

    private const string Contracts = "using Shop; namespace Shop { public interface IOrder; public interface ICommand; public class Handler<T>; }\n";

    [Fact]
    public async Task The_rules_report_and_the_generator_writes()
    {
        await new TestProject(Contracts + "partial {|SHOP001:class|} Big : IOrder; sealed {|SHOP002:class|} Small : IOrder { void Log() => System.Console.{|SHOP003:WriteLine|}(); }")
            .AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("OrderRulesAnalyzer"));
        await new TestProject(Contracts + "class {|SHOP011:Lost|} : ICommand; class Pay : ICommand; class {|SHOP010:PayHandler|} : Handler<Pay>;")
            .AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>("CommandRulesAnalyzer"));

        var project = new TestProject(Contracts + "sealed partial class Big : IOrder { string Name = BigFactory.Name(); }");
        project.Generate(Create<IIncrementalGenerator>("OrderGenerator")).AssertCompiles();
        project.AssertCached(Create<IIncrementalGenerator>("OrderGenerator"));
    }

    private static T Create<T>(string name) => (T)Activator.CreateInstance(s_library.GetType(name)!)!;
}
