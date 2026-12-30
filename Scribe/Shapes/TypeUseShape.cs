using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe;

/// <summary>One place that names a type.</summary>
public sealed class TypeUse
{
    internal TypeUse(INamedTypeSymbol type, TypeSyntax syntax)
    {
        Type = type;
        Syntax = syntax;
    }

    /// <summary>The type, with its type arguments. For <c>typeof(List&lt;&gt;)</c>, it is the type as declared.</summary>
    public INamedTypeSymbol Type { get; }

    /// <summary>
    ///     The name as it is written, without the namespace in front of it: <see cref="GenericNameSyntax"/> with type
    ///     arguments, <see cref="PredefinedTypeSyntax"/> for a keyword such as <c>string</c>, or
    ///     <see cref="IdentifierNameSyntax"/>, which is also what an alias looks like.
    /// </summary>
    public TypeSyntax Syntax { get; }
}

/// <summary>Describes places that name a type, wherever that is.</summary>
/// <remarks>
///     Every name counts for itself: <c>List&lt;Order&gt;</c> uses <c>List</c> and <c>Order</c>. So does an alias for
///     it, wherever the alias is used. Documentation comments don't count.
/// </remarks>
public sealed class TypeUseShape : UsageShape<TypeUse, TypeUseShape>
{
    private static readonly ConditionalWeakTable<Compilation, HashSet<string>> s_aliases = new();

    // What a keyword stands for: string is also written String.
    private static readonly Dictionary<SyntaxKind, string> s_keywords = new()
    {
        [SyntaxKind.BoolKeyword] = nameof(Boolean),
        [SyntaxKind.ByteKeyword] = nameof(Byte),
        [SyntaxKind.SByteKeyword] = nameof(SByte),
        [SyntaxKind.ShortKeyword] = nameof(Int16),
        [SyntaxKind.UShortKeyword] = nameof(UInt16),
        [SyntaxKind.IntKeyword] = nameof(Int32),
        [SyntaxKind.UIntKeyword] = nameof(UInt32),
        [SyntaxKind.LongKeyword] = nameof(Int64),
        [SyntaxKind.ULongKeyword] = nameof(UInt64),
        [SyntaxKind.FloatKeyword] = nameof(Single),
        [SyntaxKind.DoubleKeyword] = nameof(Double),
        [SyntaxKind.DecimalKeyword] = nameof(Decimal),
        [SyntaxKind.CharKeyword] = nameof(Char),
        [SyntaxKind.StringKeyword] = nameof(String),
        [SyntaxKind.ObjectKeyword] = nameof(Object),
    };

    // One for all rules, so that they can share what they find out about a name.
    private static readonly UsageSyntax s_anyName = SyntaxFor(names: null);

    internal TypeUseShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "used";

    private protected override TypeUseShape Create(UsageRules rules) => new(rules);

    internal static UsageRules RulesOf(Assembly author) =>
        UsageRules.For([], static _ => true, author) with { Syntax = s_anyName };

    /// <summary>Look only at types that match <paramref name="type"/>. Only its filters count.</summary>
    /// <remarks>
    ///     This has to find out what every name in the code means. <see cref="Of(string, string[])"/> is faster, because
    ///     it can skip other names.
    /// </remarks>
    public TypeUseShape Of(TypeShape type)
    {
        var definition = (type ?? throw new ArgumentNullException(nameof(type))).Definition;
        var matches = new RememberedMatches(definition);
        return With(usage => matches.Contain(usage.Target!.OriginalDefinition, usage.Compilation), definition.NamedTypes);
    }

    /// <summary>Look only at exactly these types. Types derived from them don't count.</summary>
    /// <param name="typeName">CLR metadata name. A generic type needs its arity (<c>Ns.Page`1</c>).</param>
    /// <param name="otherTypeNames">More types. Any of them will do.</param>
    public TypeUseShape Of(string typeName, params string[] otherTypeNames)
    {
        string[] names = [Shape.ValidName(typeName), .. (otherTypeNames ?? []).Select(Shape.ValidName)];
        var shape = With(usage => names.Any(name => MetadataName.Matches(usage.Target!, name)), names);
        return names.All(IsWrittenLikeItsName)
            ? shape.Create(shape.Rules with { Syntax = SyntaxFor(names.Select(MetadataName.Short).ToImmutableHashSet()) })
            : shape;
    }

    // "string" is also written String, and "Shop.Page<int>" has no short name to compare with.
    private static bool IsWrittenLikeItsName(string name) =>
        name.IndexOfAny(['<', '(', '?', '[']) < 0 && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None;

    private static UsageSyntax SyntaxFor(ImmutableHashSet<string>? names)
    {
        var kinds = ImmutableArray.Create(SyntaxKind.IdentifierName, SyntaxKind.GenericName);
        return new(names?.Overlaps(s_keywords.Values) == false ? kinds : kinds.Add(SyntaxKind.PredefinedType), context => Read(context, names));
    }

    private static IEnumerable<Usage> Read(SyntaxNodeAnalysisContext context, ImmutableHashSet<string>? names)
    {
        var name = (TypeSyntax)context.Node;
        if ((names is not null && !IsOneOf(name, names, context.Compilation, context.CancellationToken))
            || !CanNameType(name))
        {
            return [];
        }

        return TypesOf(name, context.SemanticModel, context.CancellationToken).Select(type => new NamedType(
            new TypeUse(type, name),
            context.Compilation,
            context.ContainingSymbol ?? context.Compilation.GlobalNamespace,
            context.CancellationToken));
    }

