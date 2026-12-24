using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Scribe.Shapes;

namespace Scribe.Fixes;

/// <summary>
///     Creates a type that code already names, or that a rule misses. It writes a first draft with the
///     markers, and then applies the fixes for whatever the rules still say about it.
/// </summary>
internal sealed class CreateTypeFix(RuleSource rules, ShapeFixes fixes) : IShapeFix
{
    // Enough for every rule of a real shape, and an end for rules that contradict each other.
    private const int MaxFixes = 50;

    // For a missing name, whether anything can be created takes a semantic model: see FindDraftAsync.
    public string? Title(Diagnostic diagnostic, SyntaxNode node) =>
        diagnostic.Id != ShapeFixes.MissingType ? ShapeFixes.Value(diagnostic, "title")
        : node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().FirstOrDefault() is { } name
            ? $"Create '{name.Identifier.ValueText}'"
            : null;

    /// <summary>The type that a rule expects where <paramref name="node"/> names one that doesn't exist.</summary>
    public async Task<(string Name, string Text)?> FindDraftAsync(Document document, SyntaxNode node, CancellationToken ct)
    {
        if (node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().FirstOrDefault() is not { } identifier
            || await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model
            || model.GetSymbolInfo(identifier, ct).Symbol is not null)
        {
            return null;
        }

        var name = identifier.Identifier.ValueText;
        foreach (var symbol in identifier.Ancestors()
            .Select(ancestor => model.GetDeclaredSymbol(ancestor, ct))
            .Where(static symbol => symbol is not null and not INamespaceSymbol))
        {
            if (rules.Expects.FirstOrDefault(expected => expected.Names(symbol!, name, model.Compilation, ct)) is { } found)
            {
                return TypeDraft.Write(found.Target.Rules, name) is { } text ? (name, text) : null;
            }
        }

        return null;
    }

    public async Task<Solution> FixAsync(
        Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        var solution = document.Project.Solution;
        SyntaxNode? neighbor;
        string name, text;
        if (diagnostic.Id == ShapeFixes.MissingType)
        {
            if (await FindDraftAsync(document, node, ct).ConfigureAwait(false) is not { } draft)
            {
                return solution;
            }

            (name, text) = draft;
            neighbor = node;
        }
        else
        {
            if (await SolutionEditing.FindAsync(document, ShapeFixes.Value(diagnostic, "target"), ct).ConfigureAwait(false)
                is not var (owner, type))
            {
                return solution;
            }

            (name, text) = (ShapeFixes.Value(diagnostic, "name")!, ShapeFixes.Value(diagnostic, "text")!);
            (document, neighbor) = (owner, type);
        }

        // After the outermost type around it, in the same namespace.
        var after = neighbor.AncestorsAndSelf().OfType<MemberDeclarationSyntax>()
            .LastOrDefault(static member => member is not BaseNamespaceDeclarationSyntax and not GlobalStatementSyntax);
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        var compilation = await document.Project.GetCompilationAsync(ct).ConfigureAwait(false);
        if (after is null || root is null || compilation is null
            || DeclarationEditing.ParseMember(text) is not { } created
            || compilation.GetSemanticModel(root.SyntaxTree).GetDeclaredSymbol(after, ct)?.ContainingNamespace is not { } space
            || space.GetTypeMembers(name).Any(type => type.ContainingAssembly.Equals(compilation.Assembly, SymbolEqualityComparer.Default)))
        {
            return solution;
        }

        if (after.Modifiers.Any(SyntaxKind.PublicKeyword))
        {
            created = created.AddModifier(SyntaxKind.PublicKeyword);
        }

        var line = root.EndOfLine();
        var mark = new SyntaxAnnotation();
        var leading = after.GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia)
            ? SyntaxFactory.TriviaList(line)
            : SyntaxFactory.TriviaList(line, line);
        created = created.ToShorten()
            .WithLeadingTrivia(leading)
            .WithTrailingTrivia(after.GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia) ? SyntaxFactory.TriviaList(line) : default)
            .WithAdditionalAnnotations(mark);
        solution = document.WithSyntaxRoot(root.InsertNodesAfter(after, [created])).Project.Solution;
        return await FollowRulesAsync(solution, document.Id, mark, ct).ConfigureAwait(false);
    }

    private async Task<Solution> FollowRulesAsync(
        Solution solution, DocumentId documentId, SyntaxAnnotation mark, CancellationToken ct)
    {
        var tried = new HashSet<string>(StringComparer.Ordinal);
        var definitions = rules.Definitions.Concat(rules.Expects.Select(static expected => expected.Target.Definition))
            .Distinct()
            .ToList();
        for (var i = 0; i < MaxFixes; i++)
        {
            var document = solution.GetDocument(documentId)!;
            var model = (await document.GetSemanticModelAsync(ct).ConfigureAwait(false))!;
            var node = (await document.GetSyntaxRootAsync(ct).ConfigureAwait(false))!.GetAnnotatedNodes(mark).FirstOrDefault();
            if (node is null || model.GetDeclaredSymbol(node, ct) is not INamedTypeSymbol type)
            {
                return solution;
            }

            // What the new type misses in turn, such as a handler, is a decision of its own.
            var next = definitions
                .Where(shape => shape.AppliesTo(type, model.Compilation))
                .SelectMany(shape => shape.Evaluate(type, model.Compilation, ct))
                .Select(violation => ShapeAnalyzer.ToDiagnostic(violation, type, ct))
                .Where(static diagnostic => ShapeFixes.Value(diagnostic, "fixKind")
                    is not (nameof(FixKind.CreateType) or nameof(FixKind.Custom)))
                .Select(diagnostic => (Diagnostic: diagnostic, fixes.For(diagnostic)?.Fix))
                .FirstOrDefault(entry => entry.Fix?.Title(entry.Diagnostic, node) is not null
                    && tried.Add(entry.Diagnostic.Id + entry.Diagnostic.GetMessage()));
            if (next.Fix is null)
            {
                return solution;
            }

            solution = await next.Fix.FixAsync(document, node, next.Diagnostic, ct).ConfigureAwait(false);
        }

        return solution;
    }
}
