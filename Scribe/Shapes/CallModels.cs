using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Scribe;

/// <summary>A call that a shape matched, as <c>Select</c> hands it to you to build a model from.</summary>
/// <remarks>
///     This is a <c>ref struct</c>, because it holds symbols that must not outlive the call. Put only values that
///     compare by content into the model.
/// </remarks>
public readonly ref struct CallMatch
{
    internal CallMatch(Usage usage)
    {
        Call = (IInvocationOperation)usage.Operation;
        Container = usage.Container;
        Compilation = usage.Compilation;
        CancellationToken = usage.Cancellation;
    }

    /// <summary>The call, with its method and arguments.</summary>
    public IInvocationOperation Call { get; }

    /// <summary>The member that the call is in.</summary>
    public ISymbol Container { get; }

    /// <summary>The compilation being built.</summary>
    public Compilation Compilation { get; }

    /// <summary>Cancelled when the result is no longer needed.</summary>
    public CancellationToken CancellationToken { get; }
}

/// <summary>Builds a model from a matched call.</summary>
public delegate TModel CallSelector<out TModel>(CallMatch match);

/// <summary>
///     Calls with a model, made by <see cref="CallShape.Select{TModel}"/>. A generator gets the models from
///     <see cref="ToProvider"/>.
/// </summary>
/// <typeparam name="TModel">Has to compare by value, or the generator can't cache its output.</typeparam>
public sealed class CallModels<TModel>
    where TModel : IEquatable<TModel>
{
    private readonly UsageRules _rules;
    private readonly CallSelector<TModel> _create;

    internal CallModels(UsageRules rules, CallSelector<TModel> create)
    {
        _rules = rules;
        _create = create;
    }

    /// <summary>The model of every matching call in this project, for a generator.</summary>
    /// <remarks>
    ///     In <c>app.Map("/a").Map("/b")</c>, the first call comes first. Output that depends on the models alone
    ///     stays cached until one of them changes. Calls that the compiler adds, such as <c>Add</c> for a
    ///     collection initializer, aren't included.
    /// </remarks>
    public IncrementalValuesProvider<TModel> ToProvider(IncrementalGeneratorInitializationContext context) =>
        context.SyntaxProvider
            .CreateSyntaxProvider((node, _) => node is InvocationExpressionSyntax call && MayMatch(call) && !IsContinued(call), ReadChain)
            .SelectMany(static (found, _) => found);

    /// <summary>
    ///     The models of <see cref="ToProvider"/> as one value without duplicates, for output that lists all of them.
    ///     It compares by content, so it stays cached until a model changes.
    /// </summary>
    public IncrementalValueProvider<EquatableArray<TModel>> ToCollectedProvider(IncrementalGeneratorInitializationContext context) =>
        ToProvider(context).Collect().Select(static (models, _) => EquatableArray.From(models.Distinct()));

    private bool MayMatch(InvocationExpressionSyntax call)
    {
        var name = call.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };

        // save() on a delegate is a call of Invoke, whatever the variable is called.
        return name is null || _rules.MemberNames.All(pattern => pattern.IsMatch(name) || pattern.IsMatch(nameof(Action.Invoke)));
    }

    // In a chain, the last call contains the others, so Roslyn finds it first. It is read together with them instead.
    private bool IsContinued(InvocationExpressionSyntax call)
    {
        for (ExpressionSyntax inner = call; Around(inner) is ExpressionSyntax outer && StartsOf(outer).Contains(inner); inner = outer)
        {
            if (outer is InvocationExpressionSyntax next && MayMatch(next))
            {
                return true;
            }
        }

        return false;

        static SyntaxNode? Around(ExpressionSyntax inner) => inner.Parent is SwitchExpressionArmSyntax arm ? arm.Parent : inner.Parent;
    }

    // What runs before the expression itself and can give it its value, in the order it runs.
    private static ExpressionSyntax[] StartsOf(ExpressionSyntax expression) =>
        expression switch
        {
            InvocationExpressionSyntax call => [call.Expression],
            MemberAccessExpressionSyntax access => [access.Expression],
            ElementAccessExpressionSyntax access => [access.Expression],
            ConditionalAccessExpressionSyntax access => [access.Expression, access.WhenNotNull],
            ParenthesizedExpressionSyntax inner => [inner.Expression],
            PostfixUnaryExpressionSyntax notNull => [notNull.Operand],
            AwaitExpressionSyntax awaited => [awaited.Expression],
            CastExpressionSyntax cast => [cast.Expression],
            AssignmentExpressionSyntax assignment => [assignment.Right],
            ConditionalExpressionSyntax choice => [choice.WhenTrue, choice.WhenFalse],
            SwitchExpressionSyntax choice => [.. choice.Arms.Select(static arm => arm.Expression)],
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } either => [either.Left, either.Right],
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } cast => [cast.Left],
            _ => [],
        };

    private EquatableArray<TModel> ReadChain(GeneratorSyntaxContext context, CancellationToken cancellation)
    {
        var models = new List<TModel>();
        var open = new Stack<ExpressionSyntax>([(ExpressionSyntax)context.Node]);
        while (open.Count > 0)
        {
            // The last one comes first here, so everything is in the opposite order until the end.
            var code = open.Pop();
            if (code is InvocationExpressionSyntax call && MayMatch(call) && Read(call, context.SemanticModel, cancellation) is { HasValue: true } found)
            {
                models.Add(found.Value);
            }

            foreach (var start in StartsOf(code))
            {
                open.Push(start);
            }
        }

        models.Reverse();
        return EquatableArray.From(models);
    }

    private Optional<TModel> Read(InvocationExpressionSyntax syntax, SemanticModel model, CancellationToken cancellation)
    {
        if (model.GetOperation(syntax, cancellation) is not IInvocationOperation call)
        {
            return default;
        }

        var container = model.GetEnclosingSymbol(syntax.SpanStart, cancellation);
        while (container is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            container = container.ContainingSymbol;
        }

        // The initializer of a property belongs to its hidden field.
        container = (container as IFieldSymbol)?.AssociatedSymbol ?? container;
        var usage = new Usage(call, model.Compilation, container ?? model.Compilation.GlobalNamespace, cancellation);
        return _rules.Matches(usage) ? _create(new CallMatch(usage)) : default(Optional<TModel>);
    }
}
