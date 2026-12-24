using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Scribe.Shapes;

internal static class TypeKindFacts
{
    private static readonly (TypeKinds Kind, string Keyword)[] s_keywords =
    [
        (TypeKinds.Class, "class"),
        (TypeKinds.Record, "record"),
        (TypeKinds.Struct, "struct"),
        (TypeKinds.RecordStruct, "record struct"),
        (TypeKinds.Interface, "interface"),
        (TypeKinds.Enum, "enum"),
        (TypeKinds.Delegate, "delegate"),
    ];

    public static TypeKinds KindOf(INamedTypeSymbol symbol) =>
        symbol.TypeKind switch
        {
            TypeKind.Class => symbol.IsRecord ? TypeKinds.Record : TypeKinds.Class,
            TypeKind.Struct => symbol.IsRecord ? TypeKinds.RecordStruct : TypeKinds.Struct,
            TypeKind.Interface => TypeKinds.Interface,
            TypeKind.Enum => TypeKinds.Enum,
            TypeKind.Delegate => TypeKinds.Delegate,
            _ => TypeKinds.None,
        };

    /// <summary>The kind a node declares, or <see cref="TypeKinds.None"/> when it declares no type.</summary>
    public static TypeKinds KindOf(SyntaxNode node) =>
        node.Kind() switch
        {
            SyntaxKind.ClassDeclaration => TypeKinds.Class,
            SyntaxKind.RecordDeclaration => TypeKinds.Record,
            SyntaxKind.StructDeclaration => TypeKinds.Struct,
            SyntaxKind.RecordStructDeclaration => TypeKinds.RecordStruct,
            SyntaxKind.InterfaceDeclaration => TypeKinds.Interface,
            SyntaxKind.EnumDeclaration => TypeKinds.Enum,
            SyntaxKind.DelegateDeclaration => TypeKinds.Delegate,
            _ => TypeKinds.None,
        };

    /// <summary>The C# keywords of <paramref name="kinds"/>, such as <c>class or record</c>.</summary>
    public static string Describe(TypeKinds kinds) =>
        string.Join(
            " or ",
            s_keywords.Where(entry => (kinds & entry.Kind) != 0).Select(static entry => entry.Keyword));
}
