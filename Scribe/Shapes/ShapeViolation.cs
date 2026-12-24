using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>
///     One failed check. Generators keep only <see cref="ToInfo"/>; analyzers also use
///     <see cref="Check"/> to place the squiggle and pass fix data.
/// </summary>
/// <param name="Descriptor">Descriptor of the check that failed.</param>
/// <param name="MessageArgs">Arguments for the descriptor's message.</param>
/// <param name="Location">Primary location of the offending symbol.</param>
/// <param name="Check">The failed check, if this came from one.</param>
/// <param name="Offender">What <paramref name="Check"/> looked at. Set together with it.</param>
/// <param name="Finding">What <paramref name="Check"/> found.</param>
internal readonly record struct ShapeViolation(
    DiagnosticDescriptor Descriptor,
    EquatableArray<string> MessageArgs,
    LocationInfo? Location,
    ShapeCheck? Check = null,
    ISymbol? Offender = null,
    CheckFinding Finding = default)
{
    /// <summary>What <paramref name="check"/> found wrong with <paramref name="offender"/>.</summary>
    public static ShapeViolation Of(ShapeCheck check, ISymbol offender, CheckFinding finding) =>
        new(
            check.Descriptor,
            finding.MessageArgs,
            LocationInfo.From(finding.Location ?? DeterministicLocations.PrimaryLocation(offender)),
            Check: check,
            Offender: offender,
            Finding: finding);

    /// <summary>The cache-safe form carried through a generator pipeline.</summary>
    public DiagnosticInfo ToInfo() =>
        new(Descriptor.Id, Descriptor.DefaultSeverity, MessageArgs, Location);
}
