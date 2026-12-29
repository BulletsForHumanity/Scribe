using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>Types in referenced projects and packages that may match a shape.</summary>
internal static class ReferencedTypes
{
    /// <summary>
    ///     Visit every type in the assemblies that know one of <paramref name="typeNames"/>. The others
    ///     are skipped, which keeps this from walking the whole framework.
    /// </summary>
    public static void Visit(
        Compilation compilation,
        ImmutableArray<string> typeNames,
        Action<INamedTypeSymbol> visitor,
        CancellationToken ct)
    {
        var usesType = new Dictionary<IAssemblySymbol, bool>(SymbolEqualityComparer.Default);
        foreach (var named in typeNames.SelectMany(name => MetadataName.Resolve(compilation, name)))
        {
            usesType[named.ContainingAssembly] = true;
        }

        if (usesType.Count == 0)
        {
            return;
        }

        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (Uses(assembly, usesType))
            {
                NamespaceWalker.Walk(assembly.GlobalNamespace, type => visitor(type), ct);
            }
        }
    }

    /// <summary>
    ///     Names of the referenced types that a type in this project can inherit from to get
    ///     <paramref name="ancestry"/>.
    /// </summary>
    public static EquatableArray<string> InheritorsOf(
        Compilation compilation, Ancestry ancestry, CancellationToken ct)
    {
        var filters = ancestry.Types
            .SelectMany(static name => new[] { SymbolFilter.Implementing(name), SymbolFilter.DerivedFrom(name) })
            .Concat(ancestry.Attributes.SelectMany(static name => new[]
            {
                SymbolFilter.WithAttribute(name), SymbolFilter.InheritingFrom(Stencil.Types().WithAttribute(name)),
            }))
            .ToList();
        var names = new SortedSet<string>(StringComparer.Ordinal);
        Visit(
            compilation,
            ancestry.Names,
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
    // inherit the type from a base class somewhere else.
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
