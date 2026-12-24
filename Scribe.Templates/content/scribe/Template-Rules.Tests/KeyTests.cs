namespace Template_Rules.Tests;

public class KeyTests
{
    private const string Key = """
        using Template_Rules;
        namespace Template_Rules { class KeyAttribute : System.Attribute { } }

        """;

    // {|ID:code|} marks where a rule has to report. Everything else has to be fine.
    [Theory]
    [InlineData("[Key] public readonly partial record struct OrderId(int Value);")]
    [InlineData("[Key] public readonly {|TMPL001:record|} struct OrderId(int Value);")]
    [InlineData("[Key] public partial record struct {|TMPL002:OrderId|}(int Value);")]
    public Task A_key_follows_the_rules(string code) =>
        new TestProject(Key + code).AssertDiagnosticsAsync(new KeyRulesAnalyzer());

    [Fact]
    public async Task The_code_fix_adds_what_is_missing()
    {
        var changed = await new TestProject(Key + "[Key] public partial record struct OrderId(int Value);")
            .FixAsync(new KeyRulesFixes(), new KeyRulesAnalyzer());

        Assert.EndsWith("[Key] public readonly partial record struct OrderId(int Value);", changed.Source);
    }

    [Fact]
    public void A_key_gets_its_code()
    {
        var project = new TestProject("""
            [Template_Rules.Key] public readonly partial record struct OrderId(int Value);

            class Uses
            {
                OrderId Id = OrderId.Parse("42", null);
            }
            """);

        project.Generate(new KeyGenerator()).AssertCompiles();
        project.AssertCached(new KeyGenerator());
    }
}
