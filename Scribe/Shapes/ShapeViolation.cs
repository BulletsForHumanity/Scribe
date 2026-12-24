using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>
///     One failed check. Generators keep only <see cref="ToInfo"/>; analyzers also use
///     <see cref="Check"/> or <see cref="MemberCheck"/> to place the squiggle and pass fix data.
/// </summary>
/// <param name="Descriptor">Descriptor of the check that failed.</param>
/// <param name="MessageArgs">Arguments for the descriptor's message.</param>
/// <param name="Location">Primary location of the offending symbol.</param>
/// <param name="FocusPath">Lens path to the offender, or <see langword="null"/> at the root.</param>
/// <param name="Check">The failed type-level check, if this came from one.</param>
/// <param name="MemberCheck">The failed member check, if this came from one.</param>
/// <param name="Finding">What <paramref name="Check"/> or <paramref name="MemberCheck"/> found.</param>
/// <param name="Member">The offending member when <paramref name="MemberCheck"/> is set.</param>
internal readonly record struct ShapeViolation(
    DiagnosticDescriptor Descriptor,
    EquatableArray<string> MessageArgs,
    LocationInfo? Location,
    string? FocusPath = null,
    ShapeCheck? Check = null,
    MemberCheck? MemberCheck = null,
    ISymbol? Member = null,
    CheckFinding Finding = default)
{
    /// <summary>The cache-safe form carried through a generator pipeline.</summary>
    public DiagnosticInfo ToInfo() =>
        new(Descriptor.Id, Descriptor.DefaultSeverity, MessageArgs, Location, FocusPath);
}
