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
    ///         With <paramref name="checks"/>, <c>new</c>, <c>with</c>, parsing and JSON all check the value. The type also
    ///         gets <c>Create</c>, <c>TryCreate</c> and a method such as <c>CheckValue</c> for each value, which says what
    ///         is wrong. It has to be a record with its values in parentheses.
    ///     </para>
    ///     <para>
    ///         Without checks, a <c>static bool IsValid(value)</c> in the type decides what parsing and JSON
    ///         accept. When there is none, a constructor that throws makes <c>TryParse</c> throw too.
    ///     </para>
    ///     <para>When something can't be written, the type gets an error that says why.</para>
    /// </remarks>
    /// <param name="context">The generator's context.</param>
    /// <param name="shape">Which types. Its rules don't matter here.</param>
    /// <param name="features">What to write.</param>
    /// <param name="checks">Your attributes that say what a value has to look like, or nothing to leave values unchecked.</param>
    /// <returns>The types that got code, for code of your own in another file. You can ignore it.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IncrementalValuesProvider<ImplementedType> Implement(
        this IncrementalGeneratorInitializationContext context, TypeShape shape, ValueFeatures features, ValueChecks? checks = null)
    {
        if (shape is null)
        {
            throw new ArgumentNullException(nameof(shape));
        }

        // The header settings of the author's assembly, not of Scribe.
        var author = Assembly.GetCallingAssembly();
        var hash = StableHash.Of(string.Join(
            " ", shape.Definition.FilterTypes.Prepend(shape.Definition.Attribute ?? "").Append(shape.Definition.Describe(plural: false))));
        var found = shape.Select(match => ValueType.From(match, shape, features, checks) with { ShapeHash = hash }).ToProvider(context);
        var written = found.Where(static type => type.Features != 0 || type.Checks is not null)
            .Select(static (type, _) => type with { Location = null, Problems = default });
        context.RegisterSourceOutput(
            written,
            (output, type) => output.AddSource(type.HintName, new ValueRenderer(type, new Quill().For(author)).Render()));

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
                        descriptor, (problem.Location ?? type.Location)?.ToLocation(), type.Name, problem.Feature, problem.Reason));
                }
            });

        return written.Select(static (type, _) => new ImplementedType(
            type.Name, type.Namespace, type.Types, type.FileName, type.IsStruct,
            EquatableArray.From(Enumerable.Range(0, type.Values.Count).Select(i => Describe(type, i))),
            type.Checks is not null, type.Features, type.Written));

        static ImplementedValue Describe(ValueType type, int i) =>
            new(type.Values[i].Name, type.Values[i].Type,
                type.Checks?.Values[i].Parameter ?? type.Values[i].Name,
                type.Checks is { } checks ? ValueRenderer.InputOf(type.Values[i], checks.Values[i]) : type.Values[i].Type,
                type.Values[i].IsText && type.Checks?.Values[i] is null or { AllowsEmpty: true },
                type.Values[i].Text);
    }

    /// <summary>
    ///     <c>SCRIBE410</c> alone, a warning for a <c>JsonSerializerContext</c> that can't see the generated converters. Put
    ///     it into a class with <see cref="ScribeRulesAttribute"/>. For types with checks, use
    ///     <see cref="ValueChecks.RulesFor"/> instead, which has this rule too.
    /// </summary>
    /// <param name="shape">The shape that you pass to <see cref="Implement"/>.</param>
    public static ShapeSet JsonRulesFor(TypeShape shape) =>
        new(JsonContextRule.For(shape ?? throw new ArgumentNullException(nameof(shape)), static _ => false));
}
