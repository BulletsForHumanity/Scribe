using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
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

        // From here on, the documents and nodes come from the solution with the longer names. The marks are new
        // each time, because Fix All moves several types of one file.
        var innerMark = new SyntaxAnnotation();
        var outerMark = new SyntaxAnnotation();
        solution = await QualifyAsync(solution, innerDocument, (type, innerMark), outerDocument, (owner, outerMark), ct).ConfigureAwait(false);
        innerDocument = solution.GetDocument(innerDocument.Id)!;
        outerDocument = solution.GetDocument(outerDocument.Id)!;
        var root = (await innerDocument.GetSyntaxRootAsync(ct).ConfigureAwait(false))!;
        type = (TypeDeclarationSyntax)root.GetAnnotatedNodes(innerMark).Single();
        var moved = KeepAccessible(type);
        var ownerRoot = (await outerDocument.GetSyntaxRootAsync(ct).ConfigureAwait(false))!;
        owner = (TypeDeclarationSyntax)ownerRoot.GetAnnotatedNodes(outerMark).Single();
        if (innerDocument.Id == outerDocument.Id)
        {
            var mark = new SyntaxAnnotation();
            var tracked = root.ReplaceNode(owner, owner.WithAdditionalAnnotations(mark));
            tracked = tracked.RemoveNode(tracked.FindNode(type.Span), SyntaxRemoveOptions.KeepNoTrivia)!;
            owner = (TypeDeclarationSyntax)tracked.GetAnnotatedNodes(mark).Single();
            return innerDocument.WithSyntaxRoot(tracked.ReplaceNode(owner, owner.AddMember(moved))).Project.Solution;
        }

        var part = ((TypeDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
                "partial " + Keyword(owner) + " " + owner.Identifier.Text + " { }")!)
            .AddMember(moved)
            .WithLeadingTrivia(type.GetLeadingTrivia().TakeWhile(static trivia =>
                trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia)))
            .WithTrailingTrivia(type.GetTrailingTrivia());
        solution = innerDocument.WithSyntaxRoot(root.ReplaceNode(type, part)).Project.Solution;
        return solution.WithDocumentSyntaxRoot(
            outerDocument.Id, ownerRoot.ReplaceNode(owner, owner.AddModifier(SyntaxKind.PartialKeyword)));
    }

    // A type without an accessibility is internal, but private inside of another one.
    private static MemberDeclarationSyntax KeepAccessible(TypeDeclarationSyntax type) =>
        type.Parent is TypeDeclarationSyntax || type.Modifiers.Any(static modifier => modifier.Kind()
            is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.FileKeyword)
            ? type
            : type.AddModifier(SyntaxKind.InternalKeyword);

    // Whoever used Handler has to say Order.Handler afterwards. Marks both types, because positions change.
    private static async Task<Solution> QualifyAsync(
        Solution solution,
        Document innerDocument,
        (TypeDeclarationSyntax Type, SyntaxAnnotation Mark) movedType,
        Document outerDocument,
        (TypeDeclarationSyntax Type, SyntaxAnnotation Mark) targetType,
        CancellationToken ct)
    {
        var (inner, innerMark) = movedType;
        var (outer, outerMark) = targetType;
        var edits = new Dictionary<DocumentId, List<SyntaxNode>>
        {
            [innerDocument.Id] = [],
            [outerDocument.Id] = [],
        };
        var model = await innerDocument.GetSemanticModelAsync(ct).ConfigureAwait(false);
        if (model?.GetDeclaredSymbol(inner, ct) is { } symbol)
        {
            foreach (var found in (await SymbolFinder.FindReferencesAsync(symbol, solution, ct).ConfigureAwait(false))
                .SelectMany(static found => found.Locations)
                .Where(static found => !found.IsImplicit && found.Alias is null && found.Document is not SourceGeneratedDocument))
            {
                var root = await found.Document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
                if (root?.FindNode(found.Location.SourceSpan, findInsideTrivia: true, getInnermostNodeForTie: true) is SimpleNameSyntax name
                    && !(name.SyntaxTree == outer.SyntaxTree && outer.Span.Contains(name.Span))
                    && !(name.SyntaxTree == inner.SyntaxTree && inner.Span.Contains(name.Span)))
                {
                    if (!edits.TryGetValue(found.Document.Id, out var names))
                    {
                        edits.Add(found.Document.Id, names = []);
                    }

                    // The name with what is before it, if anything.
                    names.Add(name.Parent switch
                    {
                        QualifiedNameSyntax qualified when qualified.Right == name => qualified,
                        AliasQualifiedNameSyntax alias when alias.Name == name => alias,
                        MemberAccessExpressionSyntax access when access.Name == name => access,
                        _ => name,
                    });
                }
            }
        }

        foreach (var edit in edits)
        {
            var root = (await solution.GetDocument(edit.Key)!.GetSyntaxRootAsync(ct).ConfigureAwait(false))!;
            var types = new List<SyntaxNode>();
            if (edit.Key == innerDocument.Id)
            {
                types.Add(inner);
            }

            if (edit.Key == outerDocument.Id)
            {
                types.Add(outer);
            }

            solution = solution.WithDocumentSyntaxRoot(edit.Key, root.ReplaceNodes(
                edit.Value.Concat(types).Distinct(),
                (original, rewritten) =>
                    original == inner ? rewritten.WithAdditionalAnnotations(innerMark)
                    : original == outer ? rewritten.WithAdditionalAnnotations(outerMark)
                    : Qualify(original, rewritten, outer)));
        }

        return solution;
    }

    private static SyntaxNode Qualify(SyntaxNode original, SyntaxNode rewritten, TypeDeclarationSyntax outer)
    {
        var owner = SyntaxFactory.IdentifierName(outer.Identifier.WithoutTrivia());
        return rewritten switch
        {
            QualifiedNameSyntax name => name.WithLeft(SyntaxFactory.QualifiedName(name.Left, owner)),
            MemberAccessExpressionSyntax access => access.WithExpression(SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression, access.Expression, owner)),
            AliasQualifiedNameSyntax alias => SyntaxFactory.QualifiedName(alias.WithName(owner), alias.Name).WithTriviaFrom(alias),
            SimpleNameSyntax name when original.Parent is MemberAccessExpressionSyntax =>
                SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, owner, name.WithoutTrivia()).WithTriviaFrom(name),
            SimpleNameSyntax name => SyntaxFactory.QualifiedName(owner, name.WithoutTrivia()).WithTriviaFrom(name),
            _ => rewritten,
        };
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
