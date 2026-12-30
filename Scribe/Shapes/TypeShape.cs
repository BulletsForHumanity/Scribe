using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     Describes a type: filters say which types the shape looks at, and rules say what must be true of
///     them. Start one with <see cref="Stencil.Types"/>.
/// </summary>
/// <remarks>
///     <para>The names tell the two apart. <c>Must*</c>, <c>Should*</c> and <c>Could*</c> report an error, a
///     warning and a suggestion. Everything else skips silently.</para>
///     <para>Each rule has a default diagnostic. Pass an ID, or a <see cref="DiagnosticSpec"/>, to
///     change it.</para>
///     <para>A shape is immutable: every call returns a new one, so two variants of a base
///     shape don't affect each other. A call whose result is dropped has no effect.</para>
///     <para>Scribe.Scriptorium generates the <c>Must*</c>, <c>Should*</c> and <c>Could*</c>
///     methods from <c>TypeCheckTable</c>.</para>
/// </remarks>
public sealed partial class TypeShape : Shape
{
    private readonly ShapeRules _rules;
    private readonly bool _includesReferences;

    internal TypeShape(string? firstId)
        : this(ShapeRules.Empty with { FirstRuleId = firstId }, includesReferences: false, label: default)
    {
    }

    private TypeShape(ShapeRules rules, bool includesReferences, ShapeLabel label)
        : base(label)
    {
        _rules = rules;
        _includesReferences = includesReferences;
    }

    internal ShapeRules Rules => _rules;
    internal bool IncludesReferences => _includesReferences;
    internal ImmutableArray<ShapeCheck> Checks => _rules.Checks;

    private protected override ShapeDefinition CreateDefinition() =>
        new TypeDefinition(ImmutableArray.Create(_rules), fusion: null, _includesReferences, Label.Name);

    internal override Shape WithRule(ShapeCheck check) => WithCheck(check);

    internal override Shape WithLabel(ShapeLabel label) => new TypeShape(_rules, _includesReferences, label);

    internal override Shape WithoutRules() => With(_rules with { Checks = ShapeRules.Empty.Checks });

    internal override Shape AddFilter(SymbolFilter filter) => WithFilter(filter);

    internal override bool HasFiltersOf(Shape other) =>
        other is TypeShape { _rules: var rules } && rules.Kinds == _rules.Kinds && rules.Filters == _rules.Filters;

    private TypeShape With(ShapeRules rules) => new(rules, _includesReferences, Label);

    private TypeShape WithCheck(ShapeCheck check) =>
        With(_rules with { Checks = _rules.Checks.Add(RuleIds.Apply(_rules.FirstRuleId, check)) });

    /// <summary>
    ///     Compose this <see cref="TypeShape"/> with one or more sibling alternatives
    ///     into a <see cref="OneOfTypeShape"/>. The caller can then seal the
    ///     disjunction with <see cref="OneOfTypeShape.Select{TModel}"/>.
    /// </summary>
    /// <param name="others">Additional alternatives. At least one must be supplied.</param>
    public OneOfTypeShape OneOf(params TypeShape[] others) => OneOfThisAnd(others, fusionSpec: null);

    /// <summary>
    ///     Like <see cref="OneOf(TypeShape[])"/>, with your own diagnostic for when none of them fits.
    /// </summary>
    /// <param name="other">The other alternative. Use brackets for several.</param>
    /// <param name="spec">The diagnostic.</param>
    public OneOfTypeShape OneOf(TypeShape other, DiagnosticSpec spec) => OneOfThisAnd([other], spec);

    /// <inheritdoc cref="OneOf(TypeShape, DiagnosticSpec)"/>
    /// <param name="others">Additional alternatives. At least one must be supplied.</param>
    /// <param name="spec">The diagnostic.</param>
    public OneOfTypeShape OneOf(TypeShape[] others, DiagnosticSpec spec) => OneOfThisAnd(others, spec);

    private OneOfTypeShape OneOfThisAnd(TypeShape[] others, DiagnosticSpec? fusionSpec) =>
        others is null || others.Length == 0
            ? throw new ArgumentException("OneOf requires at least one sibling alternative.", nameof(others))
            : new OneOfTypeShape([this, .. others], fusionSpec);

