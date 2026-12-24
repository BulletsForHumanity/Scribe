using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Ink.Shapes.Fixes;

/// <summary>
///     Modifier edits that leave comments where they are. Doc comments and indentation are
///     leading trivia of a declaration's first token, so inserting or removing that token
///     must hand the trivia over to whichever token comes first afterwards.
/// </summary>
internal static class ModifierEditing
{
    /// <summary>
    ///     Insert <paramref name="modifier"/> before the first of <paramref name="before"/>, or
    ///     after every existing modifier when none is present.
    /// </summary>
    public static TypeDeclarationSyntax AddModifier(
        this TypeDeclarationSyntax typeDecl, SyntaxKind modifier, params SyntaxKind[] before) =>
        typeDecl.EditModifiers(modifiers =>
        {
            var insertAt = 0;
            while (insertAt < modifiers.Count && !before.Contains(modifiers[insertAt].Kind()))
            {
                insertAt++;
            }

            return modifiers.Insert(insertAt, Create(modifier));
        });

    /// <summary>Remove <paramref name="modifier"/>.</summary>
    public static TypeDeclarationSyntax RemoveModifier(
        this TypeDeclarationSyntax typeDecl, SyntaxKind modifier) =>
        typeDecl.EditModifiers(modifiers =>
            SyntaxFactory.TokenList(modifiers.Where(m => !m.IsKind(modifier))));

    /// <summary>
    ///     Apply <paramref name="edit"/> to the modifiers, keeping the leading trivia in front of
    ///     the first modifier (or of the type keyword when there are none).
    /// </summary>
    public static TypeDeclarationSyntax EditModifiers(
        this TypeDeclarationSyntax typeDecl, Func<SyntaxTokenList, SyntaxTokenList> edit)
    {
        var leading = FirstToken(typeDecl).LeadingTrivia;
        var edited = WithLeading(typeDecl, SyntaxFactory.TriviaList());
        edited = (TypeDeclarationSyntax)edited.WithModifiers(edit(edited.Modifiers));
        return WithLeading(edited, leading);
    }

    /// <summary>Create a modifier token followed by a space.</summary>
    public static SyntaxToken Create(SyntaxKind modifier) =>
        SyntaxFactory.Token(modifier).WithTrailingTrivia(SyntaxFactory.Space);

    private static SyntaxToken FirstToken(TypeDeclarationSyntax typeDecl) =>
        typeDecl.Modifiers.Count > 0 ? typeDecl.Modifiers[0] : typeDecl.Keyword;

    private static TypeDeclarationSyntax WithLeading(TypeDeclarationSyntax typeDecl, SyntaxTriviaList leading)
    {
        var first = FirstToken(typeDecl);
        return typeDecl.ReplaceToken(first, first.WithLeadingTrivia(leading));
    }
}
