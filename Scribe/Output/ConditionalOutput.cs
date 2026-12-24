using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Scribe.Shapes;

namespace Scribe.Output;

/// <summary>Output that depends on a <see cref="Condition"/>.</summary>
public static class ConditionalOutput
{
    /// <summary>Keep the values only while <paramref name="condition"/> holds.</summary>
    public static IncrementalValuesProvider<T> OnlyWhen<T>(
        this IncrementalValuesProvider<T> values,
        IncrementalGeneratorInitializationContext context,
        Condition condition) =>
        condition is null
            ? throw new ArgumentNullException(nameof(condition))
            : values.Combine(condition.ToProvider(context))
                .Where(static pair => pair.Right)
                .Select(static (pair, _) => pair.Left);

    /// <summary>Keep the value only while <paramref name="condition"/> holds. Afterwards there is one value or none.</summary>
    public static IncrementalValuesProvider<T> OnlyWhen<T>(
        this IncrementalValueProvider<T> value,
        IncrementalGeneratorInitializationContext context,
        Condition condition) =>
        condition is null
            ? throw new ArgumentNullException(nameof(condition))
            : value.Combine(condition.ToProvider(context))
                .SelectMany(static (pair, _) => pair.Right ? ImmutableArray.Create(pair.Left) : ImmutableArray<T>.Empty);

    /// <summary>
    ///     Tell the user why something isn't generated: report a diagnostic while <paramref name="condition"/>
    ///     doesn't hold.
    /// </summary>
    /// <param name="context">The generator's context.</param>
    /// <param name="condition">What has to hold.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">What is missing, and how to get it.</param>
    /// <param name="severity">Severity.</param>
    public static void ReportUnless(
        this IncrementalGeneratorInitializationContext context,
        Condition condition,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning)
    {
        if (condition is null)
        {
            throw new ArgumentNullException(nameof(condition));
        }

        var descriptor = ShapeDescriptors.Create(id, title, message, severity);
        context.RegisterSourceOutput(condition.ToProvider(context), (output, holds) =>
        {
            if (!holds)
            {
                output.ReportDiagnostic(Diagnostic.Create(descriptor, Location.None));
            }
        });
    }
}
