using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>
///     Internal representation of a member-level check on a <see cref="TypeShape"/>.
///     Runs per declared member of each matched type; emits one diagnostic per
///     result of <see cref="Find"/>.
/// </summary>
/// <remarks>
///     Distinct from <see cref="ShapeCheck"/> (type-level) in execution model:
///     a type-level check looks at the type once; a member-level check looks at
///     every member.
/// </remarks>
internal sealed record MemberCheck(
    string Id,
    string Title,
    string MessageFormat,
    DiagnosticSeverity Severity,
    MemberSquiggleAt SquiggleAt,
    FixKind FixKind,
    string? CustomFixTag,
    Func<INamedTypeSymbol, ISymbol, IEnumerable<CheckFinding>> Find)
{
    /// <summary>Descriptor this reports through.</summary>
    public DiagnosticDescriptor Descriptor { get; } =
        ShapeDescriptors.Create(Id, Title, MessageFormat, Severity);
}