    private TypeShape AddCheck(
        string defaultId,
        string defaultTitle,
        string defaultMessage,
        DiagnosticSeverity defaultSeverity,
        SquiggleAt defaultSquiggle,
        FixKind defaultFix,
        Func<INamedTypeSymbol, Compilation, CancellationToken, bool> predicate,
        Func<INamedTypeSymbol, EquatableArray<string>> messageArgs,
        DiagnosticSpec? spec,
        (string Key, string Value)? fixProperty = null,
        string? requiredType = null)
    {
        var properties = fixProperty is { } property
            ? ImmutableDictionary<string, string?>.Empty.Add(property.Key, property.Value)
            : null;
        var diagnostic = RuleIds.Resolve(
            spec, new DiagnosticSpec(defaultId, defaultTitle, defaultMessage), defaultSeverity);
        return WithCheck(new ShapeCheck(
            Id: diagnostic.Id!,
            Title: diagnostic.Title!,
            MessageFormat: diagnostic.Message!,
            Severity: diagnostic.Severity!.Value,
            SquiggleAt: diagnostic.Target ?? defaultSquiggle,
            FixKind: spec?.Fix?.Kind ?? defaultFix,
            Find: (symbol, comp, ct) => predicate((INamedTypeSymbol)symbol, comp, ct)
                ? []
                : [new CheckFinding(messageArgs((INamedTypeSymbol)symbol), properties)],
            RequiredType: requiredType));
    }

    private TypeShape Accompanied(
        DiagnosticSpec? spec, DiagnosticSeverity severity, TypeShape companion, Func<INamedTypeSymbol, string?> named)
    {
        if (named is null)
        {
            throw new ArgumentNullException(nameof(named));
        }

        var definition = (companion ?? throw new ArgumentNullException(nameof(companion))).Definition;
        var diagnostic = RuleIds.Resolve(
            spec,
            new DiagnosticSpec("SCRIBE304", "Missing companion type", "Type '{0}' needs '{1}', {2}, in the same namespace"),
            severity);
        return WithCheck(new ShapeCheck(
            Id: diagnostic.Id!,
            Title: diagnostic.Title!,
            MessageFormat: diagnostic.Message!,
            Severity: diagnostic.Severity!.Value,
            SquiggleAt: diagnostic.Target ?? SquiggleAt.Identifier,
            FixKind: spec?.Fix?.Kind ?? FixKind.CreateType,
            Find: (symbol, compilation, _) => Missing((INamedTypeSymbol)symbol, compilation))
        {
            Expects = ImmutableArray.Create(new ExpectedType(null, null, companion)),
        });

        IEnumerable<CheckFinding> Missing(INamedTypeSymbol type, Compilation compilation)
        {
            if (named(type) is not { Length: > 0 } wanted)
            {
                yield break;
            }

            // The namespace of a type in source holds the types of this project only.
            var found = type.ContainingNamespace.GetTypeMembers(wanted, 0);
            if (found.Any(candidate => definition.AppliesTo(candidate, compilation)))
            {
                yield break;
            }

            yield return new CheckFinding(
                EquatableArray.Create(type.Name, wanted, definition.DescribeOne()),
                // A type that is there and doesn't fit is for the developer to decide about.
                found.IsEmpty && SyntaxFacts.IsValidIdentifier(wanted) && TypeDraft.Write(companion.Rules, wanted) is { } text
                    ? FixData.For(FixKind.CreateType, type, $"Create '{wanted}'", ("name", wanted), ("text", text))
                    : null);
        }
    }

    private TypeShape Avoids(DiagnosticSpec? spec, DiagnosticSeverity severity, TypeShape type)
    {
        var forbidden = (type ?? throw new ArgumentNullException(nameof(type))).Definition;
        var diagnostic = RuleIds.Resolve(
            spec, new DiagnosticSpec("SCRIBE411", "Forbidden dependency", "Type '{0}' must not use '{1}'"), severity);
        return WithCheck(new ShapeCheck(
            Id: diagnostic.Id!,
            Title: diagnostic.Title!,
            MessageFormat: diagnostic.Message!,
            Severity: diagnostic.Severity!.Value,
            SquiggleAt: diagnostic.Target ?? SquiggleAt.Identifier,
            FixKind: spec?.Fix?.Kind ?? FixKind.None,
            Find: (symbol, compilation, ct) => UsedTypes
                .In((INamedTypeSymbol)symbol, used => forbidden.AppliesTo(used, compilation), compilation, ct)
                .Select(used => new CheckFinding(EquatableArray.Create(symbol.Name, used.Name), Location: used.Location)))
        {
            Forbidden = forbidden,
        });
    }

