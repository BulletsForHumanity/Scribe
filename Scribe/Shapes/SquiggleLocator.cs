using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Shapes;

/// <summary>
///     Resolves a <see cref="SquiggleAt"/> anchor to a concrete <see cref="Location"/> on
///     a type's primary declaration. Used by <see cref="Shape{TModel}.ToAnalyzer"/> to
///     land diagnostics at the most editorially-useful place.
/// </summary>
internal static class SquiggleLocator
{
    public static Location Resolve(ISymbol symbol, SquiggleAt anchor, CancellationToken ct)
    {
        if (symbol is not INamedTypeSymbol)
        {
            return MemberSquiggleLocator.Resolve(symbol, anchor, ct);
        }

        var fallback = DeterministicLocations.PrimaryLocationOrNone(symbol);
        var primary = DeterministicLocations.PrimaryReference(symbol);
        if (primary is null)
        {
            return fallback;
        }

        var syntax = primary.GetSyntax(ct);
        if (syntax is not MemberDeclarationSyntax declaration
            || Tokens(syntax) is not { } tokens)
        {
            return fallback;
        }

        var identifier = tokens.Identifier.GetLocation();
        return anchor switch
        {
            SquiggleAt.TypeKeyword => tokens.Keyword.GetLocation(),
            SquiggleAt.ModifierList => ModifierListLocation(declaration) ?? tokens.Keyword.GetLocation(),
            SquiggleAt.BaseList => (syntax as BaseTypeDeclarationSyntax)?.BaseList?.GetLocation() ?? identifier,
            SquiggleAt.AttributeList => declaration.AttributeLists.FirstOrDefault()?.GetLocation() ?? identifier,
            SquiggleAt.ContainingNamespace => ContainingNamespaceLocation(syntax) ?? identifier,
            SquiggleAt.EntireDeclaration => syntax.GetLocation(),
            SquiggleAt.FirstMemberOfKind =>
                (syntax as TypeDeclarationSyntax)?.Members.FirstOrDefault()?.GetLocation() ?? identifier,
            _ => identifier,
        };
    }

    private static (SyntaxToken Keyword, SyntaxToken Identifier)? Tokens(SyntaxNode node) =>
        node switch
        {
            TypeDeclarationSyntax type => (type.Keyword, type.Identifier),
            EnumDeclarationSyntax @enum => (@enum.EnumKeyword, @enum.Identifier),
            DelegateDeclarationSyntax @delegate => (@delegate.DelegateKeyword, @delegate.Identifier),
            _ => null,
        };

    private static Location? ModifierListLocation(MemberDeclarationSyntax declaration) =>
        declaration.Modifiers.Count == 0
            ? null
            : Location.Create(
                declaration.SyntaxTree,
                Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(
                    declaration.Modifiers.First().Span.Start, declaration.Modifiers.Last().Span.End));

    private static Location? ContainingNamespaceLocation(SyntaxNode node)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case FileScopedNamespaceDeclarationSyntax fsn:
                    return fsn.Name.GetLocation();
                case NamespaceDeclarationSyntax nsd:
                    return nsd.Name.GetLocation();
            }
        }

        return null;
    }
}
