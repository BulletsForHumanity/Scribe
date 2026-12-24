using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Rename;

namespace Scribe.Fixes;

/// <summary>Adds what another symbol misses: an attribute, a base type or a member.</summary>
internal sealed class AddMissingFix : IShapeFix
{
    public string? Title(Diagnostic diagnostic, SyntaxNode node) =>
        ShapeFixes.Value(diagnostic, "part") != nameof(AdditionKind.Member)
        || (ShapeFixes.Value(diagnostic, "text") is { } text && DeclarationEditing.ParseMember(text) is not null)
            ? ShapeFixes.Value(diagnostic, "title")
            : null;

    public async Task<Solution> FixAsync(
        Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        var text = ShapeFixes.Value(diagnostic, "text")!;
        return await SolutionEditing.EditAsync(document, ShapeFixes.Value(diagnostic, "target"), ct, target =>
            ShapeFixes.Value(diagnostic, "part") switch
            {
                nameof(AdditionKind.Attribute) => target.AddAttribute(text),
                nameof(AdditionKind.BaseType) => target.AddBase(text, first: true),
                nameof(AdditionKind.Interface) => target.AddBase(text, first: false),
                _ => DeclarationEditing.ParseMember(text) is { } member ? target.AddMember(member) : target,
            }).ConfigureAwait(false);
    }
}

/// <summary>Removes one of two attributes that name the same type.</summary>
/// <param name="first">Whether to remove the first one, instead of the one that was reported.</param>
internal sealed class RemoveRepeatedFix(bool first) : IShapeFix
{
    public string? Title(Diagnostic diagnostic, SyntaxNode node) =>
        Find(diagnostic, node) is { } attribute ? "Remove [" + attribute + "]" : null;

    public async Task<Solution> FixAsync(
        Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        return Find(diagnostic, node) is { Parent.Parent: MemberDeclarationSyntax declaration } attribute
            ? document.WithSyntaxRoot(root!.ReplaceNode(declaration, declaration.RemoveAttribute(attribute))).Project.Solution
            : document.Project.Solution;
    }

    // The first one can be in another part of the type, and then it isn't offered.
    private AttributeSyntax? Find(Diagnostic diagnostic, SyntaxNode node)
    {
        var reported = node.FirstAncestorOrSelf<AttributeSyntax>();
        return !first
            ? reported
            : reported?.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.DescendantNodes()
                .TakeWhile(other => other != reported)
                .OfType<AttributeSyntax>()
                .FirstOrDefault(other => other.ToString() == ShapeFixes.Value(diagnostic, "first")
                    && other.ToString() != reported.ToString());
    }
}

/// <summary>Renames a symbol and everything that refers to it.</summary>
internal sealed class RenameFix : IShapeFix
{
    public string? Title(Diagnostic diagnostic, SyntaxNode node) =>
        ShapeFixes.Value(diagnostic, "name") is { } name && SyntaxFacts.IsValidIdentifier(name)
            ? $"Rename to '{name}'"
            : null;

    public async Task<Solution> FixAsync(
        Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        var solution = document.Project.Solution;
        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        var symbol = node.AncestorsAndSelf()
            .Select(ancestor => model?.GetDeclaredSymbol(ancestor, ct))
            .FirstOrDefault(static declared => declared is not null);
        var name = ShapeFixes.Value(diagnostic, "name")!;
        return symbol is null || symbol.Name == name
            ? solution
            : await Renamer.RenameSymbolAsync(solution, symbol, new SymbolRenameOptions(), name, ct).ConfigureAwait(false);
    }
}

/// <summary>
///     Puts a type inside another one: moves it when both are in one file, and otherwise wraps it in
///     another part of the outer type.
/// </summary>
internal sealed class NestInsideFix : IShapeFix
{
    public string? Title(Diagnostic diagnostic, SyntaxNode node) => ShapeFixes.Value(diagnostic, "title");

