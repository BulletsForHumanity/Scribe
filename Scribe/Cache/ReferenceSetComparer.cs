using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Scribe.Cache;

/// <summary>
///     Treats two compilations as equal when they have the same name and the same references. Use it
///     with <c>CompilationProvider.WithComparer</c> for a step that only reads referenced assemblies:
///     the step then runs again when a reference changes, and not on every edit.
/// </summary>
/// <remarks>
///     An edit to local source keeps the same <see cref="MetadataReference"/> instances. An edit to a
///     referenced project replaces its instance. The step must therefore not read
///     <see cref="Compilation.Assembly"/>, because changes there don't run it again.
/// </remarks>
public sealed class ReferenceSetComparer : IEqualityComparer<Compilation>
{
    /// <summary>The shared instance.</summary>
    public static readonly ReferenceSetComparer Instance = new();

    private ReferenceSetComparer()
    {
    }

    /// <inheritdoc />
    public bool Equals(Compilation? x, Compilation? y)
    {
        if (ReferenceEquals(x, y))
        {
            return true;
        }

        if (x is null || y is null || !string.Equals(x.AssemblyName, y.AssemblyName, StringComparison.Ordinal))
        {
            return false;
        }

        var left = x.ExternalReferences;
        var right = y.ExternalReferences;
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (!ReferenceEquals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public int GetHashCode(Compilation obj)
    {
        unchecked
        {
            var hash = obj.AssemblyName is { } name ? StringComparer.Ordinal.GetHashCode(name) : 17;
            foreach (var reference in obj.ExternalReferences)
            {
                hash = (hash * 31) + RuntimeHelpers.GetHashCode(reference);
            }

            return hash;
        }
    }
}
