using Scribe.Ink;
using Shouldly;
using Xunit;

namespace Scribe.Tests;

public class RuleArgumentAnalyzerTests
{
    [Theory]
    [InlineData("Stencil.Types().MustBeNamed(\"(Widget|Gear$\")", "(Widget|Gear$")]
    [InlineData("Stencil.Types().Named(\"[\")", "[")]
    [InlineData("Stencil.Methods().Named(\"\")", "empty")]
    [InlineData("Stencil.Types().Implementing(\"\")", "empty")]
    [InlineData("Stencil.Types().MustHaveExactly(-1, Stencil.Methods())", "-1")]
    [InlineData("Stencil.Types().MustHaveBetween(3, 2, Stencil.Methods())", "below")]
    public async Task Reports_what_would_only_fail_for_the_users(string rule, string message)
    {
        var diagnostic = (await RunAsync(rule)).ShouldHaveSingleItem();

        diagnostic.Id.ShouldBe("SCRIBE907");
        diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldContain(message);
    }

    [Theory]
    [InlineData("Stencil.Types().MustBeNamed(\"^(Widget|Gear)$\")")]
    [InlineData("Stencil.Types().MustHaveExactly(0, Stencil.Methods())")]
    [InlineData("Stencil.Types().MustHaveBetween(2, 2, Stencil.Methods())")]
    [InlineData("Stencil.Types().MustBeNamed(System.Environment.NewLine)")]
    public async Task Accepts_what_works_and_what_it_can_not_know(string rule) => (await RunAsync(rule)).ShouldBeEmpty();

    private static async Task<IEnumerable<Microsoft.CodeAnalysis.Diagnostic>> RunAsync(string rule) =>
        await AnalyzerRunner.RunAsync(new RuleArgumentAnalyzer(), $$"""
            using Scribe;
            class Rules { object Rule = {{rule}}; }
            """);
}
