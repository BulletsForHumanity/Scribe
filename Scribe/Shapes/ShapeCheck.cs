using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>
///     One rule of a shape. <see cref="Find"/> returns what is wrong with a symbol, and
///     nothing when the symbol satisfies the rule. The rest is what it takes to report a
///     finding and to fix it.
///     <see cref="RequiredType"/> is the metadata name of a type the check can't work
///     without; the analyzer warns when the compilation doesn't have it.
/// </summary>
internal sealed record ShapeCheck(
    string Id,
    string Title,
    string MessageFormat,
    DiagnosticSeverity Severity,
    SquiggleAt SquiggleAt,
    FixKind FixKind,
    Func<ISymbol, Compilation, CancellationToken, IEnumerable<CheckFinding>> Find,
    string? CustomFixTag = null,
    string? RequiredType = null)
{
    /// <summary>Types that the symbol names, for a code fix that creates missing ones.</summary>
    public ImmutableArray<ExpectedType> Expects { get; init; } = ImmutableArray<ExpectedType>.Empty;

    /// <summary>Descriptor this reports through.</summary>
    public DiagnosticDescriptor Descriptor { get; } =
        ShapeDescriptors.Create(Id, Title, MessageFormat, Severity);
}
