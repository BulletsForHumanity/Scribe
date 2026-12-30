using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     The loops that the links of one relation form. Each type is searched once, however many links there are,
///     and only types that lead to each other are searched for the way back. Not thread-safe.
/// </summary>
internal sealed class RelationLoops(RelationLinks links, Compilation compilation)
{
    // Types are numbered in the order they are found.
    private readonly Dictionary<ISymbol, int> _numbers = new(SymbolEqualityComparer.Default);
    private readonly List<ISymbol> _types = [];
    private readonly Dictionary<int, int[]> _next = [];

    // Types with the same group lead to each other.
    private readonly Dictionary<int, int> _groups = [];

    public IReadOnlyList<ISymbol>? PathBack(RelationLink link, CancellationToken ct)
    {
        var source = NumberOf(link.Source);
        var target = NumberOf(link.Target);
        if (!_groups.ContainsKey(source))
        {
            Group(source, ct);
        }

        // The link leads from the source to the target, so the target has a group by now.
        if (_groups[source] != _groups[target])
        {
            return null;
        }

        var cameFrom = new Dictionary<int, int> { [target] = source };
        var queue = new Queue<int>([target]);
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            if (current == source)
            {
                break;
            }

            foreach (var next in Next(current, ct))
            {
                if (_groups[next] == _groups[source] && !cameFrom.ContainsKey(next))
                {
                    cameFrom.Add(next, current);
                    queue.Enqueue(next);
                }
            }
        }

        var path = new List<ISymbol> { _types[source] };
        var step = source;
        do
        {
            step = cameFrom[step];
            path.Add(_types[step]);
        }
        while (step != source);

        path.Reverse();
        return path;
    }

    // Tarjan's algorithm for strongly connected components, without recursion because a chain can be long.
    // A group is only stored when it is complete, so a search that was cancelled can start again.
    private void Group(int start, CancellationToken ct)
    {
        var order = new Dictionary<int, int>();
        var lowest = new Dictionary<int, int>();
        var open = new Stack<int>();
        var path = new Stack<(int Type, int Next)>();
        Enter(start);
        while (path.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (type, position) = path.Pop();
            var next = Next(type, ct);
            if (position < next.Length)
            {
                path.Push((type, position + 1));
                if (order.TryGetValue(next[position], out var seen))
                {
                    if (!_groups.ContainsKey(next[position]))
                    {
                        lowest[type] = Math.Min(lowest[type], seen);
                    }
                }
                else if (!_groups.ContainsKey(next[position]))
                {
                    Enter(next[position]);
                }

                continue;
            }

            if (lowest[type] == order[type])
            {
                int member;
                do
                {
                    member = open.Pop();
                    _groups[member] = type;
                }
                while (member != type);
            }
            else
            {
                // It leads back to a type before it, so it isn't the first one.
                var before = path.Peek().Type;
                lowest[before] = Math.Min(lowest[before], lowest[type]);
            }
        }

        void Enter(int type)
        {
            order.Add(type, order.Count);
            lowest.Add(type, order[type]);
            open.Push(type);
            path.Push((type, 0));
        }
    }

    private int[] Next(int type, CancellationToken ct)
    {
        if (!_next.TryGetValue(type, out var next))
        {
            next = links.Source.Definition.AppliesTo(_types[type], compilation)
                ? [.. links.From(_types[type], compilation, ct).Select(link => NumberOf(link.Target)).Distinct()]
                : [];
            _next.Add(type, next);
        }

        return next;
    }

    private int NumberOf(ISymbol type)
    {
        if (!_numbers.TryGetValue(type.OriginalDefinition, out var number))
        {
            _numbers.Add(type.OriginalDefinition, number = _types.Count);
            _types.Add(type.OriginalDefinition);
        }

        return number;
    }
}
