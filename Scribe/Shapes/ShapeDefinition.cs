using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     Everything a shape knows apart from its model. Generators and analyzers decide which symbols a
///     shape looks at, and what is wrong with them, only through <see cref="AppliesTo"/> and
///     <see cref="Evaluate"/>, so they agree.
/// </summary>
internal abstract class ShapeDefinition
{
    private ImmutableArray<DiagnosticDescriptor> _descriptors;

    /// <summary>What replaces <c>SCRIBE</c> in default IDs, or <see langword="null"/>.</summary>
    public abstract string? FirstRuleId { get; }

    /// <summary>Whether generators also get symbols from referenced projects.</summary>
    public abstract bool IncludesReferences { get; }

    /// <summary>The attribute that every match carries, if the shape asks for one.</summary>
    public abstract string? Attribute { get; }

    /// <summary>
    ///     Whether the compiler's attribute index finds every symbol that <see cref="Attribute"/> marks.
    /// </summary>
    public virtual bool CanUseAttributeIndex => true;

    /// <summary>
    ///     Types of which a match has to use at least one, or empty when the shape doesn't name any.
    /// </summary>
    public abstract ImmutableArray<string> FilterTypes { get; }

    /// <summary>Every type that a filter names. Without it in the project, the filter matches nothing.</summary>
    public abstract IEnumerable<string> NamedTypes { get; }

    /// <summary>
    ///     What every match inherits from, or <see langword="null"/> when no filter asks for that.
    /// </summary>
    public virtual Ancestry? Ancestry => null;

    /// <summary>What a message calls one match, such as <c>method with [Applies]</c>.</summary>
    public abstract string Describe(bool plural);

    /// <summary>One match with its article, such as <c>an event</c>.</summary>
    public string DescribeOne() => Wording.WithArticle(Describe(plural: false));

    /// <summary>The symbols an analyzer asks the compiler for. <see cref="SymbolsIn"/> expands them.</summary>
    public abstract ImmutableArray<SymbolKind> RegisteredKinds { get; }

    /// <summary>
    ///     The candidates that belong to a symbol of <see cref="RegisteredKinds"/>: usually itself, but
    ///     the parameters of a method for a parameter shape.
    /// </summary>
    public abstract IEnumerable<ISymbol> SymbolsIn(ISymbol registered);

    /// <summary>The candidates in a type from another project: itself, or everything it contains.</summary>
    public abstract IEnumerable<ISymbol> SymbolsOf(INamedTypeSymbol type);

    /// <summary>
    ///     The candidates declared directly inside <paramref name="owner"/>, in source order, or
    ///     <see langword="null"/> when that kind of symbol can't contain any.
    /// </summary>
    public abstract IEnumerable<ISymbol>? PartsOf(ISymbol owner);

    /// <summary>Whether a syntax node may declare a match. Runs on every node, so it reads no symbols.</summary>
    public abstract bool MatchesNode(SyntaxNode node);

    /// <summary>The candidate that <paramref name="node"/> declares.</summary>
    public abstract ISymbol? SymbolOf(SyntaxNode node, SemanticModel model, CancellationToken ct);

    /// <summary>Whether <paramref name="symbol"/> has the right kind and every filter.</summary>
    public abstract bool AppliesTo(ISymbol symbol, Compilation compilation);

    /// <summary>Where a match is, for the location of its model.</summary>
    public virtual Location? LocationOf(ISymbol symbol) => DeterministicLocations.PrimaryLocation(symbol);

    /// <summary>
    ///     The candidates in referenced projects and packages. It reads only assemblies that know one of
    ///     <see cref="FilterTypes"/>, and never the project's own code.
    /// </summary>
    public virtual IEnumerable<ISymbol> CandidatesInReferences(Compilation compilation, CancellationToken ct)
    {
        var candidates = new List<ISymbol>();
        ReferencedTypes.Visit(
            compilation,
            FilterTypes,
            type => candidates.AddRange(SymbolsOf(type)),
            ct);
        return candidates;
    }

    /// <summary>What is wrong with a match.</summary>
    public abstract List<ShapeViolation> Evaluate(ISymbol symbol, Compilation compilation, CancellationToken ct);

    /// <summary>The checks that can carry fix data.</summary>
    public abstract IEnumerable<ShapeCheck> Checks { get; }

    /// <summary>
    ///     Whether this shape surely matches everything that <paramref name="other"/> does, because
    ///     <paramref name="other"/> was built from it, or from the same start, by adding filters.
    /// </summary>
    public abstract bool Covers(ShapeDefinition other);

    /// <summary>The same shape without some of its <see cref="Checks"/>.</summary>
    protected abstract ShapeDefinition Without(ICollection<ShapeCheck> checks);

    /// <summary>
    ///     Leaves each check to one shape only, so that a rule isn't reported twice when several shapes are built
    ///     from one that has it.
    /// </summary>
    public static ShapeDefinition[] WithoutRepeatedChecks(IEnumerable<ShapeDefinition> shapes)
    {
        var result = shapes.ToArray();
        for (var i = 0; i < result.Length; i++)
        {
            var reported = new HashSet<ShapeCheck>(
                result.Where((other, j) => j != i && other.Covers(result[i])).SelectMany(static other => other.Checks).Select(static check => check.Unnamed));
            if (result[i].Checks.Any(check => reported.Contains(check.Unnamed)))
            {
                result[i] = result[i].Without(reported);
            }
        }

        return result;
    }

    /// <summary>The same shape without the checks that read code, for a generator that needs only the others.</summary>
    public ShapeDefinition WithoutCodeChecks()
    {
        var reading = Checks.Where(static check => check.Forbidden is not null).Select(static check => check.Unnamed).ToList();
        return reading.Count == 0 ? this : Without(reading);
    }

    /// <summary>IDs of <see cref="Checks"/>.</summary>
    public IEnumerable<string> CheckIds => Checks.Select(static check => check.Id);

    /// <summary>Every descriptor that <see cref="Evaluate"/> can report.</summary>
    public ImmutableArray<DiagnosticDescriptor> Descriptors
    {
        get
        {
            if (_descriptors.IsDefault)
            {
                var descriptors = CollectDescriptors();
                if (RequiredTypes().Any())
                {
                    descriptors = descriptors.Append(ShapeDescriptors.UnresolvedType(FirstRuleId));
                }

                _descriptors = descriptors.Distinct().ToImmutableArray();
            }

            return _descriptors;
        }
    }

    /// <summary>Types that a check can't work without.</summary>
    public virtual IEnumerable<(string CheckId, string TypeName)> RequiredTypes() =>
        Required(Checks);

    protected static IEnumerable<(string CheckId, string TypeName)> Required(IEnumerable<ShapeCheck> checks) =>
        checks
            .Where(static check => check.RequiredType is not null)
            .Select(static check => (check.Id, check.RequiredType!))
            .Distinct();

    protected abstract IEnumerable<DiagnosticDescriptor> CollectDescriptors();

    /// <summary>Run checks against one symbol.</summary>
    protected static void Run(
        ImmutableArray<ShapeCheck> checks,
        ISymbol symbol,
        Compilation compilation,
        List<ShapeViolation> violations,
        CancellationToken ct)
    {
        foreach (var check in checks)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var finding in check.Find(symbol, compilation, ct))
            {
                violations.Add(ShapeViolation.Of(check, symbol, finding));
            }
        }
    }
}
