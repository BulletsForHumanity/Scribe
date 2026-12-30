using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>A shape of types: one set of rules, or several for a <c>OneOf</c>.</summary>
internal sealed class TypeDefinition : ShapeDefinition
{
    private readonly ImmutableArray<ShapeRules> _alternatives;
    private readonly DiagnosticDescriptor? _fusion;
    private readonly string? _name;

    /// <param name="alternatives">One entry for a plain shape, several for a <c>OneOf</c>.</param>
    /// <param name="fusion">The diagnostic of a <c>OneOf</c>, or <see langword="null"/> for a plain shape.</param>
    /// <param name="includesReferences">Whether generators also get types from referenced projects.</param>
    /// <param name="name">What messages call a match, or <see langword="null"/> to describe the filters.</param>
    public TypeDefinition(
        ImmutableArray<ShapeRules> alternatives,
        DiagnosticDescriptor? fusion,
        bool includesReferences,
        string? name = null)
    {
        _alternatives = name is null
            ? alternatives
            : alternatives.Select(rules => rules with { Checks = rules.Checks.Select(check => check.CalledA(name)).ToImmutableArray() }).ToImmutableArray();
        _fusion = fusion;
        _name = name;
        IncludesReferences = includesReferences;

        var attribute = alternatives[0].Attribute;
        Attribute = alternatives.All(rules => rules.Attribute == attribute) ? attribute : null;
    }

    public override string? FirstRuleId => _alternatives[0].FirstRuleId;

    public override bool IncludesReferences { get; }

    public override string? Attribute { get; }

    public override ImmutableArray<string> FilterTypes =>
        _alternatives.Any(static rules => rules.FilterTypes.IsEmpty)
            ? ImmutableArray<string>.Empty
            : _alternatives.SelectMany(static rules => rules.FilterTypes).Distinct().ToImmutableArray();

    public override IEnumerable<string> NamedTypes =>
        _alternatives.SelectMany(static rules => rules.Filters).SelectMany(static filter => filter.NamedTypes);

    public override Ancestry? Ancestry =>
        Ancestry.AnyOf(_alternatives.Select(static rules => SymbolFilter.AncestryOf(rules.Filters)));

    public override ImmutableArray<SymbolKind> RegisteredKinds { get; } = ImmutableArray.Create(SymbolKind.NamedType);

    public override IEnumerable<ShapeCheck> Checks =>
        _fusion is not null ? Enumerable.Empty<ShapeCheck>() : _alternatives[0].Checks;

    // A OneOf reports its rules together, so it neither covers another shape nor leaves rules to one.
    public override bool Covers(ShapeDefinition other) =>
        other is TypeDefinition { _fusion: null } types
        && _fusion is null
        && (types._alternatives[0].Kinds & ~_alternatives[0].Kinds) == 0
        && _alternatives[0].Filters.All(types._alternatives[0].Filters.Contains);

    protected override ShapeDefinition Without(ICollection<ShapeCheck> checks) =>
        new TypeDefinition(
            ImmutableArray.Create(_alternatives[0] with { Checks = _alternatives[0].Checks.RemoveAll(check => checks.Contains(check.Unnamed)) }),
            fusion: null, IncludesReferences, _name);

    public override string Describe(bool plural) =>
        _name is not null
            ? Wording.Noun(_name, plural)
            : string.Join(" or ", _alternatives.Select(rules => Wording.Describe(
                rules.Kinds == TypeKinds.All ? "type" : TypeKindFacts.Describe(rules.Kinds), rules.Filters, plural)));

    public override IEnumerable<ISymbol> SymbolsIn(ISymbol registered) => [registered];

    public override IEnumerable<ISymbol> SymbolsOf(INamedTypeSymbol type) => [type];

    public override IEnumerable<ISymbol>? PartsOf(ISymbol owner) =>
        owner is INamedTypeSymbol type
            ? type.GetTypeMembers().Where(static nested => nested.CanBeReferencedByName)
            : null;

