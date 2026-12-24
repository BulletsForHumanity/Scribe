using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Scribe.Attributes;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>
///     A sealed, etched Shape typed with its model <typeparamref name="TModel"/>. Produced
///     by <see cref="TypeShape.Etch{TModel}"/>. Materialises into an analyzer, a generator
///     provider, or a code-fixer via <see cref="ToProvider"/> / <c>ToAnalyzer</c> /
///     <c>ToInk</c>.
/// </summary>
/// <typeparam name="TModel">User model type. Must be <see cref="IEquatable{T}"/> for cache correctness.</typeparam>
public sealed partial class Shape<TModel> where TModel : IEquatable<TModel>
{
    // One entry for a plain shape, several for a OneOf.
    private readonly ImmutableArray<ShapeRules> _alternatives;
    private readonly LensQuantifierSpec? _fusionSpec;
    private readonly string? _attributeFilter;
    private readonly string? _interfaceFilter;
    private readonly EtchDelegate<TModel> _etch;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _customFixes =
        new(StringComparer.Ordinal);

    internal Shape(
        ImmutableArray<ShapeRules> alternatives,
        LensQuantifierSpec? fusionSpec,
        string? attributeFilter,
        string? interfaceFilter,
        EtchDelegate<TModel> etch)
    {
        _alternatives = alternatives;
        _fusionSpec = fusionSpec;
        _attributeFilter = attributeFilter;
        _interfaceFilter = interfaceFilter;
        _etch = etch;
    }

    /// <summary>
    ///     Register a custom fix handler under <paramref name="tag"/>. The handler's
    ///     runtime type is opaque to Scribe core — the Ink extension layer
    ///     (<c>Scribe.Ink.Shapes.ShapeInkExtensions.WithCustomFix</c>) supplies the
    ///     concrete delegate / <c>IShapeCustomFix</c> shape and casts back at dispatch
    ///     time. Checks declared with <see cref="FixKind.Custom"/> and a matching
    ///     <c>customFixTag</c> route through this registry.
    /// </summary>
    internal void RegisterCustomFix(string tag, object handler)
    {
        if (string.IsNullOrEmpty(tag))
        {
            throw new ArgumentException("Custom fix tag must not be empty.", nameof(tag));
        }

        _customFixes[tag] = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    /// <summary>
    ///     Look up a handler previously registered via <see cref="RegisterCustomFix"/>.
    ///     Returns <see langword="null"/> when no handler is registered for <paramref name="tag"/>.
    /// </summary>
    internal object? TryGetCustomFix(string tag) =>
        _customFixes.TryGetValue(tag, out var handler) ? handler : null;

    /// <summary>
    ///     Produce an <see cref="IncrementalValuesProvider{TValues}"/> of
    ///     <see cref="ShapedSymbol{TModel}"/> — one per type in the compilation that
    ///     matches the shape's kind filter and (if declared) carries the driving
    ///     attribute. A type split across partial declarations yields one result.
    ///     Violations of declared checks are carried on each result as
    ///     <see cref="ShapedSymbol{TModel}.Violations"/>.
    /// </summary>
    public IncrementalValuesProvider<ShapedSymbol<TModel>> ToProvider(
        IncrementalGeneratorInitializationContext context)
    {
        if (_attributeFilter is not null)
        {
            return context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    _attributeFilter,
                    predicate: (node, _) => MatchesNodeKind(node),
                    transform: TransformWithAttribute)
                .Where(static s => s.HasValue)
                .Select(static (s, _) => s!.Value);
        }

        return context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => MatchesNodeKind(node),
                transform: TransformFromSyntax)
            .Where(static s => s.HasValue)
            .Select(static (s, _) => s!.Value);
    }

    /// <summary>
    ///     Produce only the models, without location or violations. Prefer this over
    ///     <see cref="ToProvider"/> when the output depends on the model alone: a
    ///     <see cref="ShapedSymbol{TModel}"/> carries its source position, so moving a type within
    ///     its file re-runs everything downstream, while an unchanged model stays cached.
    /// </summary>
    /// <remarks>Types that violate a check are included, as they are in <see cref="ToProvider"/>.</remarks>
    public IncrementalValuesProvider<TModel> ToModelProvider(
        IncrementalGeneratorInitializationContext context) =>
        ToProvider(context).Select(static (shaped, _) => shaped.Model);

    private ShapedSymbol<TModel>? TransformWithAttribute(
        GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol type)
        {
            return null;
        }

        if (ctx.Attributes[0].AttributeClass is { } attributeClass
            && !DeterministicLocations.IsPrimaryAttributedDeclaration(type, ctx.TargetNode, attributeClass))
        {
            return null;
        }

        return BuildResult(type, ctx.SemanticModel, ct);
    }

    private ShapedSymbol<TModel>? TransformFromSyntax(
        GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        var symbol = ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ct);
        if (symbol is not INamedTypeSymbol type
            || !DeterministicLocations.IsPrimaryDeclaration(type, ctx.Node))
        {
            return null;
        }

        return BuildResult(type, ctx.SemanticModel, ct);
    }

    private bool MatchesNodeKind(SyntaxNode node)
    {
        foreach (var rules in _alternatives)
        {
            if (rules.MatchesNode(node))
            {
                return true;
            }
        }

        return false;
    }

    private ShapedSymbol<TModel>? BuildResult(
        INamedTypeSymbol symbol, SemanticModel semanticModel, CancellationToken ct)
    {
        var compilation = semanticModel.Compilation;
        if (!AppliesTo(symbol, compilation))
        {
            return null;
        }

        var focus = FocusOn(symbol);
        var violations = Evaluate(focus, compilation, ct);

        return new ShapedSymbol<TModel>(
            Fqn: focus.Fqn,
            Model: EtchModel(symbol, semanticModel, compilation, ct),
            Location: focus.Origin,
            Violations: violations.Count == 0
                ? EquatableArray<DiagnosticInfo>.Empty
                : EquatableArray.From<DiagnosticInfo>(violations.ConvertAll(static v => v.ToInfo())));
    }

    private TModel EtchModel(
        INamedTypeSymbol symbol, SemanticModel? semanticModel, Compilation compilation, CancellationToken ct)
    {
        var attributeReader = _attributeFilter is not null
            ? AttributeSchema.For(symbol, _attributeFilter)
            : default;
        var context = new ShapeEtchContext(symbol, attributeReader, semanticModel, compilation, ct);
        return _etch(in context);
    }
}
