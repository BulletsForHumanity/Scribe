using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe.Ink;

/// <summary>
///     SCRIBE402 — flags code written to a Quill that is slow at runtime or breaks AOT: runtime
///     reflection, <c>dynamic</c>, and a <c>Regex</c> or <c>JsonSerializerOptions</c> created on
///     every call.
/// </summary>
/// <remarks>
///     Reads only text that is written directly in the call. Text from a variable or a helper method
///     is not checked, and neither are comments and XML docs.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GeneratedCodePerformanceAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SCRIBE402";

    private static readonly DiagnosticDescriptor Descriptor = new(
        id: DiagnosticId,
        title: "Generated code uses a slow pattern",
        messageFormat: "The generated code uses {0}. {1}.",
        category: "Scribe.Quill.Performance",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    // A name may carry Quill's marker and a qualifier: global::System.@Activator.
    private static readonly (Regex Pattern, bool FineInStatic, string What, string Advice)[] Patterns =
    [
        (Match(@"\bdynamic\s+@?[A-Za-z_]\w*\s*(?:[=;,)(]|\bin\b)|\(dynamic\)"), false,
            "'dynamic'", "It binds at runtime; write the concrete type"),
        (Match(@"\bActivator\s*\.\s*CreateInstance\b"), false,
            "Activator.CreateInstance", "Write the constructor call instead"),
        (Match(@"\.\s*MakeGeneric(?:Type|Method)\s*\("), false,
            "runtime generics", "Write the closed generic type instead"),
        (Match(@"\btypeof\s*\([^()]*\)\s*\.\s*Get(?:Methods?|Property|Properties|Fields?|Constructors?|Members?|Events?|CustomAttributes?)\b|\.\s*GetCustomAttributes?\s*[<(]|\bBindingFlags\s*\."), false,
            "runtime reflection", "Read it in the generator and write out the result"),
        (Match(@"\bnew\s+(?:global::)?(?:[\w.]+\.)?@?Regex\s*\("), true,
            "a new Regex on every call", "Keep it in a static readonly field"),
        (Match(@"\bnew\s+(?:global::)?(?:[\w.]+\.)?@?JsonSerializerOptions\b"), true,
            "new JsonSerializerOptions on every call", "Keep them in a static readonly field"),
    ];

    private static readonly ImmutableHashSet<string> CodeMethods =
        ImmutableHashSet.Create("Line", "Lines", "LinesFor", "AppendRaw", "Block", "SwitchExpr", "Case", "ListInit");

    private static readonly Regex StaticInitializer = Match(@"\bstatic\b[^;{}]*=[^;{}>]*$");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(Descriptor);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName("Scribe.Quill") is { } quill)
            {
                start.RegisterSyntaxNodeAction(ctx => Analyze(ctx, quill), SyntaxKind.InvocationExpression);
            }
        });
    }

    private static Regex Match(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    private static void Analyze(SyntaxNodeAnalysisContext context, INamedTypeSymbol quill)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name }
            || !CodeMethods.Contains(name))
        {
            return;
        }

        var texts = invocation.ArgumentList.Arguments
            .SelectMany(static argument => argument.DescendantNodes(static node => !IsText(node)).Where(IsText))
            .Select(static node => (Node: node, Text: ReadCode(node)))
            .Where(static text => Patterns.Any(pattern => pattern.Pattern.IsMatch(text.Text)))
            .ToList();

        // The symbol lookup is the expensive part, so it comes last.
        if (texts.Count == 0
            || context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType, quill))
        {
            return;
        }

        foreach (var (node, text) in texts)
        {
            foreach (var (pattern, fineInStatic, what, advice) in Patterns)
            {
                var isSlow = pattern.Matches(text).Cast<Match>().Any(match =>
                    !fineInStatic || !StaticInitializer.IsMatch(text.Substring(0, match.Index)));
                if (isSlow)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptor, node.GetLocation(), what, advice));
                }
            }
        }
    }

    private static bool IsText(SyntaxNode node) =>
        node is InterpolatedStringExpressionSyntax || node.IsKind(SyntaxKind.StringLiteralExpression);

    /// <summary>The generated code in <paramref name="node"/>, with a name in place of each hole and without comment lines.</summary>
    private static string ReadCode(SyntaxNode node)
    {
        var text = new StringBuilder();
        if (node is InterpolatedStringExpressionSyntax interpolated)
        {
            foreach (var content in interpolated.Contents)
            {
                text.Append(content is InterpolatedStringTextSyntax part ? part.TextToken.ValueText : "hole");
            }
        }
        else
        {
            text.Append(((LiteralExpressionSyntax)node).Token.ValueText);
        }

        return string.Join("\n", CodeLines(text.ToString()));
    }

    private static IEnumerable<string> CodeLines(string text) =>
        text.Split('\n').Where(static line => !line.TrimStart().StartsWith("//", System.StringComparison.Ordinal));
}
