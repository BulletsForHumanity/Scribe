namespace Scribe.Tests;

public class TemplateTests
{
    [Theory]
    [InlineData("class {{Name}};", "class Widget;")]
    [InlineData("{{Name}}{{Name}} {{Kind}}", "WidgetWidget record")]
    [InlineData("{ {{Name}} }", "{ Widget }")]
    [InlineData("{{{Name}}}", "{Widget}")]
    [InlineData("{{Unknown}} {{name}} {{Name", "{{Unknown}} {{name}} {{Name")]
    [InlineData("", "")]
    public void Apply_ReplacesKnownMarkersOnly(string template, string expected)
    {
        Template.Apply(template, ("Name", "Widget"), ("Kind", "record")).ShouldBe(expected);
        Template.Apply(template, new Dictionary<string, string> { ["Name"] = "Widget", ["Kind"] = "record" })
            .ShouldBe(expected);
    }

    [Fact]
    public void Apply_MarkerInsideValue_IsNotReplaced()
    {
        const string template = "{{A}} {{B}}";

        Template.Apply(template, ("A", "{{B}}"), ("B", "b")).ShouldBe("{{B}} b");
        Template.Apply(template, ("B", "b"), ("A", "{{B}}")).ShouldBe("{{B}} b");
    }
}
