using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe.Shapes;

/// <summary>Something that has rules: a shape, a relation between shapes, a rule about calls, or a <see cref="ShapeSet"/> of them.</summary>
public abstract class RuleSource
{
    private protected RuleSource()
    {
    }

    internal abstract IEnumerable<ShapeDefinition> Definitions { get; }

    /// <summary>Rules about calls and the like, which are operations and not symbols.</summary>
    internal virtual IEnumerable<UsageRules> Usages => [];

    /// <summary>Types that matches name, for a code fix that creates missing ones.</summary>
    internal virtual IEnumerable<ExpectedType> Expects =>
        Definitions.SelectMany(static shape => shape.Checks).SelectMany(static check => check.Expects)
            .Concat(Usages.SelectMany(static usage => usage.Expects));

    /// <summary>
    ///     An analyzer that reports what is wrong with every match. Useful in tests. To ship
    ///     one, derive from <see cref="ShapeAnalyzer"/>.
    /// </summary>
    public DiagnosticAnalyzer ToAnalyzer() => new ShapeAnalyzer(this);
}

/// <summary>The rules of a shape that already has a model.</summary>
internal sealed class DefinitionSource : RuleSource
{
    private readonly ShapeDefinition _definition;

    public DefinitionSource(ShapeDefinition definition) => _definition = definition;

    internal override IEnumerable<ShapeDefinition> Definitions => [_definition];
}
