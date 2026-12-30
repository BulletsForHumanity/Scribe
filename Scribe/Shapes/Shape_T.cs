using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe;

/// <summary>
///     A shape with a model, made by <see cref="TypeShape.Select{TModel}"/>. A generator gets the
///     models from <see cref="ToProvider"/>, and an analyzer and code fixes come from the same rules.
/// </summary>
/// <typeparam name="TModel">Has to compare by value, or the generator can't cache its output.</typeparam>
public sealed partial class Shape<TModel> where TModel : IEquatable<TModel>
{
    private readonly ModelFactory _create;
    private DiagnosticAnalyzer? _analyzer;

    private Shape(ShapeDefinition definition, ModelFactory create)
    {
        Definition = definition;
        _create = create;
    }

    private delegate TModel ModelFactory(
        ISymbol symbol, AttributeReader attribute, SemanticModel? model, Compilation compilation, CancellationToken ct);

    internal static Shape<TModel> From<TSymbol>(
        ShapeDefinition definition, ModelSelector<TSymbol, TModel> selector)
        where TSymbol : class, ISymbol =>
        selector is null
            ? throw new ArgumentNullException(nameof(selector))
            : new Shape<TModel>(
                definition,
                (symbol, attribute, model, compilation, ct) =>
                    selector(new ShapeMatch<TSymbol>((TSymbol)symbol, attribute, model, compilation, ct)));

    internal ShapeDefinition Definition { get; }

    /// <summary>The rules without the model, for an analyzer, code fixes or a <see cref="ShapeSet"/>.</summary>
    public RuleSource Rules => new DefinitionSource(Definition);

    /// <summary>The same as <see cref="Rules"/>.</summary>
    public static implicit operator RuleSource(Shape<TModel> shape) => shape?.Rules!;

    /// <summary>
    ///     An analyzer that reports what is wrong with every matching type. Wrap it in a class with
    ///     <c>[DiagnosticAnalyzer]</c> to ship it.
    /// </summary>
    /// <remarks>
    ///     A <c>MustImplement</c> or <c>MustDeriveFrom</c> check whose type doesn't exist in the
    ///     compilation can't run. The analyzer reports that once, as <c>SCRIBE493</c>, if the
    ///     shape matched any type.
    /// </remarks>
    public DiagnosticAnalyzer ToAnalyzer() => _analyzer ??= new ShapeAnalyzer(this);

    /// <summary>The model of every match, for a generator.</summary>
    /// <remarks>
    ///     <para>A match is included even when it violates a rule. After <c>IncludingReferences</c>, the models of
    ///     referenced projects come first, and equal models are produced once.</para>
    ///     <para>Output that depends on the models alone stays cached until one of them changes. Use
    ///     <see cref="ToProviderWithLocations"/> only when the output needs more.</para>
    /// </remarks>
    public IncrementalValuesProvider<TModel> ToProvider(IncrementalGeneratorInitializationContext context) =>
        Definition.IncludesReferences
            ? ToCollectedProvider(context).SelectMany(static (models, _) => models)
            : ToProviderWithLocations(context).Select(static (shaped, _) => shaped.Model);

    /// <summary>
    ///     The models of <see cref="ToProvider"/> as one value without duplicates, for output that lists
    ///     all of them. It compares by content, so it stays cached until a model changes.
    /// </summary>
    public IncrementalValueProvider<EquatableArray<TModel>> ToCollectedProvider(
        IncrementalGeneratorInitializationContext context)
    {
        var own = ToProviderWithLocations(context).Select(static (shaped, _) => shaped.Model).Collect();
        return Definition.IncludesReferences
            ? ToReferencedProvider(context)
                .Combine(own)
                .Select(static (models, _) => EquatableArray.From(models.Left.Concat(models.Right).Distinct()))
            : own.Select(static (models, _) => EquatableArray.From(models.Distinct()));
    }

    /// <summary>
    ///     Every match in this project with its model, source location and violations. A type that is
    ///     split over several declarations is one match.
    /// </summary>
    /// <remarks>
    ///     A location changes whenever something above it does. Output that depends on one is written again
    ///     even for a new blank line, so prefer <see cref="ToProvider"/>, and an analyzer for diagnostics.
    /// </remarks>
    public IncrementalValuesProvider<ShapedSymbol<TModel>> ToProviderWithLocations(
        IncrementalGeneratorInitializationContext context)
    {
        if (Definition is { Attribute: { } attribute, CanUseAttributeIndex: true })
        {
            return context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    attribute,
                    predicate: (node, _) => Definition.MatchesNode(node),
                    transform: TransformWithAttribute)
                .Where(static s => s.HasValue)
                .Select(static (s, _) => s!.Value);
        }

        if (Definition.Ancestry is { CanBeFound: true } ancestry)
        {
            return FromBaseLists(context, ancestry);
        }

