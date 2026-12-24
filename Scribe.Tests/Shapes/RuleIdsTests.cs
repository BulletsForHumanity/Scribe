using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Cache;
using Scribe.Shapes;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>What users of a library built with Scribe read.</summary>
public class RuleIdsTests
{
    [Fact]
    public void An_assembly_numbers_the_built_in_rules_only()
    {
        const string rules = """
            public static class Rules
            {
                static readonly TypeShape s_type = Stencil.Types();
                public static readonly ShapeSet All = new(
                    s_type.MustBeSealed(),
                    s_type.MustBePartial("OWN1"),
                    s_type.MustImplement("Shop.IThing"),
                    s_type.MustHaveExactly(1, Stencil.Constructors()),
                    s_type.RelatedTo(s_type, via => via.BaseType("Shop.Base`1").TypeArgument(0)).TargetMustMatch(),
                    Stencil.Methods().MustBeStatic(),
                    Stencil.Calls().MustNotExist(),
                    Stencil.OneOf(s_type.MustBeSealed(), s_type.MustBeAbstract()));
            }
            """;

        Ids("""[assembly: Scribe.RuleIds("SHOP000")] """ + rules).ShouldAllBe(static id => id.StartsWith("SHOP") && id.Length == 7 || id == "OWN1");
        Ids("""[assembly: Scribe.RuleIds("SHOP0000")] """ + rules).ShouldContain("SHOP0005");
        Ids("""[assembly: Scribe.RuleIds("X2_9000")] """ + rules).ShouldContain("X2_9005");
        foreach (var wrong in new[] { "SHOP", "SHOP00", "9000", "SHOP900", "SHOP9500", "SH-000" })
        {
            Should.Throw<Exception>(() => Ids($"[assembly: Scribe.RuleIds(\"{wrong}\")] " + rules))
                .GetBaseException().Message.ShouldContain($"The first rule ID '{wrong}'");
        }

        Ids(rules).ShouldAllBe(static id => id.StartsWith("SCRIBE") || id == "OWN1");

        static List<string> Ids(string source)
        {
            using var image = new MemoryStream();
            var result = new TestProject("using Scribe.Shapes; " + source).WithReference(typeof(Stencil)).WithReference(typeof(Compilation))
                .WithReference(typeof(CSharpCompilation)).ToCompilation().Emit(image);
            result.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
            var rules = (RuleSource)Assembly.Load(image.ToArray()).GetType("Rules")!.GetField("All")!.GetValue(null)!;
            var ids = rules.ToAnalyzer().SupportedDiagnostics.Select(static descriptor => descriptor.Id).ToList();
            ids.Count.ShouldBeGreaterThan(8);
            ids.ShouldContain("OWN1");
            return ids;
        }
    }

    [Fact]
    public async Task The_text_follows_the_severity()
    {
        var type = Stencil.Types();

        (await Text(type.MustBeSealed())).ShouldBe("Type 'C' must be declared 'sealed'");
        (await Text(type.ShouldBeSealed())).ShouldBe("Type 'C' should be declared 'sealed'");
        (await Text(type.CouldBeSealed())).ShouldBe("Type 'C' could be declared 'sealed'");
        (await Text(type.CouldHaveExactly(1, Stencil.Methods()))).ShouldBe("'C' could have exactly one method, but has none");
        (await Text(type.ShouldBeSealed(new DiagnosticSpec(Message: "It must!")))).ShouldBe("It must!");

        static async Task<string> Text(RuleSource rules) =>
            (await new TestProject("class C { }").AnalyzeAsync(rules.ToAnalyzer()))
            .ShouldHaveSingleItem().GetMessage(CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Only_errors_count_as_errors()
    {
        var violation = new Scribe.Cache.DiagnosticInfo("X", DiagnosticSeverity.Warning, default, null);

        Of(violation).HasErrors.ShouldBeFalse();
        Of(violation with { Severity = DiagnosticSeverity.Error }).HasErrors.ShouldBeTrue();

        static ShapedSymbol<string> Of(Scribe.Cache.DiagnosticInfo info) =>
            new("C", "C", null, EquatableArray.Create(info));
    }
}
