using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Scribe;

/// <summary>
///     Walks through the body of a member and finds out whether it can end without a certain use.
/// </summary>
/// <remarks>
///     <para>
///         The walk carries one question through the code: on the ways that lead here, has the use happened? The
///         answer can be yes, no, or both. Every <c>return</c>, <c>break</c> and <c>goto</c> notes the answer at
///         the place it leads to.
///     </para>
///     <para>
///         Loops and lambdas count as if they ran once. A <c>catch</c> counts as another way on from the end of
///         its <c>try</c>, so an exception in the middle of the <c>try</c> doesn't leave out what is there.
///     </para>
/// </remarks>
internal sealed class CodePaths
{
    [Flags]
    private enum Ways
    {
        /// <summary>No way leads here.</summary>
        None = 0,
        Without = 1,
        With = 2,
    }

    private static readonly ConditionalWeakTable<IOperation, ConcurrentDictionary<object, bool>> s_known = new();

    private readonly Func<IOperation, bool> _isUse;
    private readonly CancellationToken _cancellation;
    private readonly Dictionary<ISymbol, ILocalFunctionOperation> _localFunctions = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, (Ways Ends, Ways Throws)> _effects = new(SymbolEqualityComparer.Default);
    private Dictionary<ILabelSymbol, Ways> _jumps = new(SymbolEqualityComparer.Default);
    private Ways _returned;
    private Ways _thrown;

    private CodePaths(Func<IOperation, bool> isUse, CancellationToken cancellation)
    {
        _isUse = isUse;
        _cancellation = cancellation;
    }

    /// <summary>Whether the member around <paramref name="operation"/> can end without a use.</summary>
    /// <param name="operation">One of the uses.</param>
    /// <param name="key">Equal for uses that <paramref name="isUse"/> accepts together, so the answer is found once.</param>
    /// <param name="isUse">Whether an operation is such a use.</param>
    /// <param name="cancellation">Stops the walk.</param>
    public static bool CanSkip(IOperation operation, object key, Func<IOperation, bool> isUse, CancellationToken cancellation)
    {
        var root = operation;
        while (root.Parent is { } parent)
        {
            root = parent;
        }

        return s_known.GetValue(root, static _ => new()).GetOrAdd(key, _ => new CodePaths(isUse, cancellation).CanSkip(root));
    }

    private bool CanSkip(IOperation root)
    {
        Ways ends;
        try
        {
            ends = Walk(root, Ways.Without) | _returned;
        }
        catch (InsufficientExecutionStackException)
        {
            // Nested so deeply that following it would crash the compiler. No branch was proven to leave it out.
            return false;
        }

        // A way that throws says nothing about the others, unless there are no others.
        return (ends == Ways.None ? _thrown : ends).HasFlag(Ways.Without);
    }

