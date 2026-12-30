using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

public sealed partial class Shape<TModel>
{
    /// <summary>
    ///     Report a broken <c>MustBePartial</c> from the generator that writes the other part of the type.
    /// </summary>
    /// <remarks>
    ///     Two parts of which only one is <c>partial</c> are a mistake that makes the compiler throw away what
    ///     analyzers found. The user would only see CS0260, which doesn't say where the other part comes from. A
    ///     generator's own diagnostics stay. An editor also runs the analyzer, so it can show the rule twice.
    ///     The types around a nested type need <c>partial</c> as well, so this reports them too.
    /// </remarks>
    /// <example>
    ///     <code>
    ///         s_widgets.ReportMissingPartial(context);
    ///         context.RegisterSourceOutput(s_widgets.ToProvider(context), Write);
    ///     </code>
    /// </example>
    /// <param name="context">The generator's context.</param>
    /// <exception cref="InvalidOperationException">The shape has no <c>MustBePartial</c>.</exception>
    public void ReportMissingPartial(IncrementalGeneratorInitializationContext context)
    {
        var descriptors = Definition.Descriptors.ToImmutableArray();
        if (!Definition.Checks.Any(static check => check.FixKind == FixKind.AddPartialModifier))
        {
            throw new InvalidOperationException("The shape has no MustBePartial, so there is nothing to report.");
        }

        // This runs after every edit, and only looks at modifiers.
        var definition = Definition.WithoutCodeChecks();
        var missing = new Shape<MissingPartial>(Definition, (symbol, _, _, compilation, ct) => Find(symbol, compilation, ct));
        // Two nested types can need partial on the same type around them.
        context.RegisterSourceOutput(
            missing.ToProviderWithLocations(context)
                .Select(static (found, _) => found.Model)
                .Where(static found => found.Descriptor >= 0)
                .Collect()
                .SelectMany(static (found, _) => found.Distinct()),
            (output, found) => output.ReportDiagnostic(found.Info.Materialize(
                found.IsAround ? ShapeDescriptors.AroundPartial(descriptors[found.Descriptor]) : descriptors[found.Descriptor])));

        MissingPartial Find(ISymbol symbol, Compilation compilation, CancellationToken ct)
        {
            foreach (var violation in definition.Evaluate(symbol, compilation, ct))
            {
                if (violation.Check?.FixKind == FixKind.AddPartialModifier)
                {
                    var at = ShapeAnalyzer.ToDiagnostic(violation, symbol, ct).Location;
                    return new MissingPartial(
                        descriptors.IndexOf(violation.Descriptor),
                        violation.ToInfo() with { Location = LocationInfo.From(at) });
                }
            }

            // Without partial on the types around it, the same compiler error comes back.
            for (var outer = symbol.ContainingType; outer is not null; outer = outer.ContainingType)
            {
                if (outer is { DeclaringSyntaxReferences.IsEmpty: false } && !TypeShape.IsPartial(outer, ct))
                {
                    var check = Definition.Checks.First(static check => check.FixKind == FixKind.AddPartialModifier);
                    var violation = ShapeViolation.Of(check, outer, new CheckFinding(EquatableArray.Create(outer.Name)));
                    var at = ShapeAnalyzer.ToDiagnostic(violation, outer, ct).Location;
                    return new MissingPartial(
                        descriptors.IndexOf(violation.Descriptor),
                        violation.ToInfo() with { Location = LocationInfo.From(at) },
                        IsAround: true);
                }
            }

            return new MissingPartial(-1, default);
        }
    }

    private readonly record struct MissingPartial(int Descriptor, DiagnosticInfo Info, bool IsAround = false);
}
