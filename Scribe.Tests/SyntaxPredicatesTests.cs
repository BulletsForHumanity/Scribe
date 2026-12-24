using Microsoft.CodeAnalysis.CSharp;

namespace Scribe.Tests;

public class SyntaxPredicatesTests
{
    [Theory]
    // source, record, record struct, class, any type
    [InlineData("partial record Widget;", true, false, false, true)]
    [InlineData("partial record class Widget;", true, false, false, true)]
    [InlineData("readonly partial record struct Widget;", true, true, false, true)]
    [InlineData("public sealed partial class Widget;", false, false, true, true)]
    [InlineData("partial struct Widget;", false, false, false, true)]
    [InlineData("partial interface Widget;", false, false, false, true)]
    [InlineData("record Widget;", false, false, false, false)]
    [InlineData("record struct Widget;", false, false, false, false)]
    [InlineData("class Widget;", false, false, false, false)]
    [InlineData("enum Widget { }", false, false, false, false)]
    [InlineData("delegate void Widget();", false, false, false, false)]
    public void Predicates_MatchPartialDeclarations(
        string source, bool isRecord, bool isRecordStruct, bool isClass, bool isType)
    {
        var node = CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)
            .GetCompilationUnitRoot(TestContext.Current.CancellationToken).Members.Single();

        SyntaxPredicates.IsPartialRecord(node).ShouldBe(isRecord);
        SyntaxPredicates.IsPartialRecordStruct(node).ShouldBe(isRecordStruct);
        SyntaxPredicates.IsPartialClass(node).ShouldBe(isClass);
        SyntaxPredicates.IsPartialType(node).ShouldBe(isType);
    }
}