    // The ways that lead out of the end of the code, for those that lead to its start.
    private Ways Walk(IOperation? code, Ways ways)
    {
        _cancellation.ThrowIfCancellationRequested();
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (code is null || ways == Ways.None)
        {
            return ways;
        }

        if (_isUse(code))
        {
            // What it is given runs first, and might throw or return.
            ways = code is ILocalFunctionOperation ? ways : WalkAll(code.ChildOperations, ways);
            ways = ways == Ways.None ? ways : Ways.With;
            if (code is IThrowOperation)
            {
                _thrown |= ways;
                return Ways.None;
            }

            return ways;
        }

        switch (code)
        {
            case IConditionalOperation conditional:
                ways = Walk(conditional.Condition, ways);
                return Walk(conditional.WhenTrue, ways) | Walk(conditional.WhenFalse, ways);

            case ISwitchOperation choice:
                return WalkSwitch(choice, ways);

            case ISwitchExpressionOperation choice:
                // Without a matching arm it throws.
                ways = Walk(choice.Value, ways);
                return choice.Arms.Aggregate(Ways.None, (all, arm) => all | Walk(arm, ways));

            case ICoalesceOperation coalesce:
                ways = Walk(coalesce.Value, ways);
                return ways | Walk(coalesce.WhenNull, ways);

            case ICoalesceAssignmentOperation assignment:
                ways = Walk(assignment.Target, ways);
                return ways | Walk(assignment.Value, ways);

            case IConditionalAccessOperation access:
                ways = Walk(access.Operation, ways);
                return ways | Walk(access.WhenNotNull, ways);

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr } both:
                ways = Walk(both.LeftOperand, ways);
                return ways | Walk(both.RightOperand, ways);

            case IBinaryOperation sum:
                // A long sum is nested as deeply as it has terms, so this doesn't call itself for each of them.
                var right = new Stack<IOperation>();
                IOperation left = sum;
                while (left is IBinaryOperation { OperatorKind: not (BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr) } inner)
                {
                    right.Push(inner.RightOperand);
                    left = inner.LeftOperand;
                }

                return WalkAll(right, Walk(left, ways));

            case ILoopOperation loop:
                return WalkLoop(loop, ways);

            case ITryOperation attempt:
                return WalkTry(attempt, ways);

            case IBranchOperation branch:
                _jumps[branch.Target] = JumpsTo(branch.Target) | ways;
                return Ways.None;

            case ILabeledOperation labeled:
                return Walk(labeled.Operation, ways | JumpsTo(labeled.Label));

            case IReturnOperation { Kind: OperationKind.Return or OperationKind.YieldBreak } end:
                _returned |= Walk(end.ReturnedValue, ways);
                return Ways.None;

            case IThrowOperation thrown:
                _thrown |= Walk(thrown.Exception, ways);
                return Ways.None;

            case IAnonymousFunctionOperation lambda:
                var (ends, throws) = WalkFunction(lambda.Body);
                return After(ways, ends == Ways.None ? throws : ends);

            case ILocalFunctionOperation:
                // Counts where it is called.
                return ways;

            case IBlockOperation block:
                FindLocalFunctions(block.Operations);
                return WalkStatements(block.Operations, ways);

            default:
                ways = WalkAll(code.ChildOperations, ways);
                return LocalFunctionOf(code) is { } called ? Call(called, ways) : ways;
        }
    }

    private void FindLocalFunctions(IEnumerable<IOperation> statements)
    {
        foreach (var local in statements.OfType<ILocalFunctionOperation>())
        {
            _localFunctions[local.Symbol] = local;
        }
    }

    private Ways WalkAll(IEnumerable<IOperation> code, Ways ways) =>
        code.Aggregate(ways, (current, next) => Walk(next, current));

    // After a jump, the code goes on at a label further down.
    private Ways WalkStatements(IEnumerable<IOperation> statements, Ways ways)
    {
        foreach (var statement in statements)
        {
            ways = statement is ILabeledOperation labeled && ways == Ways.None
                ? Walk(labeled.Operation, JumpsTo(labeled.Label))
                : Walk(statement, ways);
        }

        return ways;
    }

    private Ways WalkSwitch(ISwitchOperation choice, Ways ways)
    {
        ways = Walk(choice.Value, ways);
        FindLocalFunctions(choice.Cases.SelectMany(static section => section.Body));
        var after = CoversEveryValue(choice) ? Ways.None : ways;
        bool jumped;
        do
        {
            // `goto case` can lead to a section that was already walked through.
            jumped = false;
            foreach (var section in choice.Cases)
            {
                var start = section.Clauses.Aggregate(ways, (all, clause) => all | JumpsTo(clause.Label));
                after |= WalkStatements(section.Body, WalkAll(section.Clauses, start));
                jumped |= section.Clauses.Any(clause => (JumpsTo(clause.Label) & ~start) != Ways.None);
            }
        }
        while (jumped);

        return after | JumpsTo(choice.ExitLabel);
    }

    private Ways WalkLoop(ILoopOperation loop, Ways ways)
    {
        foreach (var part in loop.ChildOperations)
        {
            ways = Walk(part, ways);
            if (part == loop.Body)
            {
                ways |= JumpsTo(loop.ContinueLabel);
            }
        }

        var isEndless = loop is IForLoopOperation { Condition: null }
            or IForLoopOperation { Condition.ConstantValue: { HasValue: true, Value: true } }
            or IWhileLoopOperation { ConditionIsUntil: false, Condition.ConstantValue: { HasValue: true, Value: true } };
        return (isEndless ? Ways.None : ways) | JumpsTo(loop.ExitLabel);
    }

    private Ways WalkTry(ITryOperation attempt, Ways ways)
    {
        if (attempt.Finally is null)
        {
            return WalkBody();
        }

        // Every way out of the body leads through the finally.
        var (jumps, returned, thrown) = (_jumps, _returned, _thrown);
        (_jumps, _returned, _thrown) = (new(SymbolEqualityComparer.Default), Ways.None, Ways.None);
        ways = WalkBody();
        var (inner, innerReturned, innerThrown) = (_jumps, _returned, _thrown);
        (_jumps, _returned, _thrown) = (jumps, returned, thrown);

        var ends = Walk(attempt.Finally, Ways.Without);
        _returned |= After(innerReturned, ends);
        _thrown |= After(innerThrown, ends);
        foreach (var jump in inner)
        {
            _jumps[jump.Key] = JumpsTo(jump.Key) | After(jump.Value, ends);
        }

        return After(ways, ends);

        Ways WalkBody()
        {
            var end = Walk(attempt.Body, ways);
            return attempt.Catches.Aggregate(end, (all, handler) => all | Walk(handler, end)) | JumpsTo(attempt.ExitLabel);
        }
    }

    private Ways Call(IMethodSymbol localFunction, Ways ways)
    {
        var symbol = localFunction.OriginalDefinition;
        if (!_effects.TryGetValue(symbol, out var effect))
        {
            // While it calls itself, that call adds nothing.
            _effects[symbol] = (Ways.Without, Ways.None);
            if (_localFunctions.TryGetValue(symbol, out var declaration))
            {
                _effects[symbol] = effect = WalkFunction(declaration.Body);
            }
            else
            {
                effect = _effects[symbol];
            }
        }

        _thrown |= After(ways, effect.Throws);
        return After(ways, effect.Ends);
    }

    // The ways out of a function that starts without a use.
    private (Ways Ends, Ways Throws) WalkFunction(IOperation? body)
    {
        var (jumps, returned, thrown) = (_jumps, _returned, _thrown);
        (_jumps, _returned, _thrown) = (new(SymbolEqualityComparer.Default), Ways.None, Ways.None);
        var ends = Walk(body, Ways.Without) | _returned;
        var throws = _thrown;
        (_jumps, _returned, _thrown) = (jumps, returned, thrown);
        return (ends, throws);
    }

    // What follows code that was walked through on its own.
    private static Ways After(Ways ways, Ways next) =>
        next == Ways.None ? Ways.None
        : ways.HasFlag(Ways.Without) ? next | (ways & Ways.With)
        : ways;

    private Ways JumpsTo(ILabelSymbol? label) =>
        label is not null && _jumps.TryGetValue(label, out var ways) ? ways : Ways.None;

    // Without a default, only a switch on a bool is sure to run one of its sections.
    private static bool CoversEveryValue(ISwitchOperation choice)
    {
        var clauses = choice.Cases.SelectMany(static section => section.Clauses).ToList();
        return clauses.Any(static clause => clause.CaseKind == CaseKind.Default)
            || (choice.Value.Type?.SpecialType == SpecialType.System_Boolean && new object[] { true, false }.All(value => clauses.Any(clause =>
                clause is ISingleValueCaseClauseOperation { Value.ConstantValue: { HasValue: true, Value: var constant } }
                && value.Equals(constant))));
    }

    // Called, or handed on as a delegate, which counts as if it ran, like a lambda.
    private static IMethodSymbol? LocalFunctionOf(IOperation code) =>
        code switch
        {
            IInvocationOperation { TargetMethod: { MethodKind: MethodKind.LocalFunction } called } => called,
            IMethodReferenceOperation { Method: { MethodKind: MethodKind.LocalFunction } passed } => passed,
            _ => null,
        };
}
