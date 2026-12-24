using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>
///     Focused authoring Shape over a type declaration. Accumulates a conjunction of
///     <c>MustBeX</c> checks and seals the match into a cache-safe <c>TModel</c> via
///     <see cref="Etch{TModel}"/>.
/// </summary>
/// <remarks>
///     <para>Obtain via the <c>Expose*</c> factories on <see cref="Stencil"/>.</para>
///     <para>Each primitive is a declarative constraint: the check carries a default
///     diagnostic ID, title, message, severity, squiggle anchor, and fix hint; callers
///     can selectively override any of these via a <see cref="DiagnosticSpec"/>.</para>
///     <para>A shape is immutable: every call returns a new one, so two variants of a base
///     shape don't affect each other. A call whose result is dropped has no effect.</para>
///     <para>Scribe.Scriptorium generates the <c>Must*</c>, <c>Should*</c> and <c>Could*</c>
///     methods from <c>TypeCheckTable</c>.</para>
/// </remarks>
public sealed partial class TypeShape
{
    private readonly ShapeRules _rules;

    internal TypeShape(TypeKindFilter kind)
        : this(ShapeRules.For(kind), attributeFilter: null, interfaceFilter: null)
    {
    }

    private TypeShape(ShapeRules rules, string? attributeFilter, string? interfaceFilter)
    {
        _rules = rules;
        PrimaryAttributeMetadataName = attributeFilter;
        PrimaryInterfaceMetadataName = interfaceFilter;
    }

    internal ShapeRules Rules => _rules;
    internal ImmutableArray<ShapeCheck> Checks => _rules.Checks;
    internal ImmutableArray<MemberCheck> MemberChecks => _rules.MemberChecks;
    internal string? PrimaryAttributeMetadataName { get; }
    internal string? PrimaryInterfaceMetadataName { get; }

    private TypeShape With(ShapeRules rules) =>
        new(rules, PrimaryAttributeMetadataName, PrimaryInterfaceMetadataName);

    private TypeShape WithCheck(ShapeCheck check) =>
        With(_rules with { Checks = _rules.Checks.Add(check) });

    private TypeShape WithLens(ILensBranch<TypeFocus> branch) =>
        With(_rules with { LensBranches = _rules.LensBranches.Add(branch) });

    /// <summary>
    ///     Compose this <see cref="TypeShape"/> with one or more sibling alternatives
    ///     into a <see cref="OneOfTypeShape"/>. The caller can then seal the
    ///     disjunction with <see cref="OneOfTypeShape.Etch{TModel}"/>.
    /// </summary>
    /// <param name="others">Additional alternatives. At least one must be supplied.</param>
    public OneOfTypeShape OneOf(params TypeShape[] others)
    {
        if (others is null || others.Length == 0)
        {
            throw new ArgumentException("OneOf requires at least one sibling alternative.", nameof(others));
        }

        var all = new TypeShape[others.Length + 1];
        all[0] = this;
        Array.Copy(others, 0, all, 1, others.Length);
        return new OneOfTypeShape(all, fusionSpec: null);
    }

    /// <summary>
    ///     Overload of <see cref="OneOf(TypeShape[])"/> that accepts a
    ///     <see cref="DiagnosticSpec"/> override for the fused diagnostic.
    /// </summary>
    public OneOfTypeShape OneOf(DiagnosticSpec fusionSpec, params TypeShape[] others)
    {
        if (others is null || others.Length == 0)
        {
            throw new ArgumentException("OneOf requires at least one sibling alternative.", nameof(others));
        }

        var all = new TypeShape[others.Length + 1];
        all[0] = this;
        Array.Copy(others, 0, all, 1, others.Length);
        return new OneOfTypeShape(all, fusionSpec);
    }

    /// <summary>
    ///     Etch the authoring chain into a sealed <see cref="Shape{TModel}"/>, permanently
    ///     committing the accumulated predicates, lenses, and member checks and producing
    ///     a cache-safe <typeparamref name="TModel"/> for each surviving match.
    ///     The etch callback runs inside the incremental pipeline's transform stage, with
    ///     access to the matched symbol, semantic model, and — if declared — the
    ///     driving attribute reader.
    /// </summary>
    /// <typeparam name="TModel">Must be <see cref="IEquatable{T}"/> for cache correctness.</typeparam>
    public Shape<TModel> Etch<TModel>(EtchDelegate<TModel> etch)
        where TModel : IEquatable<TModel>
    {
        if (etch is null)
        {
            throw new ArgumentNullException(nameof(etch));
        }

        return new Shape<TModel>(
            alternatives: ImmutableArray.Create(_rules),
            fusionSpec: null,
            attributeFilter: PrimaryAttributeMetadataName,
            interfaceFilter: PrimaryInterfaceMetadataName,
            etch: etch);
    }

