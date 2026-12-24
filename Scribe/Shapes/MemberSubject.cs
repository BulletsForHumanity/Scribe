using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Shapes;

/// <summary>One kind of symbol that a type or a method contains, and how to find it.</summary>
/// <param name="Noun">What messages call it.</param>
/// <param name="Kinds">What an analyzer registers for: the symbol itself, or what contains it.</param>
/// <param name="Includes">Whether a symbol is of this kind.</param>
/// <param name="MatchesNode">Whether a syntax node declares one.</param>
/// <param name="CanUseAttributeIndex">
///     Whether the compiler's attribute index knows every declaration. It misses attributes with a
///     target, such as <c>[property: …]</c> on a record's parameter.
/// </param>
internal sealed record MemberSubject(
    string Noun,
    ImmutableArray<SymbolKind> Kinds,
    Func<ISymbol, bool> Includes,
    Func<SyntaxNode, bool> MatchesNode,
    bool CanUseAttributeIndex = true)
{
    public static MemberSubject Methods { get; } = new(
        "method",
        ImmutableArray.Create(SymbolKind.Method),
        static symbol => symbol is IMethodSymbol
        {
            MethodKind: MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation,
        },
        static node => node is MethodDeclarationSyntax);

    public static MemberSubject Constructors { get; } = new(
        "constructor",
        ImmutableArray.Create(SymbolKind.Method),
        static symbol => symbol is IMethodSymbol
        {
            MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor,
        },
        static node => node is ConstructorDeclarationSyntax or TypeDeclarationSyntax { ParameterList: not null },
        CanUseAttributeIndex: false);

    public static MemberSubject Operators { get; } = new(
        "operator",
        ImmutableArray.Create(SymbolKind.Method),
        static symbol => symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator },
        static node => node is OperatorDeclarationSyntax);

    public static MemberSubject Conversions { get; } = new(
        "conversion",
        ImmutableArray.Create(SymbolKind.Method),
        static symbol => symbol is IMethodSymbol { MethodKind: MethodKind.Conversion },
        static node => node is ConversionOperatorDeclarationSyntax);

    public static MemberSubject Properties { get; } = new(
        "property",
        ImmutableArray.Create(SymbolKind.Property),
        static symbol => symbol is IPropertySymbol { IsIndexer: false },
        static node => node is PropertyDeclarationSyntax
            or ParameterSyntax { Parent.Parent: RecordDeclarationSyntax },
        CanUseAttributeIndex: false);

    public static MemberSubject Indexers { get; } = new(
        "indexer",
        ImmutableArray.Create(SymbolKind.Property),
        static symbol => symbol is IPropertySymbol { IsIndexer: true },
        static node => node is IndexerDeclarationSyntax);

    public static MemberSubject Fields { get; } = new(
        "field",
        ImmutableArray.Create(SymbolKind.Field),
        static symbol => symbol is IFieldSymbol { ContainingType.TypeKind: not TypeKind.Enum },
        static node => node is VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax });

    public static MemberSubject EnumMembers { get; } = new(
        "enum member",
        ImmutableArray.Create(SymbolKind.Field),
        static symbol => symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum },
        static node => node is EnumMemberDeclarationSyntax);

    public static MemberSubject Events { get; } = new(
        "event",
        ImmutableArray.Create(SymbolKind.Event),
        static symbol => symbol is IEventSymbol,
        static node => node is EventDeclarationSyntax
            or VariableDeclaratorSyntax { Parent.Parent: EventFieldDeclarationSyntax });

    // Lambdas and local functions have parameters too, but live inside a body.
    public static MemberSubject Parameters { get; } = new(
        "parameter",
        ImmutableArray.Create(SymbolKind.Method, SymbolKind.Property, SymbolKind.NamedType),
        static symbol => symbol is IParameterSymbol,
        static node => node is ParameterSyntax { Parent.Parent: MemberDeclarationSyntax });

    public static MemberSubject TypeParameters { get; } = new(
        "type parameter",
        ImmutableArray.Create(SymbolKind.Method, SymbolKind.NamedType),
        static symbol => symbol is ITypeParameterSymbol,
        static node => node is TypeParameterSyntax { Parent.Parent: MemberDeclarationSyntax });

    public static MemberSubject Members { get; } = new(
        "member",
        ImmutableArray.Create(SymbolKind.Method, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event),
        static symbol => symbol is IPropertySymbol or IFieldSymbol or IEventSymbol
            or IMethodSymbol { AssociatedSymbol: null },
        static node => node is BaseMethodDeclarationSyntax or EnumMemberDeclarationSyntax
            || Properties!.MatchesNode(node) || Indexers!.MatchesNode(node) || Constructors!.MatchesNode(node)
            || Fields!.MatchesNode(node) || Events!.MatchesNode(node),
        CanUseAttributeIndex: false);

    private bool IsInsideMember => this == Parameters || this == TypeParameters;

    /// <summary>What an analyzer looks at when the compiler hands it <paramref name="registered"/>.</summary>
    public IEnumerable<ISymbol> SymbolsIn(ISymbol registered) =>
        IsInsideMember ? PartsOf(registered) ?? [] : [registered];

    /// <summary>Everything of this kind in a type, including the parameters of its members.</summary>
    public IEnumerable<ISymbol> SymbolsOf(INamedTypeSymbol type) =>
        IsInsideMember
            ? PartsOf(type)!.Concat(type.GetMembers().SelectMany(member => PartsOf(member) ?? []))
            : PartsOf(type)!;

    /// <summary>
    ///     The symbols of this kind that <paramref name="owner"/> declares, or <see langword="null"/>
    ///     when it can't declare any.
    /// </summary>
    public IEnumerable<ISymbol>? PartsOf(ISymbol owner)
    {
        IEnumerable<ISymbol>? parts = owner switch
        {
            INamedTypeSymbol type when this == TypeParameters => type.TypeParameters,
            INamedTypeSymbol type when this == Parameters => type.DelegateInvokeMethod?.Parameters.AsEnumerable() ?? [],
            INamedTypeSymbol type => type.GetMembers(),
            IMethodSymbol { AssociatedSymbol: not null } => [],
            IMethodSymbol method when this == TypeParameters => method.TypeParameters,
            IMethodSymbol method when this == Parameters => method.Parameters,
            IPropertySymbol property when this == Parameters => property.Parameters,
            _ => null,
        };
        return parts?.Where(IsDeclared);
    }

    /// <summary>
    ///     Whether <paramref name="symbol"/> is of this kind and written by a person. For a partial
    ///     member that is the declaration without a body, so each member counts once.
    /// </summary>
    public bool IsDeclared(ISymbol symbol) =>
        Includes(symbol) && !symbol.IsImplicitlyDeclared && ReferenceEquals(Definition(symbol), symbol);

    /// <summary>The symbol that <paramref name="node"/> declares.</summary>
    public ISymbol? SymbolOf(SyntaxNode node, SemanticModel model, CancellationToken ct)
    {
        var declared = model.GetDeclaredSymbol(node, ct);
        if (declared is null)
        {
            return null;
        }

        if (Includes(declared))
        {
            return Definition(declared);
        }

        // One node can declare two symbols: a type and its primary constructor, or a record's
        // parameter and its property.
        var owner = declared as INamedTypeSymbol ?? declared.ContainingType;
        return owner?.GetMembers().FirstOrDefault(member =>
            Includes(member)
            && member.DeclaringSyntaxReferences.Any(reference =>
                reference.SyntaxTree == node.SyntaxTree && reference.Span == node.Span));
    }

    private static ISymbol Definition(ISymbol symbol) =>
        symbol switch
        {
            IMethodSymbol { PartialDefinitionPart: { } definition } => definition,
            IPropertySymbol or IEventSymbol => PartialMembers.Definition(symbol),
            IParameterSymbol { ContainingSymbol: IMethodSymbol { PartialDefinitionPart: { } method } } parameter =>
                method.Parameters[parameter.Ordinal],
            IParameterSymbol { ContainingSymbol: IPropertySymbol property } parameter =>
                ((IPropertySymbol)PartialMembers.Definition(property)).Parameters[parameter.Ordinal],
            ITypeParameterSymbol { DeclaringMethod.PartialDefinitionPart: { } method } parameter =>
                method.TypeParameters[parameter.Ordinal],
            _ => symbol,
        };
}
