using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>
///     Internal, opaque representation of a single declarative check registered on a
///     <see cref="TypeShape"/>. <see cref="Find"/> returns what is wrong with a type, and
///     nothing when the type satisfies the shape. The rest is what it takes to report a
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
    Func<TypeFocus, Compilation, CancellationToken, IEnumerable<CheckFinding>> Find,
    string? CustomFixTag = null,
    string? RequiredType = null)
{
    /// <summary>Descriptor this reports through.</summary>
    public DiagnosticDescriptor Descriptor { get; } =
        ShapeDescriptors.Create(Id, Title, MessageFormat, Severity);
}
