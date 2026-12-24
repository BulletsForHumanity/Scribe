using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

// Types declared in referenced projects and packages.
public sealed partial class Shape<TModel>
{
    /// <summary>
    ///     Produce the models of matching types in referenced projects and packages, without the
    ///     compilation's own types. Runs again when a reference changes, not on every edit.
    /// </summary>
    /// <remarks>
    ///     <para>The shape needs an <c>Implementing</c>, <c>DerivedFrom</c> or <c>WithAttribute</c> marker.
    ///     Assemblies that don't use the named type, directly or through another reference, are skipped, which keeps
    ///     this from walking the whole framework.</para>
    ///     <para>Only types that this compilation can access are included. Checks don't run, because
    ///     the referenced project reports its own violations.</para>
    ///     <para>In <c>Select</c>, <see cref="ShapeMatch{TSymbol}.SemanticModel"/> is
    ///     <see langword="null"/>. Don't read <see cref="Compilation.Assembly"/> there: an edit to it
    ///     doesn't run this again.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The shape has no such marker.</exception>
    public IncrementalValueProvider<EquatableArray<TModel>> ToReferencedProvider(
        IncrementalGeneratorInitializationContext context)
    {
        var markers = Definition.MarkerTypes;
        if (markers.IsEmpty)
        {
            throw new InvalidOperationException(
                "A shape needs an Implementing, DerivedFrom or WithAttribute marker to read referenced projects.");
        }

        return context.CompilationProvider
            .WithComparer(ReferenceSetComparer.Instance)
            .Select((compilation, ct) => ReferencedModels(compilation, markers, ct));
    }

    private EquatableArray<TModel> ReferencedModels(
        Compilation compilation, ImmutableArray<string> markerNames, CancellationToken ct)
    {
        var models = new List<TModel>();
        ReferencedTypes.Visit(
            compilation,
            markerNames,
            type => models.AddRange(Definition.SymbolsOf(type)
                .Where(symbol =>
                    Definition.AppliesTo(symbol, compilation)
                    && compilation.IsSymbolAccessibleWithin(Accessible(symbol), compilation.Assembly))
                .Select(symbol => CreateModel(symbol, semanticModel: null, compilation, ct))),
            ct);
        return EquatableArray.From(models.Distinct());
    }

    // A parameter has no accessibility of its own.
    private static ISymbol Accessible(ISymbol symbol) =>
        symbol is IParameterSymbol or ITypeParameterSymbol ? symbol.ContainingSymbol : symbol;
}
