using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Scribe.Tests;

public class XmlDocTests
{
    [Fact]
    public void Extract_RoslynDocComment_ReturnsSummaryAndParams()
    {
        var method = Compile("""
            public class Things
            {
                /// <summary>
                ///     Finds a <see cref="Things"/>
                ///     by name.
                /// </summary>
                /// <param name="name">The name.</param>
                /// <param name="limit">
                ///     The most to return.
                /// </param>
                public void Find(string name, int limit) { }
            }
            """).GetTypeByMetadataName("Things")!.GetMembers("Find").Single();
        var xml = method.GetDocumentationCommentXml(cancellationToken: TestContext.Current.CancellationToken)!;

        XmlDoc.ExtractSummary(xml).ShouldBe("Finds a <see cref=\"Things\"/> by name.");
        XmlDoc.ExtractParams(xml).ShouldBe(new Dictionary<string, string>
        {
            ["name"] = "The name.",
            ["limit"] = "The most to return.",
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    [InlineData("<remarks>No summary.</remarks>")]
    [InlineData("<summary>Not closed.")]
    [InlineData("</summary>Reversed.<summary>")]
    public void ExtractSummary_NoSummary_ReturnsEmpty(string xml) =>
        XmlDoc.ExtractSummary(xml).ShouldBe("");

    [Theory]
    [InlineData("")]
    [InlineData("<summary>No params.</summary>")]
    [InlineData("<param name=\"a")]
    [InlineData("<param name=\"a\"")]
    [InlineData("<param name=\"a\">Not closed.")]
    public void ExtractParams_NoCompleteParam_ReturnsEmpty(string xml) =>
        XmlDoc.ExtractParams(xml).ShouldBeEmpty();

    [Theory]
    [InlineData("<param name=\"a\"/><param name=\"b\">B.</param>")]
    [InlineData("<param name=\"a\" /><param name=\"b\">B.</param>")]
    [InlineData("<param name=\"a\"></param><param name=\"b\">B.</param>")]
    public void ExtractParams_EmptyParam_DoesNotSwallowTheNextOne(string xml) =>
        XmlDoc.ExtractParams(xml).ShouldBe(new Dictionary<string, string> { ["a"] = "", ["b"] = "B." });

    [Theory]
    [InlineData("<see cref=\"T:Things.Widget\"/>", "<see cref=\"Things.Widget\"/>")]
    [InlineData("<see cref=\"M:Things.Widget.Go(System.Int32)\"/> x", "<see cref=\"Things.Widget.Go(System.Int32)\"/> x")]
    [InlineData("<see cref=\"P:A.B\"/> and <see cref=\"F:A.C\"/>", "<see cref=\"A.B\"/> and <see cref=\"A.C\"/>")]
    [InlineData("<see cref=\"Widget\"/>", "<see cref=\"Widget\"/>")]
    [InlineData("no cref", "no cref")]
    [InlineData("cref=\"T:Open", "cref=\"T:Open")]
    public void RewriteSeeCrefValues_StripsMemberKindPrefix(string text, string expected) =>
        XmlDoc.RewriteSeeCrefValues(text).ShouldBe(expected);

    [Fact]
    public void NormalizeDocText_JoinsLinesAndDropsBlankOnes() =>
        XmlDoc.NormalizeDocText("\r\n    One\r\n\r\n      two.  \n").ShouldBe("One two.");

    [Fact]
    public void XmlEscape_EscapesMarkupOnce() =>
        XmlDoc.XmlEscape("a < b && c > d").ShouldBe("a &lt; b &amp;&amp; c &gt; d");

    [Theory]
    [InlineData(true, "Things.Box<global::System.Guid>")]
    [InlineData(false, "global::Things.Box<global::System.Guid>")]
    public void FormatFqn_StripsOnlyTheLeadingPrefixWhenAsked(bool stripGlobal, string expected)
    {
        var field = (IFieldSymbol)Compile("""
            namespace Things;
            public class Box<T> { }
            public class Holder { public Box<System.Guid> Field; }
            """).GetTypeByMetadataName("Things.Holder")!.GetMembers("Field").Single();

        XmlDoc.FormatFqn((INamedTypeSymbol)field.Type, stripGlobal).ShouldBe(expected);
    }

    private static CSharpCompilation Compile(string source) => CSharpCompilation.Create(
        "Things",
        [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose))],
        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
}
