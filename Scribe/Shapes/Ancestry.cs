using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     What a type has to inherit from to pass a filter: one of some named types, or any type with one of some
///     attributes. <see cref="BaseListIndex"/> finds candidates from it without looking at every type.
/// </summary>
/// <param name="Types">Metadata names of base classes and interfaces.</param>
/// <param name="Attributes">Metadata names of attributes on a base class or interface.</param>
internal sealed record Ancestry(ImmutableArray<string> Types, ImmutableArray<string> Attributes)
{
    /// <summary>Every name in here. An assembly that knows none of them has no match.</summary>
    public ImmutableArray<string> Names => Types.AddRange(Attributes);

    /// <summary>Whether <see cref="BaseListIndex"/> finds every type with these ancestors.</summary>
    public bool CanBeFound => Names.All(BaseListIndex.CanFind);

    public static Ancestry OfType(string metadataName) =>
        new(ImmutableArray.Create(metadataName), ImmutableArray<string>.Empty);

    /// <summary>
    ///     What everything below a match of <paramref name="shape"/> inherits from, or <see langword="null"/> when
    ///     its filters name neither an attribute nor a base type.
    /// </summary>
    public static Ancestry? Below(ShapeDefinition shape) =>
        shape.Attribute is { } attribute
            ? new(ImmutableArray<string>.Empty, ImmutableArray.Create(attribute))
            : shape.Ancestry;

    /// <summary>Any of several, or <see langword="null"/> when one of them is unknown.</summary>
    public static Ancestry? AnyOf(IEnumerable<Ancestry?> alternatives)
    {
        var all = alternatives.ToList();
        return all.Contains(null)
            ? null
            : new(
                all.SelectMany(static one => one!.Types).Distinct().ToImmutableArray(),
                all.SelectMany(static one => one!.Attributes).Distinct().ToImmutableArray());
    }

    /// <summary>Every base class and interface of <paramref name="type"/>, without type arguments, each once.</summary>
    public static IEnumerable<INamedTypeSymbol> Of(INamedTypeSymbol type) =>
        BaseClasses(type).Concat(type.AllInterfaces)
            .Select(static ancestor => ancestor.OriginalDefinition)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    private static IEnumerable<INamedTypeSymbol> BaseClasses(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }
}
