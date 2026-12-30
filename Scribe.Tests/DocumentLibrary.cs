using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Fixes;
using Scribe.Ink;
using Scribe.Testing;

namespace Scribe.Tests;

/// <summary>Compiles the C# examples of a page, as the library of someone who copies them.</summary>
internal static class DocumentLibrary
{
    /// <summary>Blocks that declare types stand alone. The others are members of <c>ShopRules</c>.</summary>
    /// <param name="document">Path from the root of the repository.</param>
    /// <param name="section">Heading of the only section to compile, or <see langword="null"/> for the whole page.</param>
    public static Assembly Compile(string document, string? section = null)
    {
        var text = ReadDocument(document);
        if (section is not null)
        {
            text = text[text.IndexOf($"\n## {section}\n", StringComparison.Ordinal)..];
            text = text[..text.IndexOf("\n## ", 1, StringComparison.Ordinal)];
        }

        var blocks = Regex.Matches(text, "```csharp\n(.*?)```", RegexOptions.Singleline)
            .Select(static match => match.Groups[1].Value).ToList();
        var types = blocks.Where(static block => Regex.IsMatch(block, @"^(\[|public sealed|public static class)", RegexOptions.None)).ToList();
        var source = $$"""
            using System; using System.Linq; using System.Threading.Tasks;
            using Microsoft.CodeAnalysis; using Microsoft.CodeAnalysis.Diagnostics;
            using Scribe;
            [ScribeRules] public static class ShopRules { {{string.Concat(blocks.Except(types))}} }
            {{string.Concat(types)}}
            """;
        var input = new TestProject(source)
            .WithReference(typeof(Stencil)).WithReference(typeof(Compilation)).WithReference(typeof(CSharpCompilation))
            .WithReference(typeof(ShapeCodeFixProvider)).WithReference(typeof(CodeFixProvider))
            .WithReference(typeof(System.Composition.SharedAttribute))
            .ToCompilation();
        CSharpGeneratorDriver.Create(
                [new RulesGenerator().AsSourceGenerator()], parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options)
            .RunGeneratorsAndUpdateCompilation(input, out var output, out _);

        using var image = new MemoryStream();
        var result = output.Emit(image);
        result.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        return Assembly.Load(image.ToArray());
    }

    private static string ReadDocument(string name)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Scribe.slnx")))
        {
            folder = folder.Parent!;
        }

        return File.ReadAllText(Path.Combine(folder.FullName, name)).ReplaceLineEndings("\n");
    }
}
