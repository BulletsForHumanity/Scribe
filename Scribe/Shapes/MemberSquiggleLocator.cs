using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Shapes;

/// <summary><see cref="SquiggleLocator"/> for members and parameters.</summary>
internal static class MemberSquiggleLocator
{
    public static Location Resolve(ISymbol symbol, SquiggleAt anchor, CancellationToken ct)
    {
        var primary = DeterministicLocations.PrimaryReference(symbol);
        if (primary is null)
        {
            return DeterministicLocations.PrimaryLocationOrNone(symbol);
        }

        var node = primary.GetSyntax(ct);
        return anchor switch
        {
            SquiggleAt.EntireDeclaration => node.GetLocation(),
            SquiggleAt.TypeAnnotation => TypeAnnotationLocation(node) ?? node.GetLocation(),
            SquiggleAt.AttributeList => FirstAttributeLocation(node) ?? IdentifierLocation(node) ?? node.GetLocation(),
            SquiggleAt.ModifierList => ModifierListLocation(node) ?? IdentifierLocation(node) ?? node.GetLocation(),
            _ => IdentifierLocation(node) ?? node.GetLocation(),
        };
    }

    private static Location? IdentifierLocation(SyntaxNode node) => node switch
    {
        PropertyDeclarationSyntax p => p.Identifier.GetLocation(),
        FieldDeclarationSyntax f => f.Declaration.Variables.FirstOrDefault()?.Identifier.GetLocation(),
        EventFieldDeclarationSyntax ef => ef.Declaration.Variables.FirstOrDefault()?.Identifier.GetLocation(),
        EventDeclarationSyntax e => e.Identifier.GetLocation(),
        MethodDeclarationSyntax m => m.Identifier.GetLocation(),
        ConstructorDeclarationSyntax c => c.Identifier.GetLocation(),
        DestructorDeclarationSyntax d => d.Identifier.GetLocation(),
        IndexerDeclarationSyntax ix => ix.ThisKeyword.GetLocation(),
        OperatorDeclarationSyntax op => op.OperatorToken.GetLocation(),
        ConversionOperatorDeclarationSyntax co => co.Type.GetLocation(),
        TypeDeclarationSyntax t => t.Identifier.GetLocation(),
        DelegateDeclarationSyntax del => del.Identifier.GetLocation(),
        EnumMemberDeclarationSyntax em => em.Identifier.GetLocation(),
        VariableDeclaratorSyntax v => v.Identifier.GetLocation(),
        ParameterSyntax p => p.Identifier.GetLocation(),
        TypeParameterSyntax tp => tp.Identifier.GetLocation(),
        _ => null,
    };

    private static Location? TypeAnnotationLocation(SyntaxNode node) => node switch
    {
        PropertyDeclarationSyntax p => p.Type.GetLocation(),
        FieldDeclarationSyntax f => f.Declaration.Type.GetLocation(),
        EventFieldDeclarationSyntax ef => ef.Declaration.Type.GetLocation(),
        EventDeclarationSyntax e => e.Type.GetLocation(),
        MethodDeclarationSyntax m => m.ReturnType.GetLocation(),
        IndexerDeclarationSyntax ix => ix.Type.GetLocation(),
        OperatorDeclarationSyntax op => op.ReturnType.GetLocation(),
        ConversionOperatorDeclarationSyntax co => co.Type.GetLocation(),
        DelegateDeclarationSyntax del => del.ReturnType.GetLocation(),
        VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax v } => v.Type.GetLocation(),
        ParameterSyntax { Type: { } type } => type.GetLocation(),
        _ => null,
    };

    private static Location? FirstAttributeLocation(SyntaxNode node) => Declaration(node) switch
    {
        MemberDeclarationSyntax m => m.AttributeLists.FirstOrDefault()?.GetLocation(),
        BaseParameterSyntax p => p.AttributeLists.FirstOrDefault()?.GetLocation(),
        TypeParameterSyntax tp => tp.AttributeLists.FirstOrDefault()?.GetLocation(),
        _ => null,
    };

    // A field's symbol points at its name, below the declaration with the modifiers and attributes.
    private static SyntaxNode Declaration(SyntaxNode node) =>
        node is VariableDeclaratorSyntax { Parent.Parent: MemberDeclarationSyntax declaration } ? declaration : node;

    private static Location? ModifierListLocation(SyntaxNode node)
    {
        var modifiers = Declaration(node) switch
        {
            BaseMethodDeclarationSyntax bm => bm.Modifiers,
            BasePropertyDeclarationSyntax bp => bp.Modifiers,
            BaseFieldDeclarationSyntax bf => bf.Modifiers,
            BaseTypeDeclarationSyntax bt => bt.Modifiers,
            DelegateDeclarationSyntax dd => dd.Modifiers,
            BaseParameterSyntax p => p.Modifiers,
            _ => default,
        };

        if (modifiers.Count == 0)
        {
            return null;
        }

        var first = modifiers.First();
        var last = modifiers.Last();
        var span = Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(first.Span.Start, last.Span.End);
        return Location.Create(first.SyntaxTree!, span);
    }
}
