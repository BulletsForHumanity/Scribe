using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Scribe.Ink.Shapes.Fixes;
using Scribe.Shapes;

namespace Scribe.Ink.Shapes;

/// <summary>
///     Custom <see cref="FixAllProvider"/> that chains Shape fixes targeting the
///     same type declaration. The built-in <see cref="WellKnownFixAllProviders.BatchFixer"/>
///     applies each fix to the original document and merges the results, which
///     fails when multiple diagnostics touch the same node. This provider applies
///     fixes sequentially per-type using a <see cref="SyntaxAnnotation"/> to
///     re-locate the type declaration across edits. Fixes return <see cref="Solution"/>
///     (to accommodate cross-file rewriters); we thread the solution through and
///     re-fetch the working document by <see cref="DocumentId"/> at each step.
/// </summary>
internal sealed class ShapeFixAllProvider : FixAllProvider
{
    private readonly Func<string, object?> _customFixLookup;

    /// <param name="customFixLookup">Finds the handler registered for a custom fix tag.</param>
    public ShapeFixAllProvider(Func<string, object?> customFixLookup) =>
        _customFixLookup = customFixLookup;

    public override IEnumerable<FixAllScope> GetSupportedFixAllScopes()
        => new[] { FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution };

    public override Task<CodeAction?> GetFixAsync(FixAllContext context)
    {
        var title = context.Scope switch
        {
            FixAllScope.Document => "Apply Shape fixes (document)",
            FixAllScope.Project => "Apply Shape fixes (project)",
            FixAllScope.Solution => "Apply Shape fixes (solution)",
            _ => "Apply Shape fixes",
        };

        return Task.FromResult<CodeAction?>(CodeAction.Create(
            title: title,
            createChangedSolution: ct => FixAllAsync(context, ct),
            equivalenceKey: "Shape.FixAll." + context.Scope));
    }

    private async Task<Solution> FixAllAsync(FixAllContext context, CancellationToken ct)
    {
        var solution = context.Solution;

        var documentIds = CollectDocumentIds(context, ct);

        foreach (var documentId in documentIds)
        {
            ct.ThrowIfCancellationRequested();
            var document = solution.GetDocument(documentId);
            if (document is null)
            {
                continue;
            }

            var diagnostics = await context.GetDocumentDiagnosticsAsync(document).ConfigureAwait(false);
            if (diagnostics.IsDefaultOrEmpty)
            {
                continue;
            }

            solution = await FixDocumentAsync(solution, documentId, diagnostics, ct).ConfigureAwait(false);
        }

        return solution;
    }

    private static IReadOnlyList<DocumentId> CollectDocumentIds(
        FixAllContext context, CancellationToken ct)
    {
        switch (context.Scope)
        {
            case FixAllScope.Document when context.Document is not null:
                return new[] { context.Document.Id };

            case FixAllScope.Project when context.Project is not null:
                return context.Project.DocumentIds.ToArray();

            case FixAllScope.Solution:
                var all = new List<DocumentId>();
                foreach (var project in context.Solution.Projects)
                {
                    ct.ThrowIfCancellationRequested();
                    all.AddRange(project.DocumentIds);
                }
                return all;

            default:
                return Array.Empty<DocumentId>();
        }
    }

    private async Task<Solution> FixDocumentAsync(
        Solution solution,
        DocumentId documentId,
        ImmutableArray<Diagnostic> diagnostics,
        CancellationToken ct)
    {
        var document = solution.GetDocument(documentId);
        if (document is null)
        {
            return solution;
        }

        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (root is null)
        {
            return solution;
        }

        // Mark the node each fix targets, so it can be found again after earlier edits.
        // Built-in fixes edit the type declaration, custom ones the reported node.
        var targets = new Dictionary<SyntaxNode, SyntaxAnnotation>();
        var fixes = new List<(Diagnostic Diagnostic, SyntaxAnnotation Target)>();
        foreach (var diagnostic in diagnostics)
        {
            ct.ThrowIfCancellationRequested();

            if (!TryGetFixKind(diagnostic, out var kind))
            {
                continue;
            }

            var node = root.FindNode(diagnostic.Location.SourceSpan);
            var target = kind == FixKind.Custom
                ? node
                : node.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            if (target is null)
            {
                continue;
            }

            if (!targets.TryGetValue(target, out var annotation))
            {
                annotation = new SyntaxAnnotation("Scribe.Shape.FixAll", Guid.NewGuid().ToString("N"));
                targets[target] = annotation;
            }

            fixes.Add((diagnostic, annotation));
        }

        if (fixes.Count == 0)
        {
            return solution;
        }

        // The second argument carries annotations already added to nested nodes.
        var annotated = root.ReplaceNodes(
            targets.Keys,
            (original, rewritten) => rewritten.WithAdditionalAnnotations(targets[original]));
        solution = solution.WithDocumentSyntaxRoot(documentId, annotated);

        foreach (var (diagnostic, target) in fixes)
        {
            ct.ThrowIfCancellationRequested();

            var workingDoc = solution.GetDocument(documentId);
            var currentRoot = workingDoc is null
                ? null
                : await workingDoc.GetSyntaxRootAsync(ct).ConfigureAwait(false);
            var node = currentRoot?.GetAnnotatedNodes(target).FirstOrDefault();
            if (workingDoc is null || node is null)
            {
                continue;
            }

            solution = await ApplyFixAsync(solution, workingDoc, node, diagnostic, ct).ConfigureAwait(false);
        }

        return solution;
    }

    private Task<Solution> ApplyFixAsync(
        Solution solution, Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        if (!TryGetFixKind(diagnostic, out var kind))
        {
            return Task.FromResult(solution);
        }

        if (kind == FixKind.Custom)
        {
            return diagnostic.Properties.TryGetValue("customFixTag", out var tag)
                && !string.IsNullOrEmpty(tag)
                && _customFixLookup(tag!) is IShapeCustomFix customFix
                    ? customFix.FixAsync(document, node, diagnostic, ct)
                    : Task.FromResult(solution);
        }

        return FixResolver.Resolve(kind) is { } fix && node is TypeDeclarationSyntax typeDecl
            ? fix.FixAsync(document, typeDecl, diagnostic, ct)
            : Task.FromResult(solution);
    }

    private static bool TryGetFixKind(Diagnostic diagnostic, out FixKind kind)
    {
        kind = FixKind.None;
        return diagnostic.Properties.TryGetValue("fixKind", out var value)
            && Enum.TryParse(value, out kind)
            && kind != FixKind.None;
    }
}
