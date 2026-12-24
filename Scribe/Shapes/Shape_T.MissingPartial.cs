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

        var missing = new Shape<MissingPartial>(Definition, (symbol, _, _, compilation, ct) => Find(symbol, compilation, ct));
        context.RegisterSourceOutput(
            missing.ToProviderWithLocations(context)
                .Select(static (found, _) => found.Model)
                .Where(static found => found.Descriptor >= 0),
            (output, found) => output.ReportDiagnostic(found.Info.Materialize(descriptors[found.Descriptor])));

        MissingPartial Find(ISymbol symbol, Compilation compilation, CancellationToken ct)
        {
            foreach (var violation in Definition.Evaluate(symbol, compilation, ct))
            {
                if (violation.Check?.FixKind == FixKind.AddPartialModifier)
                {
                    var at = ShapeAnalyzer.ToDiagnostic(violation, symbol, ct).Location;
                    return new MissingPartial(
                        descriptors.IndexOf(violation.Descriptor),
                        violation.ToInfo() with { Location = LocationInfo.From(at) });
                }
            }

            return new MissingPartial(-1, default);
        }
    }

    private readonly record struct MissingPartial(int Descriptor, DiagnosticInfo Info);
}