    // What the position alone rules out, so that nobody has to look up what the name means.
    internal static bool CanNameType(TypeSyntax name) =>
        name switch
        {
            PredefinedTypeSyntax keyword => !keyword.Keyword.IsKind(SyntaxKind.VoidKeyword),
            { IsVar: true } => false,
            _ => name.Parent switch
            {
                NameColonSyntax or NameEqualsSyntax or InvocationExpressionSyntax => false,
                MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } access when access.Name == name => false,
                _ => true,
            },
        }
        && !name.IsPartOfStructuredTrivia();

    private static bool IsOneOf(TypeSyntax name, ImmutableHashSet<string> names, Compilation compilation, CancellationToken cancellation)
    {
        if (name is not SimpleNameSyntax simple)
        {
            return name is PredefinedTypeSyntax keyword && s_keywords.TryGetValue(keyword.Keyword.Kind(), out var meant) && names.Contains(meant);
        }

        var text = simple.Identifier.ValueText;
        return names.Contains(text)
            || (name.Parent is AttributeSyntax or QualifiedNameSyntax { Parent: AttributeSyntax } && names.Contains(text + "Attribute"))
            || (text == "nint" && names.Contains(nameof(IntPtr)))
            || (text == "nuint" && names.Contains(nameof(UIntPtr)))
            || IsAlias(text, compilation, cancellation);
    }

    private static bool IsAlias(string text, Compilation compilation, CancellationToken cancellation) =>
        s_aliases.GetValue(compilation, found => AliasesIn(found, cancellation)).Contains(text);

    private static HashSet<string> AliasesIn(Compilation compilation, CancellationToken cancellation) =>
        new(compilation.SyntaxTrees
            .Select(tree => tree.GetRoot(cancellation))
            .OfType<CompilationUnitSyntax>()
            .SelectMany(static file => file.Usings.Concat(file.Members.SelectMany(UsingsIn)))
            .Select(static directive => directive.Alias?.Name.Identifier.ValueText)
            .OfType<string>());

    private static IEnumerable<UsingDirectiveSyntax> UsingsIn(MemberDeclarationSyntax member) =>
        member is BaseNamespaceDeclarationSyntax space ? space.Usings.Concat(space.Members.SelectMany(UsingsIn)) : [];

    /// <summary>
    ///     The types that <paramref name="name"/> stands for: one, or for an alias such as <c>using Orders =
    ///     List&lt;Order&gt;</c> every type that is named in it, each once.
    /// </summary>
    internal static IReadOnlyList<INamedTypeSymbol> TypesOf(TypeSyntax name, SemanticModel model, CancellationToken cancellation) =>
        TypesOf(name, model.GetSymbolInfo(name, cancellation).Symbol, model, cancellation);

    // For a caller that has looked up already what the name means.
    internal static IReadOnlyList<INamedTypeSymbol> TypesOf(
        TypeSyntax name, ISymbol? symbol, SemanticModel model, CancellationToken cancellation) =>
        name is IdentifierNameSyntax identifier
        && IsAlias(identifier.Identifier.ValueText, model.Compilation, cancellation)
        && model.GetAliasInfo(identifier, cancellation)?.Target is ITypeSymbol aliased
            ? NamedIn(aliased).Where(static type => type is { TypeKind: not TypeKind.Error, SpecialType: not SpecialType.System_Void })
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToList()
            : TypeOf(symbol) is { } type ? [type] : [];

    // A tuple, an array and a question mark are written without a name.
    private static IEnumerable<INamedTypeSymbol> NamedIn(ITypeSymbol type) =>
        type switch
        {
            IArrayTypeSymbol array => NamedIn(array.ElementType),
            IPointerTypeSymbol pointer => NamedIn(pointer.PointedAtType),
            IFunctionPointerTypeSymbol { Signature: var signature } =>
                signature.Parameters.Select(static parameter => parameter.Type).Append(signature.ReturnType).SelectMany(NamedIn),
            INamedTypeSymbol { IsTupleType: true } tuple => tuple.TupleElements.SelectMany(static element => NamedIn(element.Type)),
            INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable => NamedIn(nullable.TypeArguments[0]),
            INamedTypeSymbol named => named.TypeArguments.Append(named.ContainingType).OfType<ITypeSymbol>().SelectMany(NamedIn).Prepend(named),
            _ => [],
        };

    private static INamedTypeSymbol? TypeOf(ISymbol? symbol)
    {
        var type = symbol switch
        {
            INamedTypeSymbol named => named,
            // [Table] names the constructor.
            IMethodSymbol { MethodKind: MethodKind.Constructor } constructor => constructor.ContainingType,
            _ => null,
        };
        return type switch
        {
            { TypeKind: TypeKind.Error } => null,
            { IsUnboundGenericType: true } => type.OriginalDefinition,
            _ => type,
        };
    }

    private sealed class NamedType(TypeUse use, Compilation compilation, ISymbol container, CancellationToken cancellation)
        : Usage(compilation, container, cancellation)
    {
        public override object Subject => use;

        public override INamedTypeSymbol Target => use.Type;

        public override string Name => use.Type.Name;

        public override string Owner => use.Type.ContainingType?.Name ?? "";

        public override Location Location => use.Syntax.GetLocation();
    }
}