        if (Definition is AssemblyDefinition)
        {
            return context.CompilationProvider
                .Select((compilation, ct) => BuildResult(compilation.Assembly, semanticModel: null, compilation, ct))
                .SelectMany(static (found, _) => found is { } value ? ImmutableArray.Create(value) : ImmutableArray<ShapedSymbol<TModel>>.Empty);
        }

        return context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => Definition.MatchesNode(node),
                transform: TransformFromSyntax)
            .Where(static s => s.HasValue)
            .Select(static (s, _) => s!.Value);
    }

    // Reads only the edited file, and then loads the symbols of the candidates instead of every type.
    private IncrementalValuesProvider<ShapedSymbol<TModel>> FromBaseLists(
        IncrementalGeneratorInitializationContext context, Ancestry ancestry)
    {
        var files = context.CompilationProvider
            .SelectMany(static (compilation, _) => compilation.SyntaxTrees)
            .Select(BaseListIndex.Read)
            .Collect();
        var bases = context.CompilationProvider
            .WithComparer(ReferenceSetComparer.Instance)
            .Select((compilation, ct) => ReferencedTypes.InheritorsOf(compilation, ancestry, ct));
        foreach (var attribute in ancestry.Attributes)
        {
            bases = bases.Combine(NamesWith(attribute, context))
                .Select(static (names, _) => EquatableArray.From(names.Left.Concat(names.Right)));
        }

        return files.Combine(bases)
            .Select((input, ct) => BaseListIndex.Follow(
                input.Left, ancestry.Types.Select(MetadataName.Short).Concat(input.Right), ct))
            .Combine(context.CompilationProvider)
            // As an array: Roslyn reads a lazy list where it doesn't catch exceptions, so one would crash the compiler.
            .SelectMany((input, ct) => Load(input.Left, input.Right, ct).ToImmutableArray());
    }

    // Names of the types in this project that others can inherit from. The compiler's index finds them.
    private static IncrementalValueProvider<EquatableArray<string>> NamesWith(
        string attribute, IncrementalGeneratorInitializationContext context) =>
        context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attribute,
                predicate: static (node, _) => node is TypeDeclarationSyntax,
                transform: static (found, _) => ((TypeDeclarationSyntax)found.TargetNode).Identifier.ValueText)
            .Collect()
            .Select(static (names, _) => EquatableArray.From(names.Distinct().OrderBy(static name => name, StringComparer.Ordinal)));

    private IEnumerable<ShapedSymbol<TModel>> Load(
        EquatableArray<string> candidates, Compilation compilation, CancellationToken ct)
    {
        foreach (var type in candidates.SelectMany(name => BaseListIndex.Find(compilation.Assembly, name)))
        {
            ct.ThrowIfCancellationRequested();
            if (BuildResult(type, semanticModel: null, compilation, ct) is { } result)
            {
                yield return result;
            }
        }
    }

    private ShapedSymbol<TModel>? TransformWithAttribute(
        GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (Definition.SymbolOf(ctx.TargetNode, ctx.SemanticModel, ct) is not { } symbol
            || (ctx.Attributes[0].AttributeClass is { } attributeClass
                && !DeterministicLocations.IsPrimaryAttributedDeclaration(symbol, ctx.TargetNode, attributeClass)))
        {
            return null;
        }

        return BuildResult(symbol, ctx.SemanticModel, ctx.SemanticModel.Compilation, ct);
    }

    private ShapedSymbol<TModel>? TransformFromSyntax(
        GeneratorSyntaxContext ctx, CancellationToken ct) =>
        Definition.SymbolOf(ctx.Node, ctx.SemanticModel, ct) is { } symbol
        && DeterministicLocations.IsPrimaryDeclaration(symbol, ctx.Node)
            ? BuildResult(symbol, ctx.SemanticModel, ctx.SemanticModel.Compilation, ct)
            : null;

    private ShapedSymbol<TModel>? BuildResult(
        ISymbol symbol, SemanticModel? semanticModel, Compilation compilation, CancellationToken ct)
    {
        if (!Definition.AppliesTo(symbol, compilation))
        {
            return null;
        }

        var violations = Definition.Evaluate(symbol, compilation, ct);
        return new ShapedSymbol<TModel>(
            Fqn: SymbolNames.InCode(symbol),
            Model: CreateModel(symbol, semanticModel, compilation, ct),
            Location: LocationInfo.From(Definition.LocationOf(symbol)),
            Violations: violations.Count == 0
                ? EquatableArray<DiagnosticInfo>.Empty
                : EquatableArray.From<DiagnosticInfo>(violations.ConvertAll(static v => v.ToInfo())));
    }

    private TModel CreateModel(
        ISymbol symbol, SemanticModel? semanticModel, Compilation compilation, CancellationToken ct) =>
        _create(
            symbol,
            Definition.Attribute is { } attribute ? AttributeSchema.For(symbol, attribute) : default,
            semanticModel,
            compilation,
            ct);
}
