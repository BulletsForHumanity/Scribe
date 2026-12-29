using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     One filter of a shape. A symbol that doesn't pass is skipped without a diagnostic.
/// </summary>
/// <param name="Passes">Whether the shape looks at the symbol.</param>
/// <param name="AnyOfTypes">
///     Metadata names of which a symbol has to use at least one to pass, or empty when the filter
///     doesn't depend on a type. A referenced assembly that knows none of them can be skipped.
/// </param>
/// <param name="Attribute">
///     Metadata name of the attribute that every passing symbol carries, if the filter asks for one.
/// </param>
/// <param name="Phrase">
///     What a message says after the kind of symbol, such as <c>with [Applies]</c>.
/// </param>
/// <param name="Ancestry">What a passing type inherits from, if the filter asks for that.</param>
/// <param name="Name">What the symbol's name has to match, so that syntax can rule a node out early.</param>
/// <param name="Part">The code that makes a symbol pass, without its type arguments.</param>
internal sealed record SymbolFilter(
    Func<ISymbol, Compilation, bool> Passes,
    ImmutableArray<string> AnyOfTypes,
    string? Attribute = null,
    string? Phrase = null,
    Ancestry? Ancestry = null,
    Regex? Name = null,
    Addition? Part = null)
{
    /// <summary>Every type that the filter names, also when it isn't needed to pass.</summary>
    public ImmutableArray<string> NamedTypes { get; init; } = AnyOfTypes;

    /// <summary>
    ///     Types of which a match has to use at least one, or empty when no filter names a type.
    /// </summary>
    public static ImmutableArray<string> FilterTypes(ImmutableArray<SymbolFilter> filters) =>
        filters.Select(static filter => filter.AnyOfTypes).FirstOrDefault(static names => !names.IsEmpty)
            is { IsDefault: false } names
                ? names
                : ImmutableArray<string>.Empty;

    /// <summary>
    ///     What every match inherits from, or <see langword="null"/> when no filter asks for that.
    /// </summary>
    public static Ancestry? AncestryOf(ImmutableArray<SymbolFilter> filters) =>
        filters.Select(static filter => filter.Ancestry).FirstOrDefault(static ancestry => ancestry is not null);

    public static SymbolFilter Where(Func<ISymbol, bool> predicate, string? phrase = null) =>
        Where((symbol, _) => predicate(symbol), phrase);

    public static SymbolFilter Where(Func<ISymbol, Compilation, bool> predicate, string? phrase = null) =>
        new(predicate, ImmutableArray<string>.Empty, Phrase: phrase);

    /// <summary>Whether a declaration's name leaves room for a match. Reads no symbols.</summary>
    public static bool MayMatch(ImmutableArray<SymbolFilter> filters, SyntaxNode node)
    {
        // The other names aren't written the way their symbols are called.
        var name = node switch
        {
            BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
            DelegateDeclarationSyntax type => type.Identifier.ValueText,
            MethodDeclarationSyntax { ExplicitInterfaceSpecifier: null } method => method.Identifier.ValueText,
            PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: null } property => property.Identifier.ValueText,
            VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
            _ => null,
        };
        return name is null || filters.All(filter => filter.Name?.IsMatch(name) != false);
    }

    public static SymbolFilter Named(Regex pattern) =>
        Where(symbol => pattern.IsMatch(symbol.Name), "named like '" + pattern + "'") with { Name = pattern };

    public static SymbolFilter InNamespace(Regex pattern) =>
        Where(
            symbol => pattern.IsMatch(
                symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : ""),
            "in a namespace like '" + pattern + "'");

    public static SymbolFilter Implementing(string metadataName) => new(
        (symbol, compilation) =>
        {
            var targets = MetadataName.Resolve(compilation, metadataName);
            return !targets.IsEmpty
                && ((INamedTypeSymbol)symbol).AllInterfaces.Any(iface =>
                    targets.Contains(iface.OriginalDefinition, SymbolEqualityComparer.Default));
        },
        ImmutableArray.Create(metadataName),
        Phrase: "implementing " + MetadataName.Short(metadataName),
        Ancestry: Ancestry.OfType(metadataName),
        Part: Addition.Of(AdditionKind.Interface, metadataName));

    public static SymbolFilter DerivedFrom(string metadataName) => new(
        (symbol, compilation) =>
        {
            var targets = MetadataName.Resolve(compilation, metadataName);
            for (var current = targets.IsEmpty ? null : ((INamedTypeSymbol)symbol).BaseType;
                current is not null;
                current = current.BaseType)
            {
                if (targets.Contains(current.OriginalDefinition, SymbolEqualityComparer.Default))
                {
                    return true;
                }
            }

            return false;
        },
        ImmutableArray.Create(metadataName),
        Phrase: "derived from " + MetadataName.Short(metadataName),
        Ancestry: Ancestry.OfType(metadataName),
        Part: Addition.Of(AdditionKind.BaseType, metadataName));

    /// <summary>Whether a type has a match of <paramref name="ancestor"/> among its base classes and interfaces.</summary>
    public static SymbolFilter InheritingFrom(TypeShape ancestor) => new(
        (symbol, compilation) => Ancestry.Of((INamedTypeSymbol)symbol)
            .Any(type => ancestor.Definition.AppliesTo(type, compilation)),
        ancestor.Definition.FilterTypes,
        Phrase: "inheriting from " + ancestor.Definition.DescribeOne(),
        Ancestry: Ancestry.Below(ancestor.Definition))
    {
        NamedTypes = ancestor.Definition.NamedTypes.ToImmutableArray(),
    };

    // Exact, unlike MetadataName.HasAttribute: Roslyn's attribute index, which ToProvider
    // uses, only knows metadata names, and the analyzer has to skip the same symbols.
    public static SymbolFilter WithAttribute(string metadataName) => new(
        (symbol, _) => symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass is { } attributeClass
            && metadataName.EndsWith(attributeClass.MetadataName, StringComparison.Ordinal)
            && string.Equals(MetadataName.Of(attributeClass), metadataName, StringComparison.Ordinal)),
        ImmutableArray.Create(metadataName),
        Attribute: metadataName,
        Phrase: "with [" + MetadataName.ShortAttribute(metadataName) + "]",
        Part: Addition.Of(AdditionKind.Attribute, metadataName));

    public static SymbolFilter OfType(Func<ISymbol, ITypeSymbol> typeOf, string typeName) =>
        Where(
            symbol => MetadataName.MatchesType(typeOf(symbol), typeName),
            "of type " + MetadataName.Short(typeName));

    /// <summary>Whether a symbol sits directly inside a match of <paramref name="owner"/>.</summary>
    public static SymbolFilter InsideOf(Shape owner) => new(
        (symbol, compilation) =>
            (symbol is IParameterSymbol or ITypeParameterSymbol ? symbol.ContainingSymbol : symbol.ContainingType)
                is { } container
            && owner.Definition.AppliesTo(container, compilation),
        owner.Definition.FilterTypes,
        Phrase: "in " + owner.Definition.DescribeOne())
    {
        NamedTypes = owner.Definition.NamedTypes.ToImmutableArray(),
    };

    public static SymbolFilter AnyOf(ImmutableArray<ImmutableArray<SymbolFilter>> alternatives)
    {
        // Only useful to narrow the search when every alternative names a type.
        var types = alternatives.Select(FilterTypes).ToList();
        return new SymbolFilter(
            (symbol, compilation) => alternatives.Any(filters =>
                filters.All(filter => filter.Passes(symbol, compilation))),
            types.Any(static names => names.IsEmpty)
                ? ImmutableArray<string>.Empty
                : types.SelectMany(static names => names).Distinct().ToImmutableArray(),
            Ancestry: Ancestry.AnyOf(alternatives.Select(AncestryOf)))
        {
            NamedTypes = alternatives.SelectMany(static filters => filters)
                .SelectMany(static filter => filter.NamedTypes).ToImmutableArray(),
        };
    }
}
