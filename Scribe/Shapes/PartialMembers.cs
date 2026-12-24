using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Shapes;

/// <summary>
///     Partial properties and events. Roslyn's own members for them are newer than the version that Scribe
///     supports, so this reads the modifier, and relies on a type listing only the defining part of a member.
/// </summary>
internal static class PartialMembers
{
    public static bool IsPartial(ISymbol member) =>
        member.DeclaringSyntaxReferences.Any(static reference =>
        {
            var node = reference.GetSyntax();
            var declaration = node as MemberDeclarationSyntax ?? node.Parent?.Parent as EventFieldDeclarationSyntax;
            return declaration is not null && declaration.Modifiers.Any(SyntaxKind.PartialKeyword);
        });

    /// <summary>The defining part of <paramref name="member"/>, or the member itself.</summary>
    public static ISymbol Definition(ISymbol member)
    {
        if (!IsPartial(member) || member.ContainingType is not { } owner)
        {
            return member;
        }

        var listed = owner.GetMembers(member.Name);
        return listed.Contains(member)
            ? member
            : listed.FirstOrDefault(other => other.Kind == member.Kind && HasSameParameters(other, member)) ?? member;
    }

    private static bool HasSameParameters(ISymbol left, ISymbol right) =>
        left is not IPropertySymbol { Parameters: var first }
        || right is not IPropertySymbol { Parameters: var second }
        || first.Select(static parameter => parameter.Type)
            .SequenceEqual(second.Select(static parameter => parameter.Type), SymbolEqualityComparer.Default);
}
