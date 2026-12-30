using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     Asks a shape only once per compilation whether it applies to a symbol. This is for rules that look at code,
///     where the same few types turn up in thousands of places.
/// </summary>
internal sealed class RememberedMatches(ShapeDefinition shape)
{
    // The author's own filter may tell Box<string?> from Box<string>.
    private readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<ISymbol, bool>> _answers = new();

    public bool Contain(ISymbol symbol, Compilation compilation)
    {
        var answers = _answers.GetValue(compilation, static _ => new(SymbolEqualityComparer.IncludeNullability));
        if (!answers.TryGetValue(symbol, out var applies))
        {
            answers[symbol] = applies = shape.AppliesTo(symbol, compilation);
        }

        return applies;
    }
}
