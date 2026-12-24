using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>
///     The immutable rules of one shape: which types it looks at and what it checks.
/// </summary>
internal sealed record ShapeRules(
    TypeKinds Kinds,
    ImmutableArray<ShapeCheck> Checks,
    ImmutableArray<SymbolFilter> Filters)
{
    /// <summary>What replaces <c>SCRIBE</c> in default IDs, or <see langword="null"/>.</summary>
    public string? FirstRuleId { get; init; }

    /// <summary>Rules that look at every type and check nothing.</summary>
    public static ShapeRules Empty { get; } = new(
        TypeKinds.All,
        ImmutableArray<ShapeCheck>.Empty,
        ImmutableArray<SymbolFilter>.Empty);

    /// <summary>The attribute that every matching type carries, if a filter asks for one.</summary>
    public string? Attribute =>
        Filters.Select(static filter => filter.Attribute).FirstOrDefault(static name => name is not null);

    /// <summary>
    ///     Types of which a matching type has to use at least one, or empty when no filter names a type.
    /// </summary>
    public ImmutableArray<string> MarkerTypes => SymbolFilter.MarkerTypes(Filters);

    public bool MatchesNode(SyntaxNode node) =>
        (Kinds & TypeKindFacts.KindOf(node)) != 0 && SymbolFilter.MayMatch(Filters, node);

    /// <summary>Whether <paramref name="symbol"/> has the right kind and passes every filter.</summary>
    public bool Matches(INamedTypeSymbol symbol, Compilation compilation) =>
        (Kinds & TypeKindFacts.KindOf(symbol)) != 0
        && Filters.All(filter => filter.Passes(symbol, compilation));
}
