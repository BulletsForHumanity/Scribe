using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     Describes the project itself, for generators and rules that depend on an attribute such as
///     <c>[assembly: GenerateConverters]</c>. <see cref="Stencil.Assembly"/> starts one.
/// </summary>
/// <remarks>
///     <para>A rule reports at the attribute that the first <see cref="WithAttribute(string)"/> names. Without one,
///     its diagnostic belongs to the project and has no place in a file.</para>
///     <para>There is one match, also when the attribute is there several times. Its <c>Attribute</c> reads the first.
///     The others are in <c>Symbol.GetAttributes()</c>.</para>
/// </remarks>
public sealed class AssemblyShape : Shape
{
    private readonly AssemblyRules _rules;

    internal AssemblyShape(string? firstRuleId)
        : this(new(ImmutableArray<SymbolFilter>.Empty, ImmutableArray<ShapeCheck>.Empty, firstRuleId), label: default)
    {
    }

    private AssemblyShape(AssemblyRules rules, ShapeLabel label)
        : base(label) => _rules = rules;

    private protected override ShapeDefinition CreateDefinition() => new AssemblyDefinition(_rules, Label.Name);

    internal override Shape WithRule(ShapeCheck check) =>
        With(_rules with { Checks = _rules.Checks.Add(RuleIds.Apply(_rules.FirstRuleId, check)) });

    internal override Shape WithLabel(ShapeLabel label) => new AssemblyShape(_rules, label);

    internal override Shape WithoutRules() => With(_rules with { Checks = ImmutableArray<ShapeCheck>.Empty });

    internal override Shape AddFilter(SymbolFilter filter) => WithFilter(filter);

    internal override bool HasFiltersOf(Shape other) =>
        other is AssemblyShape { _rules: var rules } && rules.Filters == _rules.Filters;

    private AssemblyShape With(AssemblyRules rules) => new(rules, Label);

    private AssemblyShape WithFilter(SymbolFilter filter) =>
        With(_rules with { Filters = _rules.Filters.Add(filter) });

    /// <summary>
    ///     Match only when the project has the assembly attribute named by <paramref name="metadataName"/>. A second
    ///     call asks for both attributes.
    /// </summary>
    /// <remarks>
    ///     The arguments of the first are in <see cref="ShapeMatch{TSymbol}.Attribute"/>. It is also the fastest
    ///     filter for a generator, because the compiler keeps an index of attributes.
    /// </remarks>
    /// <param name="metadataName">CLR metadata name, with the arity of a generic attribute.</param>
    public AssemblyShape WithAttribute(string metadataName) =>
        WithFilter(SymbolFilter.WithAttribute(ValidName(metadataName)));

    /// <summary>Match only when the project has the assembly attribute <typeparamref name="T"/>.</summary>
    public AssemblyShape WithAttribute<T>()
        where T : Attribute
        => WithAttribute(MetadataName.Of(typeof(T)));

    /// <summary>Match only when the project has <paramref name="attribute"/>, and check its rules there.</summary>
    public AssemblyShape WithAttribute(AttributeShape attribute) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(WithAttribute(attribute.Name));

    /// <summary>
    ///     Match only when the project passes <paramref name="predicate"/>. Use <see cref="Check"/> to report the
    ///     others.
    /// </summary>
    public AssemblyShape Matching(Func<IAssemblySymbol, bool> predicate) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : WithFilter(SymbolFilter.Where(symbol => predicate((IAssemblySymbol)symbol)));

    /// <summary>
    ///     Also look at referenced projects and packages. Only models from a generator include them: a project
    ///     reports its own mistakes.
    /// </summary>
    /// <remarks>Needs a <c>WithAttribute</c> filter.</remarks>
    public AssemblyShape IncludingReferences() => With(_rules with { IncludesReferences = true });

    /// <summary>Build a model, for a generator. An analyzer doesn't need one.</summary>
    /// <example>
    ///     <code>
    ///         Shape&lt;Settings&gt; settings = Stencil.Assembly()
    ///             .WithAttribute("Shop.GenerateConvertersAttribute")
    ///             .Select(project =&gt; new Settings(project.Attribute.Named&lt;string&gt;("Namespace", project.Name)));
    ///     </code>
    /// </example>
    /// <typeparam name="TModel">Has to compare by value. Hold strings, never a symbol.</typeparam>
    public Shape<TModel> Select<TModel>(ModelSelector<IAssemblySymbol, TModel> selector)
        where TModel : IEquatable<TModel> =>
        Shape<TModel>.From(Definition, selector);

