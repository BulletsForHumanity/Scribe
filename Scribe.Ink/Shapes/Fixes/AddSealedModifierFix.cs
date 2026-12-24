using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Ink.Shapes.Fixes;

internal sealed class AddSealedModifierFix : IShapeFix
{
    public string Title(Diagnostic _) => "Add 'sealed' modifier";

    public async Task<Solution> FixAsync(
        Document document,
        TypeDeclarationSyntax typeDecl,
        Diagnostic _,
        CancellationToken ct)
    {
        if (typeDecl.Modifiers.Any(SyntaxKind.SealedKeyword))
        {
            return document.Project.Solution;
        }

        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (root is null)
        {
            return document.Project.Solution;
        }

        // Insert 'sealed' before 'partial' / 'abstract' / type keyword for idiomatic ordering.
        var newTypeDecl = typeDecl.AddModifier(SyntaxKind.SealedKeyword, SyntaxKind.PartialKeyword, SyntaxKind.AbstractKeyword);
        return document.WithSyntaxRoot(root.ReplaceNode(typeDecl, newTypeDecl)).Project.Solution;
    }
}
