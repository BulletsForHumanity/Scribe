namespace Template_Rules.Tests;

public class HandlerTests
{
    // {|ID:code|} marks where a rule has to report. Everything else has to be fine.
    [Theory]
    [InlineData("public sealed class OrderHandler { }")]
    [InlineData("public {|TMPL002:class|} OrderHandler { }")]
    [InlineData("{|TMPL001:public static|} class OrderHandler { }")]
    public Task A_handler_follows_the_rules(string code) =>
        new TestProject(code).AssertDiagnosticsAsync(new HandlerRulesAnalyzer());

    [Fact]
    public async Task The_code_fix_adds_what_is_missing()
    {
        var changed = await new TestProject("public class OrderHandler { }")
            .FixAsync(new HandlerRulesFixes(), new HandlerRulesAnalyzer());

        Assert.Equal("public sealed class OrderHandler { }", changed.Source);
    }
}
