using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>Writes implementations of common interfaces.</summary>
public static class ValueImplementations
{
    /// <summary>
    ///     Give every match of <paramref name="shape"/> working implementations of the interfaces that
    ///     <paramref name="features"/> names.
    /// </summary>
    /// <example>
    ///     <code>
    ///         context.Implement(Stencil.Types().WithAttribute("Shop.KeyAttribute"), ValueFeatures.All);
    ///     </code>
    ///     The user writes this, and can parse, format, compare and serialize it:
    ///     <code>
    ///         [Key] public readonly partial record struct OrderId(int Value);
    ///     </code>
    /// </example>
    /// <remarks>
    ///     <para>The values are the type's fields and automatic properties.</para>
    ///     <para>What the user writes stays: a member that exists isn't written again.</para>
    ///     <para>
    ///         A <c>static bool IsValid(value)</c> in the type decides what parsing and JSON accept. Without one,
    ///         a constructor that throws makes <c>TryParse</c> throw too.
    ///     </para>
    ///     <para>When something can't be written, the type gets an error that says why.</para>
    /// </remarks>
    /// <param name="context">The generator's context.</param>
    /// <param name="shape">Which types. Its rules don't matter here.</param>
    /// <param name="features">What to write.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Implement(
        this IncrementalGeneratorInitializationContext context, TypeShape shape, ValueFeatures features)
    {
        if (shape is null)
        {
            throw new ArgumentNullException(nameof(shape));
        }

        // The header settings of the author's assembly, not of Scribe.
        var author = Assembly.GetCallingAssembly();
        var found = shape.Select(match => ValueType.From(match, features)).ToProvider(context);
        context.RegisterSourceOutput(
            found.Where(static type => type.Features != 0).Select(static (type, _) => type with { Location = null, Problems = default }),
            (output, type) => output.AddSource(type.HintName, new ValueRenderer(type).Render(new Quill().For(author))));

        var descriptor = ShapeDescriptors.Create(
            RuleIds.Apply(shape.Definition.FirstRuleId, "SCRIBE494"),
            "Code can't be generated",
            "'{0}' can't get {1}: {2}",
            DiagnosticSeverity.Error);
        context.RegisterSourceOutput(
            found.Where(static type => type.Problems.Count > 0),
            (output, type) =>
            {
                foreach (var problem in type.Problems)
                {
                    output.ReportDiagnostic(Diagnostic.Create(
                        descriptor, type.Location?.ToLocation(), type.Name, problem.Feature, problem.Reason));
                }
            });
    }
}