    public override bool MatchesNode(SyntaxNode node) => _alternatives.Any(rules => rules.MatchesNode(node));

    public override ISymbol? SymbolOf(SyntaxNode node, SemanticModel model, CancellationToken ct) =>
        model.GetDeclaredSymbol(node, ct);

    public override bool AppliesTo(ISymbol symbol, Compilation compilation) =>
        symbol is INamedTypeSymbol type && _alternatives.Any(rules => rules.Matches(type, compilation));

    public override List<ShapeViolation> Evaluate(ISymbol symbol, Compilation compilation, CancellationToken ct)
    {
        var type = (INamedTypeSymbol)symbol;
        if (_fusion is null)
        {
            return Evaluate(_alternatives[0], type, compilation, ct);
        }

        var failures = new List<string>(_alternatives.Length);
        foreach (var rules in _alternatives)
        {
            ct.ThrowIfCancellationRequested();
            if (!rules.Matches(type, compilation))
            {
                failures.Add("it isn't a " + Wording.Describe(
                    rules.Kinds == TypeKinds.All ? "type" : TypeKindFacts.Describe(rules.Kinds), rules.Filters, plural: false));
                continue;
            }

            var violations = Evaluate(rules, type, compilation, ct);
            if (violations.Count == 0)
            {
                return violations;
            }

            // The compiler shows a message that isn't a valid format, such as 'Write {}', as it is.
            failures.Add(string.Join("; ", violations.Select(static violation => Diagnostic.Create(
                violation.Descriptor, Location.None, violation.MessageArgs.Cast<object>().ToArray())
                .GetMessage(CultureInfo.InvariantCulture))));
        }

        var summary = string.Join(
            ", or ",
            failures.Select(static (missing, i) => "(" + (i + 1).ToString(CultureInfo.InvariantCulture) + ") " + missing));
        return
        [
            new ShapeViolation(
                _fusion,
                EquatableArray.Create(_alternatives.Length.ToString(CultureInfo.InvariantCulture), summary, type.Name),
                LocationInfo.From(SquiggleLocator.Resolve(type, SquiggleAt.Identifier, ct)),
                Finding: new CheckFinding(
                    EquatableArray<string>.Empty, Location: SquiggleLocator.Resolve(type, SquiggleAt.Identifier, ct))),
        ];
    }

    public override IEnumerable<(string CheckId, string TypeName)> RequiredTypes() =>
        Required(_alternatives.SelectMany(static rules => rules.Checks));

    protected override IEnumerable<DiagnosticDescriptor> CollectDescriptors()
    {
        var descriptors = _alternatives.SelectMany(static rules =>
            rules.Checks.Select(static check => check.Descriptor));

        // Only the fused diagnostic is reported. The alternatives' own descriptors are
        // listed too, so rulesets and suppressions can name their IDs.
        return _fusion is null
            ? descriptors
            : new[] { _fusion, ShapeDescriptors.KindMismatch(FirstRuleId) }.Concat(descriptors);
    }

    private static List<ShapeViolation> Evaluate(
        ShapeRules rules, INamedTypeSymbol type, Compilation compilation, CancellationToken ct)
    {
        var violations = new List<ShapeViolation>();
        Run(rules.Checks, type, compilation, violations, ct);
        if (violations.Any(static violation => violation.Check?.Forbidden is not null))
        {
            // A nested type that matches as well reports its own code.
            var reported = NestedIn(type).Where(nested => rules.Matches(nested, compilation))
                .SelectMany(static nested => nested.DeclaringSyntaxReferences).ToList();
            violations.RemoveAll(violation => violation is { Check.Forbidden: not null, Finding.Location: { } place }
                && reported.Any(part => part.SyntaxTree == place.SourceTree && part.Span.Contains(place.SourceSpan)));
        }

        return violations;
    }

    private static IEnumerable<INamedTypeSymbol> NestedIn(INamedTypeSymbol type) =>
        type.GetTypeMembers().SelectMany(static nested => NestedIn(nested).Prepend(nested));
}
