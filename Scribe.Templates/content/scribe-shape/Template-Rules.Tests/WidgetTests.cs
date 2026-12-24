using Scribe.Testing;
using Xunit;

namespace Template_Rules.Tests;

public class WidgetTests
{
    [Fact]
    public Task A_sealed_class_is_fine() =>
        new TestProject("public sealed class BigWidget { }").AssertDiagnosticsAsync(new WidgetRulesAnalyzer());

    [Fact]
    public async Task The_code_fix_seals_a_class()
    {
        var changed = await new TestProject("public class BigWidget { }")
            .FixAsync(new WidgetRulesFixes(), new WidgetRulesAnalyzer());

        Assert.Equal("public sealed class BigWidget { }", changed.Source);
    }
}
