using System;
using System.Linq;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Ink.Shapes.Fixes;

internal sealed class SetVisibilityFix : IShapeFix
{
    private static readonly SyntaxKind[] VisibilityKinds =
    {
        SyntaxKind.PublicKeyword,
        SyntaxKind.InternalKeyword,
        SyntaxKind.PrivateKeyword,
        SyntaxKind.ProtectedKeyword,
    };

    public string Title(Diagnostic diagnostic)
    {
        var target = Target(diagnostic);
        return target is null ? "Change visibility" : $"Make '{target}'";
    }

    public async Task<Solution> FixAsync(
        Document document,
        TypeDeclarationSyntax typeDecl,
        Diagnostic diagnostic,
        CancellationToken ct)
    {
        var target = Target(diagnostic);
        if (target is null)
        {
            return document.Project.Solution;
        }

        if (!TryGetKeywordKind(target, out var targetKind))
        {
            return document.Project.Solution;
        }

        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (root is null)
        {
            return document.Project.Solution;
        }

        var newTypeDecl = typeDecl.EditModifiers(modifiers => SyntaxFactory.TokenList(
            modifiers
                .Where(m => !IsVisibilityKind(m.Kind()))
                .Prepend(ModifierEditing.Create(targetKind))));
        return document.WithSyntaxRoot(root.ReplaceNode(typeDecl, newTypeDecl)).Project.Solution;
    }

    private static bool IsVisibilityKind(SyntaxKind kind)
    {
        foreach (var k in VisibilityKinds)
        {
            if (k == kind) return true;
        }
        return false;
    }

    private static bool TryGetKeywordKind(string visibility, out SyntaxKind kind)
    {
        switch (visibility)
        {
            case "public":
                kind = SyntaxKind.PublicKeyword;
                return true;
            case "internal":
                kind = SyntaxKind.InternalKeyword;
                return true;
            case "private":
                kind = SyntaxKind.PrivateKeyword;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static string? Target(Diagnostic diagnostic)
    {
        return diagnostic.Properties.TryGetValue("visibility", out var v) && !string.IsNullOrEmpty(v)
            ? v
            : null;
    }
}