    /// <summary>
    ///     Enter the attributes lens: navigate every attribute application on the matched
    ///     type whose class FQN equals <paramref name="attributeFqn"/>, optionally
    ///     declaring further predicates or sub-lens hops through the
    ///     <paramref name="configure"/> callback. Declares a presence constraint when
    ///     <paramref name="min"/> / <paramref name="max"/> are supplied.
    /// </summary>
    /// <param name="attributeFqn">Fully-qualified attribute class name. Open-generic forms are matched by the bare name before <c>&lt;</c>.</param>
    /// <param name="configure">Optional callback receiving the nested <see cref="FocusShape{AttributeFocus}"/> for per-application checks and deeper navigation.</param>
    /// <param name="min">Minimum number of attribute applications required on the type. <c>0</c> (default) disables the lower bound.</param>
    /// <param name="max">Maximum allowed. <see langword="null"/> (default) disables the upper bound.</param>
    /// <param name="presenceSpec">Override for the presence-violation diagnostic descriptor.</param>
    /// <param name="quantifier">How nested-check results aggregate across navigated attribute applications — <see cref="Quantifier.All"/> (default) emits per-child violations; <see cref="Quantifier.Any"/> requires at least one application to pass; <see cref="Quantifier.None"/> requires every application to fail.</param>
    /// <param name="quantifierSpec">Override for the aggregate diagnostic emitted when <paramref name="quantifier"/> is <see cref="Quantifier.Any"/> or <see cref="Quantifier.None"/>. Ignored for <see cref="Quantifier.All"/>.</param>
    public TypeShape Attributes(
        string attributeFqn,
        Action<FocusShape<AttributeFocus>>? configure = null,
        int min = 0,
        int? max = null,
        DiagnosticSpec? presenceSpec = null,
        Quantifier quantifier = Quantifier.All,
        DiagnosticSpec? quantifierSpec = null)
    {
        if (string.IsNullOrEmpty(attributeFqn))
        {
            throw new ArgumentException("Attribute FQN must not be empty.", nameof(attributeFqn));
        }

        if (min < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(min), "Minimum count must be non-negative.");
        }

