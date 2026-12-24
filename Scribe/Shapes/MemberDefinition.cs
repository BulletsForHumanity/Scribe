using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>The immutable rules of a member shape.</summary>
internal sealed record MemberRules(
    MemberSubject Subject,
    ImmutableArray<SymbolFilter> Filters,
    ImmutableArray<ShapeCheck> Checks,
    bool IncludesReferences = false,
    bool IncludesInherited = false)
{
    /// <summary>What replaces <c>SCRIBE</c> in default IDs, or <see langword="null"/>.</summary>
    public string? FirstRuleId { get; init; }

    public static MemberRules For(MemberSubject subject, Assembly author) =>
        new(subject, ImmutableArray<SymbolFilter>.Empty, ImmutableArray<ShapeCheck>.Empty) { FirstRuleId = RuleIds.Of(author) };
}

/// <summary>A shape of what types and methods contain.</summary>
internal sealed class MemberDefinition : ShapeDefinition
{
    private readonly MemberRules _rules;
    private readonly string? _name;

    public MemberDefinition(MemberRules rules, string? name)
    {
        _rules = name is null ? rules : rules with { Checks = rules.Checks.Select(check => check.CalledA(name)).ToImmutableArray() };
        _name = name;
    }

    public override string? FirstRuleId => _rules.FirstRuleId;

    public override bool IncludesReferences => _rules.IncludesReferences;

    public override string? Attribute =>
        _rules.Filters.Select(static filter => filter.Attribute).FirstOrDefault(static name => name is not null);

    public override bool CanUseAttributeIndex => _rules.Subject.CanUseAttributeIndex;

    public override ImmutableArray<string> MarkerTypes =>
        SymbolFilter.MarkerTypes(_rules.Filters);

    public override IEnumerable<string> NamedTypes =>
        _rules.Filters.SelectMany(static filter => filter.NamedTypes);

    public override ImmutableArray<SymbolKind> RegisteredKinds => _rules.Subject.Kinds;

    public override IEnumerable<ShapeCheck> Checks => _rules.Checks;

    public override bool Covers(ShapeDefinition other) =>
        other is MemberDefinition members
        && members._rules.Subject == _rules.Subject
        && _rules.Filters.All(members._rules.Filters.Contains);

    protected override ShapeDefinition Without(ICollection<ShapeCheck> checks) =>
        new MemberDefinition(_rules with { Checks = _rules.Checks.RemoveAll(check => checks.Contains(check.Unnamed)) }, _name);

    public override string Describe(bool plural) =>
        _name is not null
            ? Wording.Noun(_name, plural)
            : Wording.Describe(_rules.Subject.Noun, _rules.Filters, plural);

    public override IEnumerable<ISymbol> SymbolsIn(ISymbol registered) => _rules.Subject.SymbolsIn(registered);

    public override IEnumerable<ISymbol> SymbolsOf(INamedTypeSymbol type) => _rules.Subject.SymbolsOf(type);

    public override IEnumerable<ISymbol>? PartsOf(ISymbol owner)
    {
        var parts = _rules.Subject.PartsOf(owner);
        if (parts is null || !_rules.IncludesInherited || owner is not INamedTypeSymbol type)
        {
            return parts;
        }

        var all = parts.ToList();
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            all.AddRange(_rules.Subject.PartsOf(current)!.Where(static member =>
                member.DeclaredAccessibility != Accessibility.Private));
        }

        return all;
    }

    public override bool MatchesNode(SyntaxNode node) =>
        _rules.Subject.MatchesNode(node) && SymbolFilter.MayMatch(_rules.Filters, node);

    public override ISymbol? SymbolOf(SyntaxNode node, SemanticModel model, CancellationToken ct) =>
        _rules.Subject.SymbolOf(node, model, ct);

    public override bool AppliesTo(ISymbol symbol, Compilation compilation) =>
        _rules.Subject.IsDeclared(symbol)
        && _rules.Filters.All(filter => filter.Passes(symbol, compilation));

    public override List<ShapeViolation> Evaluate(ISymbol symbol, Compilation compilation, CancellationToken ct)
    {
        var violations = new List<ShapeViolation>();
        Run(_rules.Checks, symbol, compilation, violations, ct);
        return violations;
    }

    protected override IEnumerable<DiagnosticDescriptor> CollectDescriptors() =>
        _rules.Checks.Select(static check => check.Descriptor);
}