    /// <summary>
    ///     Add your own rule. <paramref name="predicate"/> returns <see langword="true"/> when the project is fine.
    /// </summary>
    /// <param name="predicate">Whether the project satisfies the rule.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message. <c>{0}</c> is the name of the assembly.</param>
    /// <param name="severity">Severity.</param>
    public AssemblyShape Check(
        Func<IAssemblySymbol, Compilation, CancellationToken, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : AddRule(id, title, message, severity, (symbol, compilation, ct) =>
                predicate((IAssemblySymbol)symbol, compilation, ct)
                    ? []
                    : [new CheckFinding(EquatableArray.Create(symbol.Name))]);

    /// <summary>
    ///     Add your own rule that returns what is wrong. Each finding is reported, with its own message and location.
    /// </summary>
    /// <typeparam name="TFinding">What the search returns, such as an attribute.</typeparam>
    /// <param name="find">Returns everything wrong with the project, or nothing.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message for <paramref name="messageArgs"/>.</param>
    /// <param name="messageArgs">Builds the message arguments from the assembly and one finding.</param>
    /// <param name="severity">Severity.</param>
    /// <param name="location">
    ///     Where a finding is, in the compilation's own source. Without it, that is the attribute of the shape.
    /// </param>
    public AssemblyShape CheckEach<TFinding>(
        Func<IAssemblySymbol, Compilation, CancellationToken, IEnumerable<TFinding>> find,
        string id,
        string title,
        string message,
        Func<IAssemblySymbol, TFinding, EquatableArray<string>> messageArgs,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning,
        Func<TFinding, Location?>? location = null) =>
        find is null ? throw new ArgumentNullException(nameof(find))
        : messageArgs is null ? throw new ArgumentNullException(nameof(messageArgs))
        : AddRule(id, title, message, severity, (symbol, compilation, ct) => CheckFinding.From(
            find((IAssemblySymbol)symbol, compilation, ct),
            finding => messageArgs((IAssemblySymbol)symbol, finding),
            properties: null,
            location));

    private AssemblyShape AddRule(
        string id,
        string title,
        string message,
        DiagnosticSeverity severity,
        Func<ISymbol, Compilation, CancellationToken, IEnumerable<CheckFinding>> find) =>
        (AssemblyShape)WithRule(new ShapeCheck(
            Id: string.IsNullOrEmpty(id)
                ? throw new ArgumentException("Diagnostic id must not be empty.", nameof(id))
                : InternPool.Intern(id),
            Title: title,
            MessageFormat: message,
            Severity: severity,
            SquiggleAt: SquiggleAt.AttributeList,
            FixKind: FixKind.None,
            Find: find));
}

/// <summary>The immutable rules of an assembly shape.</summary>
internal sealed record AssemblyRules(
    ImmutableArray<SymbolFilter> Filters,
    ImmutableArray<ShapeCheck> Checks,
    string? FirstRuleId,
    bool IncludesReferences = false);

/// <summary>A shape of the assembly.</summary>
internal sealed class AssemblyDefinition(AssemblyRules rules, string? name) : ShapeDefinition
{
    public override string? FirstRuleId => rules.FirstRuleId;

    public override bool IncludesReferences => rules.IncludesReferences;

    public override string? Attribute =>
        rules.Filters.Select(static filter => filter.Attribute).FirstOrDefault(static name => name is not null);

    public override ImmutableArray<string> FilterTypes => SymbolFilter.FilterTypes(rules.Filters);

    public override IEnumerable<string> NamedTypes => rules.Filters.SelectMany(static filter => filter.NamedTypes);

    public override ImmutableArray<SymbolKind> RegisteredKinds => ImmutableArray<SymbolKind>.Empty;

    public override IEnumerable<ShapeCheck> Checks => rules.Checks;

    public override bool Covers(ShapeDefinition other) =>
        other is AssemblyDefinition { Rules: var others } && rules.Filters.All(others.Filters.Contains);

    private AssemblyRules Rules => rules;

    protected override ShapeDefinition Without(ICollection<ShapeCheck> checks) =>
        new AssemblyDefinition(rules with { Checks = rules.Checks.RemoveAll(check => checks.Contains(check.Unnamed)) }, name);

    public override string Describe(bool plural) =>
        name is not null ? Wording.Noun(name, plural) : Wording.Describe("project", rules.Filters, plural);

    public override IEnumerable<ISymbol> SymbolsIn(ISymbol registered) => [];

    public override IEnumerable<ISymbol> SymbolsOf(INamedTypeSymbol type) => [];

    public override IEnumerable<ISymbol>? PartsOf(ISymbol owner) => null;

    // The compiler's attribute index has assembly attributes at the file that they are in.
    public override bool MatchesNode(SyntaxNode node) => node is CompilationUnitSyntax;

    public override ISymbol? SymbolOf(SyntaxNode node, SemanticModel model, CancellationToken ct) =>
        model.Compilation.Assembly;

    public override bool AppliesTo(ISymbol symbol, Compilation compilation) =>
        symbol is IAssemblySymbol && rules.Filters.All(filter => filter.Passes(symbol, compilation));

    // An assembly's own locations are all the files in it.
    public override Location? LocationOf(ISymbol symbol) =>
        Attribute is { } attribute && AttributeSchema.Find(symbol, attribute)?.ApplicationSyntaxReference is { } reference
            ? Location.Create(reference.SyntaxTree, reference.Span)
            : null;

    public override IEnumerable<ISymbol> CandidatesInReferences(Compilation compilation, CancellationToken ct) =>
        compilation.SourceModule.ReferencedAssemblySymbols;

    public override List<ShapeViolation> Evaluate(ISymbol symbol, Compilation compilation, CancellationToken ct)
    {
        var violations = new List<ShapeViolation>();
        Location? place = null;
        foreach (var check in rules.Checks)
        {
            ct.ThrowIfCancellationRequested();
            violations.AddRange(check.Find(symbol, compilation, ct).Select(finding => ShapeViolation.Of(
                check, symbol, finding with { Location = finding.Location ?? (place ??= LocationOf(symbol) ?? Location.None) })));
        }

        return violations;
    }

    protected override IEnumerable<DiagnosticDescriptor> CollectDescriptors() =>
        rules.Checks.Select(static check => check.Descriptor);
}