        if (max is { } m && m < min)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "Maximum count must be at least the minimum.");
        }

        var nested = new FocusShape<AttributeFocus>();
        configure?.Invoke(nested);
        var lens = Lenses.BuiltinLenses.Attributes(attributeFqn);

        LensPresenceSpec? presence = null;
        var hasPresence = min > 0 || max is not null || presenceSpec is not null;
        if (hasPresence)
        {
            presence = new LensPresenceSpec(
                Id: InternPool.Intern(presenceSpec?.Id ?? "SCRIBE050"),
                Title: presenceSpec?.Title ?? "Attribute presence constraint",
                MessageFormat: presenceSpec?.Message
                    ?? "Expected [{0}..{1}] applications of attribute '" + attributeFqn + "', observed {2}",
                Severity: presenceSpec?.Severity ?? DiagnosticSeverity.Error);
        }

        var quantifierDescriptor = BuildQuantifierSpec(
            quantifier,
            quantifierSpec,
            defaultId: quantifier == Quantifier.Any ? "SCRIBE092" : "SCRIBE093",
            defaultMessage: quantifier == Quantifier.Any
                ? "At least one application of attribute '" + attributeFqn + "' must satisfy the required checks"
                : "No application of attribute '" + attributeFqn + "' may satisfy the disallowed checks");

        return WithLens(new LensBranch<TypeFocus, AttributeFocus>(
            Lens: lens,
            Nested: nested,
            MinCount: min,
            MaxCount: max,
            Presence: presence,
            ParentOrigin: parent => parent.Origin,
            Quantifier: quantifier,
            QuantifierSpec: quantifierDescriptor,
            HopDescription: "Attributes(\"" + attributeFqn + "\")"));
    }

    internal static LensQuantifierSpec? BuildQuantifierSpec(
        Quantifier quantifier,
        DiagnosticSpec? spec,
        string defaultId,
        string defaultMessage)
    {
        if (quantifier == Quantifier.All)
        {
            return null;
        }

        return new LensQuantifierSpec(
            Id: InternPool.Intern(spec?.Id ?? defaultId),
            Title: spec?.Title ?? (quantifier == Quantifier.Any
                ? "Any-quantifier aggregate"
                : "None-quantifier aggregate"),
            MessageFormat: spec?.Message ?? defaultMessage,
            Severity: spec?.Severity ?? DiagnosticSeverity.Error);
    }

    /// <summary>
    ///     Enter the members lens: navigate every directly-declared member of the
    ///     matched type in source order, optionally filtered by
    ///     <see cref="SymbolKind"/> (field, property, method, event, nested type).
    ///     Declares a presence constraint when <paramref name="min"/> /
    ///     <paramref name="max"/> are supplied.
    /// </summary>
    /// <param name="kind">Restrict navigation to one member kind. <see langword="null"/> (default) navigates every declared member regardless of kind.</param>
    /// <param name="configure">Optional callback receiving the nested <see cref="FocusShape{MemberFocus}"/> for per-member checks.</param>
    /// <param name="min">Minimum member count required on the type.</param>
    /// <param name="max">Maximum member count allowed. <see langword="null"/> disables the upper bound.</param>
    /// <param name="presenceSpec">Override for the presence-violation diagnostic descriptor.</param>
    /// <param name="quantifier">How nested-check results aggregate across navigated members — <see cref="Quantifier.All"/> (default) emits per-child violations; <see cref="Quantifier.Any"/> requires at least one member to pass; <see cref="Quantifier.None"/> requires every member to fail.</param>
    /// <param name="quantifierSpec">Override for the aggregate diagnostic emitted when <paramref name="quantifier"/> is <see cref="Quantifier.Any"/> or <see cref="Quantifier.None"/>. Ignored for <see cref="Quantifier.All"/>.</param>
    public TypeShape Members(
        SymbolKind? kind = null,
        Action<FocusShape<MemberFocus>>? configure = null,
        int min = 0,
        int? max = null,
        DiagnosticSpec? presenceSpec = null,
        Quantifier quantifier = Quantifier.All,
        DiagnosticSpec? quantifierSpec = null)
    {
        if (min < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(min), "Minimum count must be non-negative.");
        }

        if (max is { } m && m < min)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "Maximum count must be at least the minimum.");
        }

        var nested = new FocusShape<MemberFocus>();
        configure?.Invoke(nested);
        var lens = Lenses.BuiltinLenses.Members(kind);

        LensPresenceSpec? presence = null;
        var hasPresence = min > 0 || max is not null || presenceSpec is not null;
        var kindDescription = kind?.ToString() ?? "any kind";
        if (hasPresence)
        {
            presence = new LensPresenceSpec(
                Id: InternPool.Intern(presenceSpec?.Id ?? "SCRIBE051"),
                Title: presenceSpec?.Title ?? "Member presence constraint",
                MessageFormat: presenceSpec?.Message
                    ?? "Expected [{0}..{1}] members of " + kindDescription + ", observed {2}",
                Severity: presenceSpec?.Severity ?? DiagnosticSeverity.Error);
        }

        var quantifierDescriptor = BuildQuantifierSpec(
            quantifier,
            quantifierSpec,
            defaultId: quantifier == Quantifier.Any ? "SCRIBE090" : "SCRIBE091",
            defaultMessage: quantifier == Quantifier.Any
                ? "At least one member of " + kindDescription + " must satisfy the required checks"
                : "No member of " + kindDescription + " may satisfy the disallowed checks");

        return WithLens(new LensBranch<TypeFocus, MemberFocus>(
            Lens: lens,
            Nested: nested,
            MinCount: min,
            MaxCount: max,
            Presence: presence,
            ParentOrigin: parent => parent.Origin,
            Quantifier: quantifier,
            QuantifierSpec: quantifierDescriptor,
            HopDescription: kind is null ? "Members" : "Members(" + kindDescription + ")"));
    }

    /// <summary>
    ///     Enter the base-type-chain lens: navigate the matched type's inheritance
    ///     chain from immediate base up to (but excluding) <see cref="object"/>.
    ///     Each step carries its depth — <c>0</c> = immediate base, <c>1</c> =
    ///     grandparent, and so on. Declares a presence constraint when
    ///     <paramref name="min"/> / <paramref name="max"/> are supplied;
    ///     <c>min: 1</c> means "must inherit from a non-<see cref="object"/> base",
    ///     <c>max: 0</c> means "must inherit directly from <see cref="object"/>".
    /// </summary>
    /// <param name="configure">Optional callback receiving the nested <see cref="FocusShape{BaseTypeChainFocus}"/> for per-step checks.</param>
    /// <param name="min">Minimum chain length required.</param>
    /// <param name="max">Maximum chain length allowed. <see langword="null"/> disables the upper bound.</param>
    /// <param name="presenceSpec">Override for the presence-violation diagnostic descriptor.</param>
    /// <param name="quantifier">How nested-check results aggregate across base-type-chain steps — <see cref="Quantifier.All"/> (default) emits per-child violations; <see cref="Quantifier.Any"/> requires at least one step to pass; <see cref="Quantifier.None"/> requires every step to fail.</param>
    /// <param name="quantifierSpec">Override for the aggregate diagnostic emitted when <paramref name="quantifier"/> is <see cref="Quantifier.Any"/> or <see cref="Quantifier.None"/>. Ignored for <see cref="Quantifier.All"/>.</param>
    public TypeShape BaseTypeChain(
        Action<FocusShape<BaseTypeChainFocus>>? configure = null,
        int min = 0,
        int? max = null,
        DiagnosticSpec? presenceSpec = null,
        Quantifier quantifier = Quantifier.All,
        DiagnosticSpec? quantifierSpec = null)
    {
        if (min < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(min), "Minimum count must be non-negative.");
        }

        if (max is { } m && m < min)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "Maximum count must be at least the minimum.");
        }

        var nested = new FocusShape<BaseTypeChainFocus>();
        configure?.Invoke(nested);
        var lens = Lenses.BuiltinLenses.BaseTypeChain();

        LensPresenceSpec? presence = null;
        var hasPresence = min > 0 || max is not null || presenceSpec is not null;
        if (hasPresence)
        {
            presence = new LensPresenceSpec(
                Id: InternPool.Intern(presenceSpec?.Id ?? "SCRIBE052"),
                Title: presenceSpec?.Title ?? "Base-type-chain length constraint",
                MessageFormat: presenceSpec?.Message
                    ?? "Expected [{0}..{1}] base-type-chain steps, observed {2}",
                Severity: presenceSpec?.Severity ?? DiagnosticSeverity.Error);
        }

        var quantifierDescriptor = BuildQuantifierSpec(
            quantifier,
            quantifierSpec,
            defaultId: quantifier == Quantifier.Any ? "SCRIBE094" : "SCRIBE095",
            defaultMessage: quantifier == Quantifier.Any
                ? "At least one base-type-chain step must satisfy the required checks"
                : "No base-type-chain step may satisfy the disallowed checks");

        return WithLens(new LensBranch<TypeFocus, BaseTypeChainFocus>(
            Lens: lens,
            Nested: nested,
            MinCount: min,
            MaxCount: max,
            Presence: presence,
            ParentOrigin: parent => parent.Origin,
            Quantifier: quantifier,
            QuantifierSpec: quantifierDescriptor,
            HopDescription: "BaseTypeChain"));
    }

    /// <summary>
    ///     Narrow the shape to types implementing the interface named by
    ///     <paramref name="metadataName"/>. Acts as a <em>filter</em>, not a check:
    ///     types not implementing the interface are silently skipped — no diagnostic
    ///     is produced. Contrast with <see cref="MustImplement(string, DiagnosticSpec?)"/>,
    ///     which applies to every type of the configured kind and reports a violation
    ///     on non-implementers.
    /// </summary>
    /// <remarks>
    ///     Only one primary interface selector may be declared per shape. Subsequent
    ///     calls are ignored. The selector routes collection through the ordinary
    ///     <c>CreateSyntaxProvider</c> + semantic-model lookup path — no Roslyn
    ///     fast-path equivalent to <c>ForAttributeWithMetadataName</c> exists for
    ///     interface implementation.
    /// </remarks>
    public TypeShape Implementing(string metadataName)
    {
        if (string.IsNullOrEmpty(metadataName))
        {
            throw new ArgumentException("Metadata name must not be empty.", nameof(metadataName));
        }

        return PrimaryInterfaceMetadataName is null
            ? new TypeShape(_rules, PrimaryAttributeMetadataName, InternPool.Intern(metadataName))
            : this;
    }

    /// <summary>
    ///     Generic overload of <see cref="Implementing(string)"/>. Use when the
    ///     interface's closed form is known at shape-declaration time; for open
    ///     generics (e.g. <c>IFoo&lt;&gt;</c>), supply the metadata name directly.
    /// </summary>
    public TypeShape Implementing<T>()
        where T : class
        => Implementing(MetadataName.Of(typeof(T)));

    /// <summary>
    ///     Look only at types that carry the attribute named by <paramref name="metadataName"/>.
    ///     Other types are skipped silently; use <see cref="MustHaveAttribute(string, DiagnosticSpec?)"/>
    ///     to report them. Only the first attribute filter counts.
    /// </summary>
    /// <remarks>
    ///     A generator with this filter collects through
    ///     <see cref="SyntaxValueProvider.ForAttributeWithMetadataName{T}"/>, and
    ///     <see cref="ShapeEtchContext"/> exposes the attribute's arguments.
    /// </remarks>
    /// <param name="metadataName">
    ///     CLR metadata name. A generic attribute needs its arity (<c>Ns.WidgetAttribute`1</c>), and a
    ///     nested one a plus sign (<c>Ns.Outer+WidgetAttribute</c>).
    /// </param>
    public TypeShape WithAttribute(string metadataName)
    {
        if (string.IsNullOrEmpty(metadataName))
        {
            throw new ArgumentException("Metadata name must not be empty.", nameof(metadataName));
        }

        return PrimaryAttributeMetadataName is null
            ? new TypeShape(_rules, InternPool.Intern(metadataName), PrimaryInterfaceMetadataName)
            : this;
    }

    /// <summary>
    ///     Look only at types that carry attribute <typeparamref name="T"/>. Other types are
    ///     skipped silently.
    /// </summary>
    public TypeShape WithAttribute<T>()
        where T : Attribute
        => WithAttribute(MetadataName.Of(typeof(T)));

    /// <summary>
    ///     Look only at types that pass <paramref name="predicate"/>. Other types are skipped
    ///     silently; use <see cref="Check"/> to report them. Several filters all have to pass.
    /// </summary>
    /// <remarks>
    ///     Unlike <see cref="Where(Func{TypeFocus, bool})"/>, which reports a type that fails.
    /// </remarks>
    public TypeShape Matching(Func<INamedTypeSymbol, bool> predicate)
    {
        if (predicate is null)
        {
            throw new ArgumentNullException(nameof(predicate));
        }

        return With(_rules with { Filters = _rules.Filters.Add(predicate) });
    }

    /// <summary>
    ///     Look only at types that can have instances of their own. Interfaces, abstract classes
    ///     and static classes are skipped silently.
    /// </summary>
    public TypeShape Concrete() =>
        Matching(static type =>
            type.TypeKind != TypeKind.Interface && !type.IsAbstract && !type.IsStatic);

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
        return WithCheck(new ShapeCheck(
            Id: InternPool.Intern(spec?.Id ?? defaultId),
            Title: spec?.Title ?? defaultTitle,
            MessageFormat: spec?.Message ?? defaultMessage,
            Severity: spec?.Severity ?? defaultSeverity,
            SquiggleAt: spec?.Target ?? defaultSquiggle,
            FixKind: spec?.Fix?.Kind ?? defaultFix,
            Find: (focus, comp, ct) => predicate(focus.Symbol, comp, ct)
                ? []
                : [new CheckFinding(messageArgs(focus.Symbol), properties)],
            RequiredType: requiredType));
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
    /// <param name="fix">Auto-fix kind. <see cref="FixKind.Custom"/> pairs with <paramref name="customFixTag"/>.</param>
    /// <param name="customFixTag">Tag for lookup when <paramref name="fix"/> is <see cref="FixKind.Custom"/>.</param>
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
            FixKind: fix,
            Find: (focus, comp, ct) => predicate(focus.Symbol, comp, ct)
                ? []
                : [new CheckFinding(args(focus.Symbol), properties?.Invoke(focus.Symbol))],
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
    /// <param name="fix">Auto-fix kind. <see cref="FixKind.Custom"/> pairs with <paramref name="customFixTag"/>.</param>
    /// <param name="customFixTag">Tag for lookup when <paramref name="fix"/> is <see cref="FixKind.Custom"/>.</param>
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
            FixKind: fix,
            Find: (focus, comp, ct) => CheckFinding.From(
                find(focus.Symbol, comp, ct),
                finding => messageArgs(focus.Symbol, finding),
                properties is null ? null : finding => properties(focus.Symbol, finding),
                location),
            CustomFixTag: customFixTag));
    }

    /// <summary>
    ///     Iterate declared members of each matched type. For each member satisfying
    ///     <paramref name="match"/>, emit one diagnostic (anchored per
    ///     <see cref="MemberDiagnosticSpec.Squiggle"/> on that member) with the
    ///     message arguments returned by <paramref name="messageArgs"/>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <paramref name="match"/> is an <em>offender</em> predicate —
    ///         <see langword="true"/> means "this member violates the shape". Contrast
    ///         with type-level checks where the predicate is positive.
    ///     </para>
    ///     <para>
    ///         Implicitly-declared members (synthesized record constructor parameters,
    ///         value-equality backing, etc.) are filtered before <paramref name="match"/>
    ///         runs. Members without source syntax references are also skipped.
    ///     </para>
    /// </remarks>
    /// <param name="match">Offender predicate — <see langword="true"/> reports a diagnostic.</param>
    /// <param name="spec">Diagnostic descriptor.</param>
    /// <param name="messageArgs">Message argument builder. <c>{0}</c> defaults to the type name; the user supplies any remaining args (typically the member name).</param>
    /// <param name="properties">
    ///     Optional factory producing custom <see cref="Diagnostic.Properties"/>. Invoked
    ///     once per reported diagnostic with the declaring type symbol and the offending
    ///     member symbol. Reserved keys (<c>fixKind</c>, <c>memberSquiggleAt</c>,
    ///     <c>memberName</c>, <c>customFixTag</c>) are added by the analyzer host after
    ///     the user-supplied properties and win on collision.
    /// </param>
    public TypeShape ForEachMember(
        Func<ISymbol, bool> match,
        MemberDiagnosticSpec spec,
        Func<INamedTypeSymbol, ISymbol, EquatableArray<string>>? messageArgs = null,
        Func<INamedTypeSymbol, ISymbol, ImmutableDictionary<string, string?>>? properties = null)
    {
        if (match is null)
        {
            throw new ArgumentNullException(nameof(match));
        }

        var args = messageArgs ?? (static (type, member) => EquatableArray.Create(type.Name, member.Name));

        return WithMemberCheck(spec, (type, member) => match(member)
            ? [new CheckFinding(args(type, member), properties?.Invoke(type, member))]
            : []);
    }

    /// <summary>
    ///     Look at every declared member of each matched type and report what
    ///     <paramref name="find"/> returns. Prefer this over the yes-or-no form when the message or
    ///     the fix needs what was found, or when one member can have several problems.
    /// </summary>
    /// <remarks>Implicitly declared members and members without source are skipped.</remarks>
    /// <typeparam name="TFinding">What the search returns, such as an attribute or a type.</typeparam>
    /// <param name="find">Returns everything wrong with a member, or nothing.</param>
    /// <param name="spec">Diagnostic descriptor.</param>
    /// <param name="messageArgs">Builds the message arguments from the type, the member and one finding.</param>
    /// <param name="properties">Optional <see cref="Diagnostic.Properties"/> for a code fix.</param>
    /// <param name="location">
    ///     Optional location of a finding. Where it returns <see langword="null"/>,
    ///     <see cref="MemberDiagnosticSpec.Squiggle"/> applies.
    /// </param>
    public TypeShape ForEachMember<TFinding>(
        Func<ISymbol, IEnumerable<TFinding>> find,
        MemberDiagnosticSpec spec,
        Func<INamedTypeSymbol, ISymbol, TFinding, EquatableArray<string>> messageArgs,
        Func<INamedTypeSymbol, ISymbol, TFinding, ImmutableDictionary<string, string?>>? properties = null,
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

        return WithMemberCheck(spec, (type, member) => CheckFinding.From(
            find(member),
            finding => messageArgs(type, member, finding),
            properties is null ? null : finding => properties(type, member, finding),
            location));
    }

    private TypeShape WithMemberCheck(
        MemberDiagnosticSpec spec, Func<INamedTypeSymbol, ISymbol, IEnumerable<CheckFinding>> find)
    {
        if (string.IsNullOrEmpty(spec.Id))
        {
            throw new ArgumentException("MemberDiagnosticSpec.Id must not be empty.", nameof(spec));
        }

        var check = new MemberCheck(
            Id: InternPool.Intern(spec.Id),
            Title: spec.Title,
            MessageFormat: spec.Message,
            Severity: spec.Severity,
            SquiggleAt: spec.Squiggle,
            FixKind: spec.Fix,
            CustomFixTag: spec.CustomFixTag,
            Find: find);
        return With(_rules with { MemberChecks = _rules.MemberChecks.Add(check) });
    }
}
