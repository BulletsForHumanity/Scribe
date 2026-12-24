using System;
using System.Collections.Generic;
using System.Linq;

namespace Scribe.Shapes;

/// <summary>Shapes and relations that belong together, as one analyzer.</summary>
/// <remarks>
///     A shape brings all of its rules. When one shape in the set was built from another, the rules that
///     they share are reported once.
/// </remarks>
public sealed class ShapeSet : RuleSource
{
    private readonly RuleSource[] _sources;

    /// <summary>Combine <paramref name="sources"/>.</summary>
    public ShapeSet(params RuleSource[] sources)
    {
        if (sources is null || sources.Length == 0 || sources.Contains(null!))
        {
            throw new ArgumentException("At least one shape or relation is needed, and none may be null.", nameof(sources));
        }

        _sources = [.. sources];
    }

    internal override IEnumerable<ShapeDefinition> Definitions =>
        _sources.SelectMany(static source => source.Definitions);

    internal override IEnumerable<ExpectedType> Expects =>
        _sources.SelectMany(static source => source.Expects);

    internal override IEnumerable<UsageRules> Usages =>
        _sources.SelectMany(static source => source.Usages);
}
