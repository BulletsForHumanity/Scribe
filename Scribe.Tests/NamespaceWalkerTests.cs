using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis.CSharp;

namespace Scribe.Tests;

public class NamespaceWalkerTests
{
    [Fact]
    public void WalkLocalAssembly_VisitsTypesNestedAtAnyDepth()
    {
        var ct = TestContext.Current.CancellationToken;
        var compilation = CSharpCompilation.Create(
            "Things",
            [CSharpSyntaxTree.ParseText(
                "namespace N { class A { class B { class C { class D {} } } } } class E {}",
                cancellationToken: ct)]);
        var visited = new List<string>();

        NamespaceWalker.WalkLocalAssembly(compilation, t => visited.Add(t.Name), ct);

        visited.Sort(StringComparer.Ordinal);
        visited.ShouldBe(["A", "B", "C", "D", "E"]);
    }
}
