using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     Describes something that a type or a method contains. <see cref="Stencil.Methods"/>,
///     <see cref="Stencil.Parameters"/> and the like start one.
/// </summary>
/// <remarks>
///     <c>Must*</c>, <c>Should*</c> and <c>Could*</c> report an error, a warning and a suggestion.
///     Everything else skips silently.
/// </remarks>
/// <typeparam name="TSymbol">The compiler's symbol for it.</typeparam>
/// <typeparam name="TSelf">The shape itself, so that calls can be chained.</typeparam>
public abstract partial class SymbolShape<TSymbol, TSelf> : Shape
    where TSymbol : class, ISymbol
    where TSelf : SymbolShape<TSymbol, TSelf>
{
    private protected SymbolShape(MemberRules rules, ShapeLabel label)
        : base(label) => Rules = rules;

    internal MemberRules Rules { get; }

    private protected abstract TSelf Create(MemberRules rules, ShapeLabel label);

    private protected sealed override ShapeDefinition CreateDefinition() => new MemberDefinition(Rules, Label.Name);

    internal sealed override Shape WithRule(ShapeCheck check) => AddRule(check);

    internal sealed override Shape WithLabel(ShapeLabel label) => Create(Rules, label);

    internal sealed override Shape WithoutRules() =>
        With(Rules with { Checks = ImmutableArray<ShapeCheck>.Empty });

    internal sealed override Shape WithMarker(SymbolFilter marker) => WithFilter(marker);

    internal sealed override bool HasMarkersOf(Shape other) =>
        other is TSelf { Rules: var rules } && rules.Subject == Rules.Subject && rules.Filters == Rules.Filters;

    private protected TSelf With(MemberRules rules) => Create(rules, Label);

    private protected TSelf WithFilter(SymbolFilter filter) =>
        With(Rules with { Filters = Rules.Filters.Add(filter) });

    // ───────────────────────────────────────────────────────────────
    //  Markers
    // ───────────────────────────────────────────────────────────────

    /// <summary>
    ///     Look only at symbols whose name matches a regular expression, such as <c>^On</c>. Use
    ///     <see cref="MustBeNamed(string, DiagnosticSpec?)"/> to report the others.
    /// </summary>
    /// <remarks>Operators and constructors have the names the runtime gives them: <c>op_Addition</c>, <c>.ctor</c>.</remarks>
    public TSelf Named(string pattern) => WithFilter(SymbolFilter.Named(ValidPattern(pattern)));

    /// <summary>
    ///     Look only at symbols that carry the attribute named by <paramref name="metadataName"/>. Use
    ///     <see cref="MustHaveAttribute(string, DiagnosticSpec?)"/> to report the others. A second call
    ///     asks for both attributes.
    /// </summary>
    /// <param name="metadataName">CLR metadata name, with the arity of a generic attribute (<c>Ns.AppliesAttribute`1</c>).</param>
    public TSelf WithAttribute(string metadataName) =>
        WithFilter(SymbolFilter.WithAttribute(ValidName(metadataName)));

    /// <summary>Look only at symbols that carry attribute <typeparamref name="T"/>.</summary>
    public TSelf WithAttribute<T>()
        where T : Attribute
        => WithAttribute(MetadataName.Of(typeof(T)));

    /// <summary>Look only at symbols that carry <paramref name="attribute"/>, and check its rules there.</summary>
    public TSelf WithAttribute(AttributeShape attribute) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(WithAttribute(attribute.Name));

    /// <summary>Require <paramref name="attribute"/>, and check its rules.</summary>
    public TSelf MustHaveAttribute(AttributeShape attribute, DiagnosticSpec? spec = null) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(MustHaveAttribute(attribute.Name, spec));

    /// <summary>As <see cref="MustHaveAttribute(AttributeShape, DiagnosticSpec?)"/>, but a missing attribute is a warning.</summary>
    public TSelf ShouldHaveAttribute(AttributeShape attribute, DiagnosticSpec? spec = null) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(ShouldHaveAttribute(attribute.Name, spec));

    /// <summary>As <see cref="MustHaveAttribute(AttributeShape, DiagnosticSpec?)"/>, but a missing attribute is a suggestion.</summary>
    public TSelf CouldHaveAttribute(AttributeShape attribute, DiagnosticSpec? spec = null) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(CouldHaveAttribute(attribute.Name, spec));

    /// <summary>
    ///     Look only at symbols whose namespace matches a regular expression. The global namespace is an
    ///     empty string.
    /// </summary>
    public TSelf InNamespace(string pattern) => WithFilter(SymbolFilter.InNamespace(ValidPattern(pattern)));

    /// <summary>
    ///     Look only at symbols that sit directly inside a match of <paramref name="owner"/>. Only its
    ///     markers count, not its rules. Use <see cref="MustBeDeclaredIn"/> to report the others.
    /// </summary>
    public TSelf DeclaredIn(Shape owner) =>
        WithFilter(SymbolFilter.InsideOf(owner ?? throw new ArgumentNullException(nameof(owner))));

    /// <summary>
    ///     Look only at symbols that pass <paramref name="predicate"/>. Use <see cref="Check"/> to report
    ///     the others.
    /// </summary>
    public TSelf Matching(Func<TSymbol, bool> predicate) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : WithFilter(SymbolFilter.Where(symbol => predicate((TSymbol)symbol)));

    /// <summary>
    ///     Also look at referenced projects and packages. Only models from a generator include them: a
    ///     project reports its own mistakes.
    /// </summary>
    /// <remarks>Needs a <c>WithAttribute</c> marker, or a <c>DeclaredIn</c> whose shape has a marker type.</remarks>
    public TSelf IncludingReferences() => With(Rules with { IncludesReferences = true });

    // ───────────────────────────────────────────────────────────────
    //  Model
    // ───────────────────────────────────────────────────────────────

    /// <summary>Build a model from every match, for a generator. An analyzer doesn't need one.</summary>
    /// <typeparam name="TModel">Has to compare by value. Hold strings, never a symbol.</typeparam>
    public Shape<TModel> Select<TModel>(ModelSelector<TSymbol, TModel> selector)
        where TModel : IEquatable<TModel> =>
        Shape<TModel>.From(Definition, selector);

    // ───────────────────────────────────────────────────────────────
    //  Rules without a table row
    // ───────────────────────────────────────────────────────────────

    /// <summary>
    ///     Require every match to sit directly inside a match of <paramref name="owner"/>, such as apply
    ///     methods in an aggregate. Only the markers of <paramref name="owner"/> count.
    /// </summary>
    public TSelf MustBeDeclaredIn(Shape owner, DiagnosticSpec? spec = null)
    {
        var filter = SymbolFilter.InsideOf(owner ?? throw new ArgumentNullException(nameof(owner)));
        return AddCheck(
            defaultId: "SCRIBE115",
            defaultTitle: "Member must be declared in the right place",
            defaultMessage: "Member '{0}' must be declared in {1}",
            defaultSeverity: DiagnosticSeverity.Error,
            defaultSquiggle: SquiggleAt.Identifier,
            defaultFix: FixKind.None,
            predicate: (symbol, compilation, _) => filter.Passes(symbol, compilation),
            messageArgs: symbol =>
                EquatableArray.Create(Wording.NameOf(symbol), owner.Definition.DescribeOne()),
            spec: spec);
    }

    /// <summary>Warning-level variant of <see cref="MustBeDeclaredIn"/>.</summary>
    public TSelf ShouldBeDeclaredIn(Shape owner, DiagnosticSpec? spec = null) =>
        MustBeDeclaredIn(owner, SeverityVariants.WithSeverity(spec, DiagnosticSeverity.Warning));

    /// <summary>Info-level variant of <see cref="MustBeDeclaredIn"/>.</summary>
    public TSelf CouldBeDeclaredIn(Shape owner, DiagnosticSpec? spec = null) =>
        MustBeDeclaredIn(owner, SeverityVariants.WithSeverity(spec, DiagnosticSeverity.Info));

    /// <summary>
    ///     Add your own rule. <paramref name="predicate"/> returns <see langword="true"/> when the symbol
    ///     is fine.
    /// </summary>
    /// <param name="predicate">Whether the symbol satisfies the rule.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message. <c>{0}</c> is the symbol's name unless <paramref name="messageArgs"/> says otherwise.</param>
    /// <param name="severity">Severity.</param>
    /// <param name="squiggle">What the diagnostic underlines.</param>
    /// <param name="messageArgs">Builds the message arguments.</param>
    /// <param name="customFixTag">Tag of the code fix registered for this rule, if any.</param>
    /// <param name="properties">Data for that code fix.</param>
    public TSelf Check(
        Func<TSymbol, Compilation, CancellationToken, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning,
        SquiggleAt squiggle = SquiggleAt.Identifier,
        Func<TSymbol, EquatableArray<string>>? messageArgs = null,
        string? customFixTag = null,
        Func<TSymbol, ImmutableDictionary<string, string?>>? properties = null)
    {
        if (predicate is null)
        {
            throw new ArgumentNullException(nameof(predicate));
        }

        var args = messageArgs ?? (static symbol => EquatableArray.Create(Wording.NameOf(symbol)));
        return AddRule(CustomCheck(
            id, title, message, severity, squiggle, customFixTag,
            (symbol, compilation, ct) => predicate((TSymbol)symbol, compilation, ct)
                ? []
                : [new CheckFinding(args((TSymbol)symbol), properties?.Invoke((TSymbol)symbol))]));
    }

    /// <summary>
    ///     Add your own rule that returns what is wrong. Each finding is reported, with its own message
    ///     and location.
    /// </summary>
    /// <typeparam name="TFinding">What the search returns, such as an attribute or a type.</typeparam>
    /// <param name="find">Returns everything wrong with the symbol, or nothing.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message for <paramref name="messageArgs"/>.</param>
    /// <param name="messageArgs">Builds the message arguments from the symbol and one finding.</param>
    /// <param name="severity">Severity.</param>
    /// <param name="squiggle">What to underline for a finding without a <paramref name="location"/>.</param>
    /// <param name="location">Where a finding is, in the compilation's own source.</param>
    /// <param name="customFixTag">Tag of the code fix registered for this rule, if any.</param>
    /// <param name="properties">Data for that code fix.</param>
    public TSelf CheckEach<TFinding>(
        Func<TSymbol, Compilation, CancellationToken, IEnumerable<TFinding>> find,
        string id,
        string title,
        string message,
        Func<TSymbol, TFinding, EquatableArray<string>> messageArgs,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning,
        SquiggleAt squiggle = SquiggleAt.Identifier,
        Func<TFinding, Location?>? location = null,
        string? customFixTag = null,
        Func<TSymbol, TFinding, ImmutableDictionary<string, string?>>? properties = null)
    {
        if (find is null)
        {
            throw new ArgumentNullException(nameof(find));
        }

        if (messageArgs is null)
        {
            throw new ArgumentNullException(nameof(messageArgs));
        }

        return AddRule(CustomCheck(
            id, title, message, severity, squiggle, customFixTag,
            (symbol, compilation, ct) => CheckFinding.From(
                find((TSymbol)symbol, compilation, ct),
                finding => messageArgs((TSymbol)symbol, finding),
                properties is null ? null : finding => properties((TSymbol)symbol, finding),
                location)));
    }

    private protected TSelf AddCheck(
        string defaultId,
        string defaultTitle,
        string defaultMessage,
        DiagnosticSeverity defaultSeverity,
        SquiggleAt defaultSquiggle,
        FixKind defaultFix,
        Func<TSymbol, Compilation, CancellationToken, bool> predicate,
        Func<TSymbol, EquatableArray<string>> messageArgs,
        DiagnosticSpec? spec,
        (string Key, string Value)? fixProperty = null)
    {
        var properties = fixProperty is { } property
            ? ImmutableDictionary<string, string?>.Empty.Add(property.Key, property.Value)
            : null;
        var diagnostic = RuleIds.Resolve(
            spec, new DiagnosticSpec(defaultId, InTermsOfSubject(defaultTitle), InTermsOfSubject(defaultMessage)), defaultSeverity);
        return AddRule(new ShapeCheck(
            Id: diagnostic.Id!,
            Title: diagnostic.Title!,
            MessageFormat: diagnostic.Message!,
            Severity: diagnostic.Severity!.Value,
            SquiggleAt: diagnostic.Target ?? defaultSquiggle,
            FixKind: spec?.Fix?.Kind ?? defaultFix,
            Find: (symbol, compilation, ct) => predicate((TSymbol)symbol, compilation, ct)
                ? []
                : [new CheckFinding(messageArgs((TSymbol)symbol), properties)]));
    }

    private TSelf AddRule(ShapeCheck check) => With(Rules with { Checks = Rules.Checks.Add(RuleIds.Apply(Rules.FirstRuleId, check)) });

    // Rules that several kinds share say "Member". The message should name the kind.
    private string InTermsOfSubject(string text)
    {
        const string placeholder = "Member ";
        var noun = Rules.Subject.Noun;
        return text.StartsWith(placeholder, StringComparison.Ordinal)
            ? char.ToUpperInvariant(noun[0]) + noun.Substring(1) + " " + text.Substring(placeholder.Length)
            : text;
    }

    private static ShapeCheck CustomCheck(
        string id,
        string title,
        string message,
        DiagnosticSeverity severity,
        SquiggleAt squiggle,
        string? customFixTag,
        Func<ISymbol, Compilation, CancellationToken, IEnumerable<CheckFinding>> find) =>
        new(
            Id: string.IsNullOrEmpty(id)
                ? throw new ArgumentException("Diagnostic id must not be empty.", nameof(id))
                : InternPool.Intern(id),
            Title: title,
            MessageFormat: message,
            Severity: severity,
            SquiggleAt: squiggle,
            FixKind: customFixTag is null ? FixKind.None : FixKind.Custom,
            Find: find,
            CustomFixTag: customFixTag);
}