    // ───────────────────────────────────────────────────────────────
    //  Predicate helpers (static, closure-free)
    // ───────────────────────────────────────────────────────────────

    internal static bool IsPartial(INamedTypeSymbol symbol, CancellationToken ct)
    {
        var refs = symbol.DeclaringSyntaxReferences;
        foreach (var reference in refs)
        {
            ct.ThrowIfCancellationRequested();
            if (reference.GetSyntax(ct) is TypeDeclarationSyntax tds
                && tds.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Whether <paramref name="symbol"/> implements the named interface, or <see langword="null"/> when the
    ///     compilation doesn't have it.
    /// </summary>
    private static bool? Implements(INamedTypeSymbol symbol, Compilation compilation, string metadataName)
    {
        var targets = MetadataName.Resolve(compilation, metadataName);
        if (targets.IsEmpty)
        {
            return null;
        }

        foreach (var current in symbol.AllInterfaces)
        {
            if (targets.Contains(current.OriginalDefinition, SymbolEqualityComparer.Default))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Whether <paramref name="symbol"/> extends the named class, or <see langword="null"/> when the
    ///     compilation doesn't have it.
    /// </summary>
    private static bool? Extends(INamedTypeSymbol symbol, Compilation compilation, string metadataName)
    {
        var targets = MetadataName.Resolve(compilation, metadataName);
        if (targets.IsEmpty)
        {
            return null;
        }

        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (targets.Contains(current.OriginalDefinition, SymbolEqualityComparer.Default))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasPublicParameterlessCtor(INamedTypeSymbol symbol)
    {
        // Value types always have a default parameterless constructor.
        if (symbol.IsValueType)
        {
            return true;
        }

        // Static classes never need a constructor.
        if (symbol.IsStatic)
        {
            return true;
        }

        // Roslyn surfaces the compiler-synthesised public default constructor in
        // InstanceConstructors, so a single check covers implicit + explicit ctors.
        foreach (var ctor in symbol.InstanceConstructors)
        {
            if (ctor.Parameters.Length == 0
                && ctor.DeclaredAccessibility == Accessibility.Public)
            {
                return true;
            }
        }

        return false;
    }

    // ───────────────────────────────────────────────────────────────
    //  Escape hatches — custom type-level check, member-level iteration
    // ───────────────────────────────────────────────────────────────

    /// <summary>
    ///     Register a custom type-level check whose predicate the primitive catalog
    ///     does not cover. Returns <see langword="true"/> when the shape is
    ///     satisfied; <see langword="false"/> reports one diagnostic per matched type.
    /// </summary>
    /// <param name="predicate">
    ///     Positive predicate — <see langword="true"/> means the shape is satisfied.
    /// </param>
    /// <param name="id">Diagnostic ID (e.g. <c>WORD9000</c>).</param>
    /// <param name="title">One-line diagnostic title.</param>
    /// <param name="message">Message format — first arg <c>{0}</c> is the type name.</param>
    /// <param name="severity">Severity (defaults to <see cref="DiagnosticSeverity.Warning"/>).</param>
    /// <param name="squiggle">Anchor where the diagnostic lands.</param>
    /// <param name="fix">Auto-fix kind. Not needed with a <paramref name="customFixTag"/>.</param>
    /// <param name="customFixTag">Tag of your own fix, passed to <c>ToCodeFixes</c>.</param>
    /// <param name="messageArgs">
    ///     Additional message arguments beyond the type name (<c>{1}</c>, <c>{2}</c>, ...).
    ///     Optional — default yields just the type name as <c>{0}</c>.
    /// </param>
    /// <param name="properties">
    ///     Optional factory producing custom <see cref="Diagnostic.Properties"/>. Invoked
    ///     once per reported diagnostic with the offending symbol. Useful when a paired
    ///     code fixer needs structured context (e.g. conflicting attribute names, target
    ///     type names) that cannot be recovered from the squiggle location alone.
    ///     Reserved keys (<c>fixKind</c>, <c>squiggleAt</c>, <c>customFixTag</c>) are
    ///     added by the analyzer host after the user-supplied properties and win on
    ///     collision.
    /// </param>
    public TypeShape Check(
        Func<INamedTypeSymbol, Compilation, CancellationToken, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning,
        SquiggleAt squiggle = SquiggleAt.Identifier,
        FixKind fix = FixKind.None,
        string? customFixTag = null,
        Func<INamedTypeSymbol, EquatableArray<string>>? messageArgs = null,
        Func<INamedTypeSymbol, ImmutableDictionary<string, string?>>? properties = null)
    {
        if (predicate is null)
        {
            throw new ArgumentNullException(nameof(predicate));
        }

        if (string.IsNullOrEmpty(id))
        {
            throw new ArgumentException("Diagnostic id must not be empty.", nameof(id));
        }

        var args = messageArgs ?? (static sym => EquatableArray.Create(sym.Name));

        return WithCheck(new ShapeCheck(
            Id: InternPool.Intern(id),
            Title: title,
            MessageFormat: message,
            Severity: severity,
            SquiggleAt: squiggle,
            FixKind: customFixTag is null ? fix : FixKind.Custom,
            Find: (symbol, comp, ct) => predicate((INamedTypeSymbol)symbol, comp, ct)
                ? []
                : [new CheckFinding(
                    args((INamedTypeSymbol)symbol), properties?.Invoke((INamedTypeSymbol)symbol))],
            CustomFixTag: customFixTag));
    }

    /// <summary>
    ///     Register a custom type-level check that returns what is wrong. Each finding is
    ///     reported, with its own message, location and fix data. Prefer this over
    ///     <see cref="Check"/> when the message or the fix needs what the check found: the
    ///     search runs once, and one type can have several findings.
    /// </summary>
    /// <typeparam name="TFinding">What the search returns, such as an attribute or a type.</typeparam>
    /// <param name="find">Returns every offender, or nothing when the shape is satisfied.</param>
    /// <param name="id">Diagnostic ID (e.g. <c>WORD9000</c>).</param>
    /// <param name="title">One-line diagnostic title.</param>
    /// <param name="message">Message format for <paramref name="messageArgs"/>.</param>
    /// <param name="messageArgs">Builds the message arguments from the type and one finding.</param>
    /// <param name="severity">Severity (defaults to <see cref="DiagnosticSeverity.Warning"/>).</param>
    /// <param name="squiggle">Anchor for findings without a <paramref name="location"/>.</param>
    /// <param name="fix">Auto-fix kind. Not needed with a <paramref name="customFixTag"/>.</param>
    /// <param name="customFixTag">Tag of your own fix, passed to <c>ToCodeFixes</c>.</param>
    /// <param name="properties">
    ///     Optional <see cref="Diagnostic.Properties"/> for a code fix. The analyzer adds its reserved keys
    ///     (<c>fixKind</c>, <c>squiggleAt</c>, <c>customFixTag</c>) afterwards, and they win on collision.
    /// </param>
    /// <param name="location">
    ///     Optional location of a finding, such as the attribute that is wrong. Where it returns
    ///     <see langword="null"/>, <paramref name="squiggle"/> applies. It must be in the compilation's own source.
    /// </param>
    public TypeShape CheckEach<TFinding>(
        Func<INamedTypeSymbol, Compilation, CancellationToken, IEnumerable<TFinding>> find,
        string id,
        string title,
        string message,
        Func<INamedTypeSymbol, TFinding, EquatableArray<string>> messageArgs,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning,
        SquiggleAt squiggle = SquiggleAt.Identifier,
        FixKind fix = FixKind.None,
        string? customFixTag = null,
        Func<INamedTypeSymbol, TFinding, ImmutableDictionary<string, string?>>? properties = null,
        Func<TFinding, Location?>? location = null)
    {
        if (find is null)
        {
            throw new ArgumentNullException(nameof(find));
        }

        if (messageArgs is null)
        {
            throw new ArgumentNullException(nameof(messageArgs));
        }

        if (string.IsNullOrEmpty(id))
        {
            throw new ArgumentException("Diagnostic id must not be empty.", nameof(id));
        }

        return WithCheck(new ShapeCheck(
            Id: InternPool.Intern(id),
            Title: title,
            MessageFormat: message,
            Severity: severity,
            SquiggleAt: squiggle,
            FixKind: customFixTag is null ? fix : FixKind.Custom,
            Find: (symbol, comp, ct) => CheckFinding.From(
                find((INamedTypeSymbol)symbol, comp, ct),
                finding => messageArgs((INamedTypeSymbol)symbol, finding),
                properties is null ? null : finding => properties((INamedTypeSymbol)symbol, finding),
                location),
            CustomFixTag: customFixTag));
    }
}
