using Microsoft.CodeAnalysis;
using Scribe.Ink;
using Shouldly;
using Xunit;

namespace Scribe.Tests;

public class ReservedRuleIdAnalyzerTests
{
    [Theory]
    [InlineData("Stencil.Types().MustBeSealed(\"SHOP100\")")]
    [InlineData("Stencil.Types().MustBeSealed(new DiagnosticSpec(Id: \"SHOP999\"))")]
    [InlineData("Stencil.Types().MustHaveExactly(1, \"SHOP005\", Stencil.Methods())")]
    [InlineData("Stencil.Types().Check((_, _, _) => true, id: \"SHOP101\", title: \"\", message: \"\")")]
    public async Task Reports_an_ID_of_the_built_in_rules(string rule) =>
        (await IdsAsync(rule)).ShouldBe(["SCRIBE905"]);

    [Theory]
    [InlineData("Stencil.Types().MustBeSealed(\"SHOP1000\")")]
    [InlineData("Stencil.Types().MustBeSealed(\"WORD100\")")]
    [InlineData("Stencil.Types().MustBeNamed(\"SHOP100\")")]
    [InlineData("Stencil.Types().MustBeSealed()")]
    public async Task Accepts_other_IDs_and_other_text(string rule) => (await IdsAsync(rule)).ShouldBeEmpty();

    [Fact]
    public async Task The_built_in_rules_can_move_away()
    {
        (await IdsAsync("Stencil.Types().MustBeSealed(\"SHOP100\")", first: "SHOP9000")).ShouldBeEmpty();
        (await IdsAsync("Stencil.Types().MustBeSealed(\"SHOP8999\")", first: "SHOP9000")).ShouldBeEmpty();
        (await IdsAsync("Stencil.Types().MustBeSealed(\"SHOP2000\")", first: "SHOP1000")).ShouldBeEmpty();
        (await IdsAsync("Stencil.Types().MustBeSealed(\"SHOP9999\")", first: "SHOP9000")).ShouldBe(["SCRIBE905"]);
    }

    [Theory]
    [InlineData("SHOP9500")]
    [InlineData("9000")]
    [InlineData("shop")]
    [InlineData("SHOP 9000")]
    public async Task Reports_a_setting_that_the_rules_could_not_load_with(string first) =>
        (await IdsAsync("Stencil.Types().MustBeSealed()", first)).ShouldBe(["SCRIBE906"]);

    [Theory]
    [InlineData("shop 1")]
    [InlineData("1")]
    [InlineData("SHOP-1")]
    public async Task Reports_an_ID_that_the_compiler_refuses(string id) =>
        (await IdsAsync($"Stencil.Types().MustBeSealed(\"{id}\")")).ShouldBe(["SCRIBE906"]);

    private static async Task<IEnumerable<string>> IdsAsync(string rule, string first = "SHOP000") =>
        (await AnalyzerRunner.RunAsync(new ReservedRuleIdAnalyzer(), $$"""
            using Scribe.Shapes;
            [assembly: Scribe.RuleIds("{{first}}")]
            class Rules { object Rule = {{rule}}; }
            """)).Select(static diagnostic => diagnostic.Id);
}
