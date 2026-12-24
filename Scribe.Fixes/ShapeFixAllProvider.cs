using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace Scribe.Fixes;

/// <summary>
///     Applies one fix after the other. Roslyn's own batch fixer applies each to the original text and
///     merges the results, which fails when two of them touch the same declaration.
/// </summary>
internal sealed class ShapeFixAllProvider(ShapeFixes fixes) : FixAllProvider
{
    public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() =>
        [FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution];

    public override Task<CodeAction?> GetFixAsync(FixAllContext context) =>
        Task.FromResult<CodeAction?>(CodeAction.Create(
            $"Apply Shape fixes ({context.Scope.ToString().ToLowerInvariant()})",
            ct => FixAllAsync(context, ct),
            "Shape.FixAll." + context.Scope));

    private async Task<Solution> FixAllAsync(FixAllContext context, CancellationToken ct)
    {
        var documents = context.Scope switch
        {
            FixAllScope.Document when context.Document is { } document => [document],
            FixAllScope.Project => context.Project.Documents,
            FixAllScope.Solution => context.Solution.Projects.SelectMany(static project => project.Documents),
            _ => Enumerable.Empty<Document>(),
        };

        // Mark every place first: a fix can change other files too, and then positions no longer fit.
        var solution = context.Solution;
        var pending = new List<(DocumentId Document, Diagnostic Diagnostic, SyntaxAnnotation Mark)>();
        foreach (var document in documents)
        {
            ct.ThrowIfCancellationRequested();
            var diagnostics = await context.GetDocumentDiagnosticsAsync(document).ConfigureAwait(false);
            if (diagnostics.IsDefaultOrEmpty
                || await document.GetSyntaxRootAsync(ct).ConfigureAwait(false) is not { } root)
            {
                continue;
            }

            var marks = new Dictionary<SyntaxNode, SyntaxAnnotation>();
            foreach (var diagnostic in diagnostics.OrderBy(static diagnostic => diagnostic.Location.SourceSpan.Start))
            {
                if (fixes.For(diagnostic) is null)
                {
                    continue;
                }

                var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
                if (!await FixLimits.AllowAsync(document, node, diagnostic, ct).ConfigureAwait(false))
                {
                    continue;
                }

                if (!marks.TryGetValue(node, out var mark))
                {
                    marks.Add(node, mark = new SyntaxAnnotation());
                }

                pending.Add((document.Id, diagnostic, mark));
            }

            // The second argument carries marks that nested nodes already got.
            solution = solution.WithDocumentSyntaxRoot(document.Id, root.ReplaceNodes(
                marks.Keys, (original, rewritten) => rewritten.WithAdditionalAnnotations(marks[original])));
        }

        foreach (var (id, diagnostic, mark) in pending)
        {
            ct.ThrowIfCancellationRequested();
            var document = solution.GetDocument(id)!;
            var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
            if (root?.GetAnnotatedNodes(mark).FirstOrDefault() is { } node
                && Chosen(diagnostic) is { } fix
                && fix.Title(diagnostic, node) is not null)
            {
                solution = await fix.FixAsync(document, node, diagnostic, ct).ConfigureAwait(false);
            }
        }

        return solution;

        // The one that was picked in the editor, where a diagnostic has several.
        IShapeFix? Chosen(Diagnostic diagnostic) =>
            fixes.AllFor(diagnostic)
                .OrderByDescending(entry => entry.Key == context.CodeActionEquivalenceKey)
                .Select(static entry => entry.Fix)
                .FirstOrDefault();
    }
}
