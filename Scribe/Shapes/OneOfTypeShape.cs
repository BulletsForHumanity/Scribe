using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>
///     Two or more alternative shapes, made by <see cref="Stencil.OneOf(TypeShape[])"/>. It looks at every
///     type that has the markers of at least one alternative. The type passes when it satisfies all
///     rules of one of them, and otherwise gets a single diagnostic that lists what each one is missing.
/// </summary>
/// <remarks>
///     It takes no further rules, because it would be unclear which alternative they belong to. Add
///     them to the alternatives.
/// </remarks>
public sealed class OneOfTypeShape : RuleSource
{
    private readonly TypeShape[] _alternatives;
    private readonly DiagnosticSpec? _fusionSpec;

    internal OneOfTypeShape(TypeShape[] alternatives, DiagnosticSpec? fusionSpec)
    {
        if (alternatives is null)
        {
            throw new ArgumentNullException(nameof(alternatives));
        }

        if (alternatives.Length < 2)
        {
            throw new ArgumentException("OneOf requires at least two alternatives.", nameof(alternatives));
        }

        foreach (var alt in alternatives)
        {
            if (alt is null)
            {
                throw new ArgumentException("OneOf alternatives must be non-null.", nameof(alternatives));
            }
        }

        _alternatives = alternatives;
        _fusionSpec = fusionSpec;
    }

    internal IReadOnlyList<TypeShape> Alternatives => _alternatives;

    internal DiagnosticSpec? FusionSpec => _fusionSpec;

    private ShapeDefinition Definition => new TypeDefinition(
        _alternatives.Select(static alternative => alternative.Rules).ToImmutableArray(),
        ShapeDescriptors.Create(
            RuleIds.Apply(_alternatives[0].Rules.FirstRuleId, _fusionSpec?.Id ?? "SCRIBE491"),
            _fusionSpec?.Title ?? "Type must satisfy one of several alternatives",
            _fusionSpec?.Message ?? "'{2}' must satisfy one of {0} alternatives: {1}",
            _fusionSpec?.Severity ?? DiagnosticSeverity.Error),
        includesReferences: _alternatives.Any(static alternative => alternative.IncludesReferences));

    /// <summary>
    ///     Build a model from every type that at least one alternative looks at, for a generator.
    /// </summary>
    /// <typeparam name="TModel">Has to compare by value.</typeparam>
    public Shape<TModel> Select<TModel>(ModelSelector<INamedTypeSymbol, TModel> selector)
        where TModel : IEquatable<TModel> =>
        Shape<TModel>.From(Definition, selector);

    internal override IEnumerable<ShapeDefinition> Definitions => [Definition];
}
