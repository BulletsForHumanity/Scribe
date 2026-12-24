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
    ///     <para>The shape needs an <c>Implementing</c> or <c>WithAttribute</c> filter. Assemblies that
    ///     don't use the named type, directly or through another reference, are skipped, which keeps
    ///     this from walking the whole framework.</para>
    ///     <para>Only types that this compilation can access are included. Checks don't run, because
    ///     the referenced project reports its own violations.</para>
    ///     <para>In the etch callback, <see cref="ShapeEtchContext.SemanticModel"/> is
    ///     <see langword="null"/>. Don't read <see cref="Compilation.Assembly"/> there: an edit to it
    ///     doesn't run this again.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The shape has neither filter.</exception>
    public IncrementalValueProvider<EquatableArray<TModel>> ToReferencedModelProvider(
        IncrementalGeneratorInitializationContext context)
    {
        if ((_interfaceFilter ?? _attributeFilter) is not { } marker)
        {
            throw new InvalidOperationException(
                "A shape needs an Implementing or WithAttribute filter to read referenced projects.");
        }

        return context.CompilationProvider
            .WithComparer(ReferenceSetComparer.Instance)
            .Select((compilation, ct) => ReferencedModels(compilation, marker, ct));
    }

    /// <summary>
    ///     Produce the models of every matching type, from referenced projects first and then from this
    ///     compilation, without duplicates. Combines <see cref="ToReferencedModelProvider"/> and
    ///     <see cref="ToModelProvider"/>.
    /// </summary>
    /// <remarks>Types of this compilation are included even when they violate a check.</remarks>
    /// <exception cref="InvalidOperationException">The shape has neither filter.</exception>
    public IncrementalValueProvider<EquatableArray<TModel>> ToAllModelsProvider(
        IncrementalGeneratorInitializationContext context) =>
        ToReferencedModelProvider(context)
            .Combine(ToModelProvider(context).Collect())
            .Select(static (models, _) => EquatableArray.From(models.Left.Concat(models.Right).Distinct()));

    private EquatableArray<TModel> ReferencedModels(
        Compilation compilation, string marker, CancellationToken ct)
    {
        var markers = MetadataName.Resolve(compilation, marker);
        if (markers.IsEmpty)
        {
            return EquatableArray<TModel>.Empty;
        }

        var usesMarker = new Dictionary<IAssemblySymbol, bool>(SymbolEqualityComparer.Default);
        foreach (var type in markers)
        {
            usesMarker[type.ContainingAssembly] = true;
        }

        var models = new List<TModel>();
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (!Uses(assembly, usesMarker))
            {
                continue;
            }

            NamespaceWalker.Walk(
                assembly.GlobalNamespace,
                type =>
                {
                    if (AppliesTo(type, compilation)
                        && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
                    {
                        models.Add(EtchModel(type, semanticModel: null, compilation, ct));
                    }
                },
                ct);
        }

        return EquatableArray.From(models.Distinct());
    }

    // Through other assemblies too: metadata only lists what an assembly names itself, and a type can
    // get the marker from a base class somewhere else.
    private static bool Uses(IAssemblySymbol assembly, Dictionary<IAssemblySymbol, bool> known)
    {
        if (known.TryGetValue(assembly, out var uses))
        {
            return uses;
        }

        known[assembly] = false;
        return known[assembly] = assembly.Modules
            .SelectMany(static module => module.ReferencedAssemblySymbols)
            .Any(reference => Uses(reference, known));
    }
}