    public async Task<Solution> FixAsync(
        Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        var solution = document.Project.Solution;
        var inner = await SolutionEditing.FindAsync(document, ShapeFixes.Value(diagnostic, "inner"), ct).ConfigureAwait(false);
        var outer = await SolutionEditing.FindAsync(document, ShapeFixes.Value(diagnostic, "target"), ct).ConfigureAwait(false);
        if (inner is not var (innerDocument, type) || outer is not var (outerDocument, owner)
            || type.Ancestors().Contains(owner))
        {
            return solution;
        }

        var root = (await innerDocument.GetSyntaxRootAsync(ct).ConfigureAwait(false))!;
        if (innerDocument.Id == outerDocument.Id)
        {
            var mark = new SyntaxAnnotation();
            var tracked = root.ReplaceNode(owner, owner.WithAdditionalAnnotations(mark));
            tracked = tracked.RemoveNode(tracked.FindNode(type.Span), SyntaxRemoveOptions.KeepNoTrivia)!;
            owner = (TypeDeclarationSyntax)tracked.GetAnnotatedNodes(mark).Single();
            return innerDocument.WithSyntaxRoot(tracked.ReplaceNode(owner, owner.AddMember(type))).Project.Solution;
        }

        var part = ((TypeDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
                "partial " + Keyword(owner) + " " + owner.Identifier.Text + " { }")!)
            .AddMember(type)
            .WithLeadingTrivia(type.GetLeadingTrivia().TakeWhile(static trivia =>
                trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia)))
            .WithTrailingTrivia(type.GetTrailingTrivia());
        solution = innerDocument.WithSyntaxRoot(root.ReplaceNode(type, part)).Project.Solution;
        var outerRoot = (await outerDocument.GetSyntaxRootAsync(ct).ConfigureAwait(false))!;
        return solution.WithDocumentSyntaxRoot(
            outerDocument.Id, outerRoot.ReplaceNode(owner, owner.AddModifier(SyntaxKind.PartialKeyword)));
    }

    private static string Keyword(TypeDeclarationSyntax type) =>
        type is RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: not 0 } record
            ? record.Keyword.Text + " " + record.ClassOrStructKeyword.Text
            : type.Keyword.Text;
}

internal static class SolutionEditing
{
    /// <summary>Change the type with the documentation ID <paramref name="id"/>, wherever it is.</summary>
    public static async Task<Solution> EditAsync(
        Document from, string? id, CancellationToken ct, Func<MemberDeclarationSyntax, MemberDeclarationSyntax> edit)
    {
        if (await FindAsync(from, id, ct).ConfigureAwait(false) is not var (document, type))
        {
            return from.Project.Solution;
        }

        var root = (await document.GetSyntaxRootAsync(ct).ConfigureAwait(false))!;
        return document.WithSyntaxRoot(root.ReplaceNode(type, edit(type))).Project.Solution;
    }

    /// <summary>The declaration of a type in the project of <paramref name="from"/>, preferably in that file.</summary>
    public static async Task<(Document Document, TypeDeclarationSyntax Type)?> FindAsync(
        Document from, string? id, CancellationToken ct)
    {
        if (id is null
            || await from.Project.GetCompilationAsync(ct).ConfigureAwait(false) is not { } compilation
            || DocumentationCommentId.GetFirstSymbolForDeclarationId(id, compilation) is not { } symbol)
        {
            return null;
        }

        // Another project of the solution can declare it too.
        var declarations = symbol.DeclaringSyntaxReferences
            .Select(reference => (
                Document: from.Project.Solution.GetDocument(reference.SyntaxTree),
                Type: reference.GetSyntax(ct) as TypeDeclarationSyntax))
            .Where(static found => found.Document is not null and not SourceGeneratedDocument && found.Type is not null)
            .OrderByDescending(found => found.Document!.Id == from.Id)
            .ToList();
        return declarations.Count == 0 ? null : (declarations[0].Document!, declarations[0].Type!);
    }
}