/// <summary>Describes a member of a type.</summary>
/// <inheritdoc cref="SymbolShape{TSymbol, TSelf}"/>
public abstract partial class MemberShape<TSymbol, TSelf> : SymbolShape<TSymbol, TSelf>
    where TSymbol : class, ISymbol
    where TSelf : MemberShape<TSymbol, TSelf>
{
    private protected MemberShape(MemberRules rules, ShapeLabel label)
        : base(rules, label)
    {
    }

    /// <summary>Look only at static members.</summary>
    public TSelf Static() => WithFilter(SymbolFilter.Where(static member => member.IsStatic, "that is static"));

    /// <summary>Look only at members that aren't static.</summary>
    public TSelf Instance() => WithFilter(SymbolFilter.Where(static member => !member.IsStatic, "that is not static"));

    /// <summary>Look only at members that override an inherited one.</summary>
    public TSelf Overriding() => WithFilter(SymbolFilter.Where(static member => member.IsOverride, "that overrides another"));

    // Asking for more would only lead to code that doesn't compile.
    private static bool CanBeVirtual(ISymbol member) =>
        member is
        {
            IsStatic: false,
            DeclaredAccessibility: not Accessibility.Private,
            ContainingType: { TypeKind: TypeKind.Class, IsSealed: false },
        }
        and (IPropertySymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary });

    /// <summary>Look only at members with one of these visibilities.</summary>
    public TSelf WithVisibility(params Accessibility[] visibilities)
    {
        if (visibilities is null || visibilities.Length == 0)
        {
            throw new ArgumentException("At least one visibility is needed.", nameof(visibilities));
        }

        var allowed = visibilities.ToImmutableArray();
        return WithFilter(SymbolFilter.Where(
            member => allowed.Contains(member.DeclaredAccessibility),
            "that is " + string.Join(" or ", allowed.Select(static visibility => visibility.ToString().ToLowerInvariant()))));
    }

    /// <summary>
    ///     When a type counts these members, also count the ones it inherits, apart from private ones.
    ///     Nothing else changes: a rule on the member itself still reports it once, where it is declared.
    /// </summary>
    public TSelf IncludingInherited() => With(Rules with { IncludesInherited = true });
}
