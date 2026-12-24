using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>Types in referenced projects and packages that may have to do with a marker.</summary>
internal static class ReferencedTypes
{
    /// <summary>
    ///     Visit every type in the assemblies that know one of <paramref name="markerNames"/>. The others
    ///     are skipped, which keeps this from walking the whole framework.
    /// </summary>
    public static void Visit(
        Compilation compilation,
        ImmutableArray<string> markerNames,
        Action<INamedTypeSymbol> visitor,
        CancellationToken ct)
    {
        var usesMarker = new Dictionary<IAssemblySymbol, bool>(SymbolEqualityComparer.Default);
        foreach (var marker in markerNames.SelectMany(name => MetadataName.Resolve(compilation, name)))
        {
            usesMarker[marker.ContainingAssembly] = true;
        }

        if (usesMarker.Count == 0)
        {
            return;
        }

        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (Uses(assembly, usesMarker))
            {
                NamespaceWalker.Walk(assembly.GlobalNamespace, type => visitor(type), ct);
            }
        }
    }

    /// <summary>
    ///     Names of the referenced types that inherit from one of <paramref name="markerNames"/> and that
    ///     a type in this project could inherit from in turn.
    /// </summary>
    public static EquatableArray<string> InheritorsOf(
        Compilation compilation, ImmutableArray<string> markerNames, CancellationToken ct)
    {
        var filters = markerNames
            .SelectMany(static name => new[] { SymbolFilter.Implementing(name), SymbolFilter.DerivedFrom(name) })
            .ToList();
        var names = new SortedSet<string>(StringComparer.Ordinal);
        Visit(
            compilation,
            markerNames,
            type =>
            {
                if (!type.IsSealed && filters.Any(filter => filter.Passes(type, compilation)))
                {
                    names.Add(type.Name);
                }
            },
            ct);
        return EquatableArray.From(names);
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
