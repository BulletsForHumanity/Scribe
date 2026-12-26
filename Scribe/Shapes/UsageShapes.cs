using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Scribe;

/// <summary>
///     Describes something that code uses, such as a method it calls or a type it names.
///     <see cref="Stencil.Calls"/>, <see cref="Stencil.TypeUses"/> and others start one.
/// </summary>
/// <remarks>This looks at one place at a time.</remarks>
/// <typeparam name="TUse">What there is to know about one use, such as the compiler's operation for a call.</typeparam>
/// <typeparam name="TSelf">The shape itself, so that calls can be chained.</typeparam>
public abstract partial class UsageShape<TUse, TSelf> : RuleSource
    where TUse : class
    where TSelf : UsageShape<TUse, TSelf>
{
    private readonly UsageRules _rules;

    internal UsageRules Rules => _rules;

    private protected UsageShape(UsageRules rules) => _rules = rules;

    private protected abstract TSelf Create(UsageRules rules);

    // "called" or "created", for messages.
    private protected abstract string Verb { get; }

    internal sealed override IEnumerable<ShapeDefinition> Definitions => [];

    internal sealed override IEnumerable<UsageRules> Usages => _rules.Checks.IsEmpty ? [] : [_rules];

    private protected TSelf With(Func<Usage, bool> filter, IEnumerable<string>? namedTypes = null, Regex? memberName = null) =>
        Create(_rules with
        {
            Filters = _rules.Filters.Add(filter),
            NamedTypes = _rules.NamedTypes.AddRange(namedTypes ?? []),
            MemberNames = memberName is null ? _rules.MemberNames : _rules.MemberNames.Add(memberName),
        });

    /// <summary>
    ///     Look only at code inside a match of any of <paramref name="places"/>, such as a type or a
    ///     method, at any depth.
    /// </summary>
    public TSelf Inside(params Shape[] places)
    {
        var definitions = DefinitionsOf(places);
        return With(usage => usage.IsInside(definitions), definitions.SelectMany(static place => place.NamedTypes));
    }

    /// <summary>Look only at code outside of every match of <paramref name="places"/>.</summary>
    public TSelf NotInside(params Shape[] places)
    {
        var definitions = DefinitionsOf(places);
        return With(usage => !usage.IsInside(definitions), definitions.SelectMany(static place => place.NamedTypes));
    }

    /// <summary>Look only at code that passes <paramref name="predicate"/>.</summary>
    public TSelf Matching(Func<TUse, bool> predicate) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : With(usage => predicate((TUse)usage.Subject));

    /// <summary>
    ///     Add your own rule. <paramref name="predicate"/> gets the use and the member it is in, and returns
    ///     <see langword="true"/> when it is fine.
    /// </summary>
    /// <param name="predicate">Whether the use satisfies the rule.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">
    ///     Message. <c>{0}</c> is what is used and <c>{1}</c> the member that uses it. For calls and other uses
    ///     of a member, <c>{2}</c> is the type it is used on.
    /// </param>
    /// <param name="severity">Severity.</param>
    public TSelf Check(
        Func<TUse, ISymbol, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : Add(null, severity, new DiagnosticSpec(id, title, message), usage =>
                predicate((TUse)usage.Subject, usage.Container)
                    ? null
                    : Finding(usage.Name, Wording.NameOf(usage.Container), usage.Owner));

    /// <summary>
    ///     Add your own rule that returns what is wrong. Each finding is reported, with its own message
    ///     and location.
    /// </summary>
    /// <typeparam name="TFinding">What the search returns, such as a type argument.</typeparam>
    /// <param name="find">Returns everything wrong with the use, or nothing.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message for <paramref name="messageArgs"/>.</param>
    /// <param name="messageArgs">Builds the message arguments from the use and one finding.</param>
    /// <param name="severity">Severity.</param>
    /// <param name="location">Where a finding is, or <see langword="null"/> for the use itself.</param>
    /// <param name="customFixTag">Tag of the code fix registered for this rule, if any.</param>
    /// <param name="properties">Data for that code fix.</param>
    public TSelf CheckEach<TFinding>(
        Func<TUse, IEnumerable<TFinding>> find,
        string id,
        string title,
        string message,
        Func<TUse, TFinding, EquatableArray<string>> messageArgs,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning,
        Func<TFinding, Location?>? location = null,
        string? customFixTag = null,
        Func<TUse, TFinding, ImmutableDictionary<string, string?>>? properties = null)
    {
        if (find is null)
        {
            throw new ArgumentNullException(nameof(find));
        }

        if (messageArgs is null)
        {
            throw new ArgumentNullException(nameof(messageArgs));
        }

        return AddEach(null, severity, new DiagnosticSpec(id, title, message), usage =>
        {
            var use = (TUse)usage.Subject;
            return CheckFinding.From(
                    find(use),
                    finding => messageArgs(use, finding),
                    properties is null ? null : finding => properties(use, finding),
                    location)
                .Select(finding => customFixTag is null ? finding : finding with
                {
                    Properties = (finding.Properties ?? ImmutableDictionary<string, string?>.Empty)
                        .SetItem("fixKind", nameof(FixKind.Custom))
                        .SetItem("customFixTag", customFixTag),
                });
        });
    }

    private TSelf Forbidden(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        Add(spec, severity, new DiagnosticSpec("SCRIBE401", "Forbidden code", "'{0}' must not be " + Verb + " here"),
            static usage => Finding(usage.Name, usage.Owner));

    private TSelf OnlyInside(DiagnosticSpec? spec, DiagnosticSeverity severity, Shape place)
    {
        var definitions = DefinitionsOf([place]);
        return Add(spec, severity, new DiagnosticSpec("SCRIBE402", "Code in the wrong place", "'{0}' must only be " + Verb + " in {1}"),
            usage => usage.IsInside(definitions)
                ? null
                : Finding(usage.Name, definitions[0].DescribeOne(), usage.Owner));
    }

    private TSelf Declared(DiagnosticSpec? spec, DiagnosticSeverity severity, Relation[] path)
    {
        var links = LinksOf(path);
        return Add(spec, severity, new DiagnosticSpec("SCRIBE403", "Undeclared use", "'{0}' is " + Verb + " in '{1}', which doesn't declare it"),
            usage =>
            {
                if (Follow(usage, links) is not { IsDeclared: false } found)
                {
                    return null;
                }

                // Only clear when there is one place to declare it.
                var owner = found.Declaring.Count == 1 ? found.Declaring[0] as INamedTypeSymbol : null;
                return found.Finding with
                {
                    Properties = owner is null
                        ? null
                        : links[links.Length - 1].Missing(owner, usage.Target!.OriginalDefinition)?.ToFix(owner),
                };
            },
            links);
    }

    private TSelf NotDeclared(DiagnosticSpec? spec, DiagnosticSeverity severity, Relation[] path)
    {
        var links = LinksOf(path);
        return Add(spec, severity, new DiagnosticSpec("SCRIBE406", "Use declared the wrong way", "'{0}' is " + Verb + " in '{1}', but '{3}' declares it differently"),
            usage => Follow(usage, links) is { IsDeclared: true } found ? found.Finding : null);
    }

    private static RelationLinks[] LinksOf(Relation[] path)
    {
        if (path is null || path.Length == 0 || path.Contains(null!))
        {
            throw new ArgumentException("At least one relation is needed, and none may be null.", nameof(path));
        }

        for (var i = 1; i < path.Length; i++)
        {
            if (!path[i].Links.Source.Definition.Covers(path[i - 1].Links.Target.Definition))
            {
                throw new ArgumentException("Each relation has to start where the one before it ends.", nameof(path));
            }
        }

        return path.Select(static relation => relation.Links).ToArray();
    }

    /// <summary>
    ///     Goes from the match around the code to the types it declares. <see langword="null"/> when there is
    ///     no match, or when nothing is used that could be declared.
    /// </summary>
    private static (bool IsDeclared, IReadOnlyList<ISymbol> Declaring, CheckFinding Finding)? Follow(Usage usage, RelationLinks[] links)
    {
        if (usage.Target is not { } target
            || usage.Enclosing.FirstOrDefault(symbol =>
                links[0].Source.Definition.AppliesTo(symbol, usage.Compilation)) is not { } start)
        {
            return null;
        }

        IReadOnlyList<ISymbol> reached = [start], declaring = [];
        foreach (var link in links)
        {
            declaring = reached;
            reached = reached
                .SelectMany(symbol => link.From(symbol, usage.Compilation, usage.Cancellation))
                .Select(static found => (ISymbol)found.Target)
                .ToList();
        }

        return (
            reached.Contains(target.OriginalDefinition, SymbolEqualityComparer.Default),
            declaring,
            Finding(usage.Name, Wording.NameOf(start), usage.Owner, Wording.NameOf(declaring.FirstOrDefault() ?? start)));
    }

    /// <summary>Reports every match with a message of its own.</summary>
    internal TSelf Report(DiagnosticSpec spec, DiagnosticSeverity severity) =>
        Add(null, severity, spec, static usage => Finding(usage.Name, usage.Owner));

    private protected TSelf Add(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        Func<Usage, CheckFinding?> judge,
        RelationLinks[]? declaredBy = null) =>
        AddEach(spec, severity, defaults, usage => judge(usage) is { } finding ? [finding] : [], declaredBy);

    private TSelf AddEach(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        Func<Usage, IEnumerable<CheckFinding>> judge,
        RelationLinks[]? declaredBy = null)
    {
        var diagnostic = RuleIds.Resolve(spec, defaults, severity);
        return Create(_rules with
        {
            Expects = _rules.Expects.AddRange((declaredBy ?? []).SelectMany(static links => links.Expects)),
            Checks = _rules.Checks.Add(new UsageCheck(
                ShapeDescriptors.Create(
                    RuleIds.Apply(_rules.FirstRuleId, diagnostic.Id!),
                    diagnostic.Title!,
                    diagnostic.Message!,
                    diagnostic.Severity!.Value),
                judge)),
        });
    }

    private protected static CheckFinding Finding(params string[] args) => new(EquatableArray.Create(args));

    private protected static ShapeDefinition[] DefinitionsOf(Shape[] places) =>
        places is null || places.Length == 0 || places.Contains(null!)
            ? throw new ArgumentException("At least one shape is needed, and none may be null.", nameof(places))
            : places.Select(static place => place.Definition).ToArray();
}

/// <summary>Describes something that code does, such as calling a method.</summary>
/// <remarks>This looks inside method bodies and initializers.</remarks>
/// <typeparam name="TOperation">The compiler's operation for it.</typeparam>
/// <typeparam name="TSelf">The shape itself, so that calls can be chained.</typeparam>
public abstract class OperationShape<TOperation, TSelf> : UsageShape<TOperation, TSelf>
    where TOperation : class, IOperation
    where TSelf : OperationShape<TOperation, TSelf>
{
    private protected OperationShape(UsageRules rules)
        : base(rules)
    {
    }

    /// <summary>
    ///     Look only at what the member does whichever way its branches go. It counts when the use is outside of
    ///     every branch, and also when both sides of an <c>if</c> or every arm of a <c>switch</c> have one.
    ///     See <see cref="Sometimes"/>.
    /// </summary>
    public TSelf Always() => With(static usage => !usage.CanBeSkipped);

    /// <summary>
    ///     Look only at what the member can also get around, because a branch leaves it out: <c>if</c>,
    ///     <c>switch</c>, <c>?:</c>, <c>??</c>, <c>?.</c>, <c>&amp;&amp;</c>, <c>||</c> or <c>catch</c>. Uses of
    ///     the same member or type in the same body count together, so each is either <see cref="Always"/> or
    ///     <see cref="Sometimes"/>.
    /// </summary>
    /// <remarks>
    ///     A branch that ends in <c>throw</c> doesn't count, and a local function counts where it is called.
    ///     Otherwise this doesn't follow the flow: loops and lambdas count as if they ran, and an early
    ///     <c>return</c> doesn't matter.
    /// </remarks>
    public TSelf Sometimes() => With(static usage => usage.CanBeSkipped);
}

/// <summary>Describes code that uses a member, such as a call of a method.</summary>
/// <typeparam name="TOperation">The compiler's operation for it.</typeparam>
/// <typeparam name="TSelf">The shape itself, so that calls can be chained.</typeparam>
public abstract class MemberUsageShape<TOperation, TSelf> : OperationShape<TOperation, TSelf>
    where TOperation : class, IOperation
    where TSelf : MemberUsageShape<TOperation, TSelf>
{
    private protected MemberUsageShape(UsageRules rules)
        : base(rules)
    {
    }

    /// <summary>
    ///     Look only at members of <paramref name="typeName"/>, also when they are used through a type
    ///     that inherits from it. An extension method counts as a method of what it extends.
    /// </summary>
    /// <param name="typeName">CLR metadata name.</param>
    /// <param name="otherTypeNames">More types. A member of any of them will do.</param>
    public TSelf On(string typeName, params string[] otherTypeNames)
    {
        string[] names = [Shape.ValidName(typeName), .. (otherTypeNames ?? []).Select(Shape.ValidName)];
        return With(
            usage => Owners(usage).Any(type => SelfAndBases(type).Concat(type.AllInterfaces).Any(candidate =>
                names.Any(name => MetadataName.Matches(candidate, name))
                && (usage.Extended is not null || Has(candidate, type, usage.Member!)))),
            names);
    }

    /// <summary>
    ///     Look only at members of types that match <paramref name="type"/>, whether they are declared there or
    ///     only used on one. Only the filters of the shape count.
    /// </summary>
    /// <param name="type">For example every type that implements an interface.</param>
    /// <param name="otherTypes">More shapes. A match of any of them will do.</param>
    public TSelf On(TypeShape type, params TypeShape[] otherTypes)
    {
        var definitions = DefinitionsOf([type, .. otherTypes ?? []]);
        return With(
            usage => Owners(usage).Any(owner => definitions.Any(definition => definition.AppliesTo(owner, usage.Compilation))),
            definitions.SelectMany(static definition => definition.NamedTypes));
    }

    // A class that implements IDisposable can have a Reset. That one isn't a member of IDisposable.
    private static bool Has(INamedTypeSymbol owner, INamedTypeSymbol type, ISymbol member) =>
        SelfAndOverridden(member).Any(declared => SelfAndBases(owner).Concat(owner.AllInterfaces).Any(candidate =>
            SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, declared.ContainingType.OriginalDefinition)))
        || (owner.TypeKind == TypeKind.Interface
            && owner.GetMembers().Any(promised =>
                type.FindImplementationForInterfaceMember(promised) is { } found
                && SelfAndOverridden(member).Contains(found, SymbolEqualityComparer.Default)));

    private static IEnumerable<ISymbol> SelfAndOverridden(ISymbol member)
    {
        for (var current = member; current is not null; current = current switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            IEventSymbol raised => raised.OverriddenEvent,
            _ => null,
        })
        {
            yield return current;
        }
    }

    /// <summary>Look only at members whose name matches a regular expression.</summary>
    public TSelf Named(string pattern)
    {
        var regex = Shape.ValidPattern(pattern);
        return With(usage => regex.IsMatch(usage.Member!.Name), memberName: regex);
    }

    private protected TSelf OfMember(Shape member)
    {
        var definition = (member ?? throw new ArgumentNullException(nameof(member))).Definition;
        return With(usage => definition.AppliesTo(usage.Member!.OriginalDefinition, usage.Compilation), definition.NamedTypes);
    }

    private static IEnumerable<INamedTypeSymbol> Owners(Usage usage) =>
        new[] { usage.Member!.ContainingType, usage.Instance?.Type, usage.Extended }.OfType<INamedTypeSymbol>();

    private static IEnumerable<INamedTypeSymbol> SelfAndBases(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }
}

/// <summary>Describes calls of a method.</summary>
public sealed class CallShape : MemberUsageShape<IInvocationOperation, CallShape>
{
    internal CallShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "called";

    private protected override CallShape Create(UsageRules rules) => new(rules);

    /// <summary>Look only at calls of a method that matches <paramref name="method"/>.</summary>
    public CallShape Of(MethodShape method) => OfMember(method);

    /// <summary>Build a model from every matching call, for a generator. An analyzer doesn't need one.</summary>
    /// <remarks>
    ///     A generator has to look at these calls again after every edit, because their meaning can depend on any
    ///     file. Add <c>Named</c>, so that it can skip all others by their name alone.
    /// </remarks>
    /// <example>
    ///     <code>
    ///         CallModels&lt;string&gt; routes = Stencil.Calls().On("Shop.Router").Named("^Map$")
    ///             .Select(static found =&gt; found.Call.Arguments[0].Value.ConstantValue.Value as string ?? "");
    ///     </code>
    /// </example>
    /// <typeparam name="TModel">
    ///     Has to compare by value. Hold strings and <see cref="EquatableArray{T}"/>, never a symbol, an operation or a
    ///     syntax node.
    /// </typeparam>
    public CallModels<TModel> Select<TModel>(CallSelector<TModel> selector)
        where TModel : IEquatable<TModel> =>
        new(Rules, selector ?? throw new ArgumentNullException(nameof(selector)));

    /// <summary>
    ///     Look only at calls whose result nobody uses. <c>_ = Save();</c> uses it, because it says so. A
    ///     <c>void</c> call has no result. <c>await SaveAsync();</c> ignores what the task returns, if it returns something.
    /// </summary>
    public CallShape Ignored() => With(static usage =>
        !((IInvocationOperation)usage.Operation).TargetMethod.ReturnsVoid
        && !IsConfigureAwait(usage.Operation)
        && IsIgnored(usage.Operation));

    private static bool IsIgnored(IOperation result) =>
        result.Parent switch
        {
            IExpressionStatementOperation => true,
            // In a?.B?.Save(), one is inside the other.
            IConditionalAccessOperation access => access.WhenNotNull == result && IsIgnored(access),
            IAwaitOperation { Type.SpecialType: not SpecialType.System_Void } awaited => IsIgnored(awaited),
            // Says how to wait. The result is that of the call before it.
            IInvocationOperation configured when IsConfigureAwait(configured) => configured.Instance == result && IsIgnored(configured),
            _ => false,
        };

    private static bool IsConfigureAwait(IOperation operation) =>
        operation is IInvocationOperation { TargetMethod.Name: nameof(System.Threading.Tasks.Task.ConfigureAwait), Instance: not null };
}

/// <summary>Describes code that passes a method on without calling it, such as <c>Action save = store.Save</c>.</summary>
public sealed class MethodReferenceShape : MemberUsageShape<IMethodReferenceOperation, MethodReferenceShape>
{
    internal MethodReferenceShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "passed on";

    private protected override MethodReferenceShape Create(UsageRules rules) => new(rules);

    /// <summary>Look only at methods that match <paramref name="method"/>.</summary>
    public MethodReferenceShape Of(MethodShape method) => OfMember(method);
}

/// <summary>Describes code that reads or writes properties and fields.</summary>
public sealed class AccessShape : MemberUsageShape<IMemberReferenceOperation, AccessShape>
{
    private readonly bool _writes;

    internal AccessShape(UsageRules rules, bool writes)
        : base(rules) =>
        _writes = writes;

    private protected override string Verb => _writes ? "written" : "read";

    private protected override AccessShape Create(UsageRules rules) => new(rules, _writes);

    /// <summary>Look only at properties and indexers that match <paramref name="property"/>.</summary>
    public AccessShape Of(PropertyShape property) => OfMember(property);

    /// <summary>Look only at fields and enum members that match <paramref name="field"/>.</summary>
    public AccessShape Of(FieldShape field) => OfMember(field);
}

/// <summary>Describes code that uses a type, such as creating an object of it.</summary>
/// <typeparam name="TOperation">The compiler's operation for it.</typeparam>
/// <typeparam name="TSelf">The shape itself, so that calls can be chained.</typeparam>
public abstract class TypeUsageShape<TOperation, TSelf> : OperationShape<TOperation, TSelf>
    where TOperation : class, IOperation
    where TSelf : TypeUsageShape<TOperation, TSelf>
{
    private protected TypeUsageShape(UsageRules rules)
        : base(rules)
    {
    }

    /// <summary>Look only at types that match <paramref name="type"/>. Only its filters count.</summary>
    public TSelf Of(TypeShape type)
    {
        var definition = (type ?? throw new ArgumentNullException(nameof(type))).Definition;
        return With(usage => usage.Target is { } target && definition.AppliesTo(target, usage.Compilation), definition.NamedTypes);
    }

    /// <summary>Look only at exactly this type. Types derived from it don't count.</summary>
    /// <param name="typeName">CLR metadata name.</param>
    public TSelf Of(string typeName)
    {
        var name = Shape.ValidName(typeName);
        return With(usage => usage.Target is { } target && MetadataName.Matches(target, name), [name]);
    }
}

/// <summary>Describes code that creates an object with <c>new</c>.</summary>
public sealed class CreationShape : TypeUsageShape<IObjectCreationOperation, CreationShape>
{
    internal CreationShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "created";

    private protected override CreationShape Create(UsageRules rules) => new(rules);
}

/// <summary>Describes code that creates the default of a type instead of a real object.</summary>
/// <remarks>
///     Two uses don't count, because the default goes nowhere: comparing with it, as in <c>id == default</c>, and
///     filling an <c>out</c> parameter, as a method such as <c>TryParse</c> does when it fails.
/// </remarks>
public sealed class DefaultShape : TypeUsageShape<IOperation, DefaultShape>
{
    internal DefaultShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "created as a default";

    private protected override DefaultShape Create(UsageRules rules) => new(rules);

    internal static UsageRules RulesOf(Assembly author) =>
        UsageRules.For([OperationKind.DefaultValue, OperationKind.ObjectCreation], static usage => IsDefault(usage.Operation) && !GoesNowhere(usage.Operation), author);

    private static bool IsDefault(IOperation operation) =>
        operation is IDefaultValueOperation
            or IObjectCreationOperation { Type.IsValueType: true, Arguments.IsEmpty: true, Initializer: null, Constructor: null or { IsImplicitlyDeclared: true } };

    private static bool GoesNowhere(IOperation operation)
    {
        var used = operation.Parent;
        while (used is IConversionOperation)
        {
            used = used.Parent;
        }

        return used switch
        {
            IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } => true,
            IArgumentOperation { Parent: IInvocationOperation { TargetMethod.Name: nameof(Equals) } } => true,
            ISimpleAssignmentOperation { Target: IParameterReferenceOperation { Parameter.RefKind: RefKind.Out } } => true,
            _ => false,
        };
    }
}

/// <summary>Describes <c>with { }</c>.</summary>
public sealed class WithShape : TypeUsageShape<IWithOperation, WithShape>
{
    internal WithShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "copied with 'with'";

    private protected override WithShape Create(UsageRules rules) => new(rules);
}

/// <summary>Describes code that throws an exception. <c>throw;</c>, which passes one on, doesn't count.</summary>
public sealed class ThrowShape : TypeUsageShape<IThrowOperation, ThrowShape>
{
    internal ThrowShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "thrown";

    private protected override ThrowShape Create(UsageRules rules) => new(rules);
}

/// <summary>Describes <c>typeof</c>, also in the arguments of attributes.</summary>
public sealed class TypeOfShape : TypeUsageShape<ITypeOfOperation, TypeOfShape>
{
    internal TypeOfShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "used in 'typeof'";

    private protected override TypeOfShape Create(UsageRules rules) => new(rules);
}

/// <summary>Describes <c>await</c>, including <c>await foreach</c> and <c>await using</c>.</summary>
public sealed class AwaitShape : OperationShape<IOperation, AwaitShape>
{
    internal AwaitShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "awaited";

    private protected override AwaitShape Create(UsageRules rules) => new(rules);
}

/// <summary>Describes a function inside a method: a lambda or a local function.</summary>
/// <typeparam name="TOperation">The compiler's operation for it.</typeparam>
/// <typeparam name="TSelf">The shape itself, so that calls can be chained.</typeparam>
public abstract partial class FunctionShape<TOperation, TSelf> : OperationShape<TOperation, TSelf>
    where TOperation : class, IOperation
    where TSelf : FunctionShape<TOperation, TSelf>
{
    private protected FunctionShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "written";

    /// <summary>Look only at <c>async</c> functions.</summary>
    public TSelf Async() => With(static usage => usage.Function!.IsAsync);

    /// <summary>
    ///     Look only at functions that return nothing. An <c>async</c> one can't report when it fails, so
    ///     its exceptions end the process.
    /// </summary>
    public TSelf ReturningVoid() => With(static usage => usage.Function!.ReturnsVoid);

    private TSelf Static(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        Add(spec, severity, new DiagnosticSpec("SCRIBE404", "Function must be static", "'{0}' must be declared 'static'"),
            static usage => usage.Function!.IsStatic ? null : Finding(usage.Name));

    private TSelf NotAsync(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        Add(spec, severity, new DiagnosticSpec("SCRIBE405", "Function must not be async", "'{0}' must not be declared 'async'"),
            static usage => usage.Function!.IsAsync ? Finding(usage.Name) : null);
}

/// <summary>Describes lambdas and anonymous methods.</summary>
public sealed class LambdaShape : FunctionShape<IAnonymousFunctionOperation, LambdaShape>
{
    internal LambdaShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override LambdaShape Create(UsageRules rules) => new(rules);

    /// <summary>Look only at lambdas that are an argument of a matching call. The rules of <paramref name="call"/> don't count.</summary>
    public LambdaShape PassedTo(CallShape call)
    {
        var rules = (call ?? throw new ArgumentNullException(nameof(call))).Rules;
        return With(
            usage => usage.CallAround is { } around && rules.Filters.All(filter => filter(around)),
            rules.NamedTypes);
    }
}

/// <summary>Describes local functions.</summary>
public sealed class LocalFunctionShape : FunctionShape<ILocalFunctionOperation, LocalFunctionShape>
{
    internal LocalFunctionShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override LocalFunctionShape Create(UsageRules rules) => new(rules);

    /// <summary>Look only at functions whose name matches a regular expression.</summary>
    public LocalFunctionShape Named(string pattern)
    {
        var regex = Shape.ValidPattern(pattern);
        return With(usage => regex.IsMatch(usage.Function!.Name));
    }
}

/// <summary>The immutable rules of one <see cref="UsageShape{TOperation, TSelf}"/>.</summary>
internal sealed record UsageRules(
    ImmutableArray<OperationKind> Kinds, ImmutableArray<Func<Usage, bool>> Filters, ImmutableArray<UsageCheck> Checks)
{
    /// <summary>Types that a rule expects to be declared, for a code fix that creates missing ones.</summary>
    public ImmutableArray<ExpectedType> Expects { get; init; } = ImmutableArray<ExpectedType>.Empty;

    /// <summary>Every type that a filter names.</summary>
    public ImmutableArray<string> NamedTypes { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>The patterns for the name of the member, which a generator can check before it asks for symbols.</summary>
    public ImmutableArray<Regex> MemberNames { get; init; } = ImmutableArray<Regex>.Empty;

    /// <summary>What replaces <c>SCRIBE</c> in default IDs, or <see langword="null"/>.</summary>
    public string? FirstRuleId { get; init; }

    public static UsageRules For(OperationKind kind, Assembly author) => For([kind], static _ => true, author);

    public static UsageRules For(OperationKind[] kinds, Func<Usage, bool> includes, Assembly author) =>
        new(ImmutableArray.Create(kinds), ImmutableArray.Create(includes), ImmutableArray<UsageCheck>.Empty) { FirstRuleId = RuleIds.Of(author) };

    /// <summary>For uses that aren't operations: the syntax to look at, and what it uses, if anything.</summary>
    public UsageSyntax? Syntax { get; init; }

    public void Register(AnalysisContext context)
    {
        if (Syntax is { } syntax)
        {
            context.RegisterSyntaxNodeAction(
                ctx =>
                {
                    if (syntax.Read(ctx) is { } usage)
                    {
                        Analyze(usage, ctx.ReportDiagnostic);
                    }
                },
                syntax.Kinds);
            return;
        }

        context.RegisterOperationAction(
            ctx => Analyze(new Usage(ctx.Operation, ctx.Compilation, ctx.ContainingSymbol, ctx.CancellationToken), ctx.ReportDiagnostic), Kinds);
    }

    public bool Matches(Usage usage) => Filters.All(filter => filter(usage));

    private void Analyze(Usage usage, Action<Diagnostic> report)
    {
        if (!Matches(usage))
        {
            return;
        }

        foreach (var check in Checks)
        {
            foreach (var finding in check.Judge(usage))
            {
                report(Diagnostic.Create(
                    check.Descriptor, finding.Location ?? usage.Location, finding.Properties, finding.MessageArgs.Cast<object?>().ToArray()));
            }
        }
    }
}

/// <summary>One rule. <paramref name="Judge"/> returns what is wrong when it is broken.</summary>
internal sealed record UsageCheck(DiagnosticDescriptor Descriptor, Func<Usage, IEnumerable<CheckFinding>> Judge);

/// <summary>Where to look for uses that aren't operations.</summary>
internal sealed record UsageSyntax(ImmutableArray<SyntaxKind> Kinds, Func<SyntaxNodeAnalysisContext, Usage?> Read);

/// <summary>One place in code that uses something.</summary>
internal class Usage
{
    private readonly IOperation? _operation;

    public Usage(IOperation operation, Compilation compilation, ISymbol container, CancellationToken cancellation)
        : this(compilation, container, cancellation) =>
        _operation = operation;

    private protected Usage(Compilation compilation, ISymbol container, CancellationToken cancellation)
    {
        Compilation = compilation;
        Container = container;
        Cancellation = cancellation;
    }

    /// <summary>What the author's own code gets to see.</summary>
    public virtual object Subject => Operation;

    public IOperation Operation => _operation ?? throw new InvalidOperationException("This use is not an operation.");

    public Compilation Compilation { get; }

    public CancellationToken Cancellation { get; }

    /// <summary>The member that the code is in.</summary>
    public ISymbol Container { get; }

    /// <summary>The type that is used: created, thrown, named in <c>typeof</c>, or what a member returns.</summary>
    public virtual INamedTypeSymbol? Target =>
        Operation switch
        {
            // The type of the expression, not Exception, which it is converted to.
            IThrowOperation { Exception: { } thrown } => Unconverted(thrown).Type as INamedTypeSymbol,
            ITypeOfOperation { TypeOperand: INamedTypeSymbol { IsUnboundGenericType: true } open } => open.OriginalDefinition,
            ITypeOfOperation typeOf => typeOf.TypeOperand as INamedTypeSymbol,
            _ => Operation.Type is INamedTypeSymbol { SpecialType: not SpecialType.System_Void } type ? type : null,
        };

    /// <summary>The member that is called, read, written or passed on.</summary>
    public ISymbol? Member =>
        Operation switch
        {
            IInvocationOperation call => call.TargetMethod,
            IMemberReferenceOperation reference => reference.Member,
            _ => null,
        };

    /// <summary>What <see cref="Member"/> is used on, unless it is static.</summary>
    public IOperation? Instance =>
        Operation switch
        {
            IInvocationOperation call => call.Instance,
            IMemberReferenceOperation reference => reference.Instance,
            _ => null,
        };

    /// <summary>The type that <see cref="Member"/> extends, if it is an extension method.</summary>
    public ITypeSymbol? Extended =>
        Member switch
        {
            IMethodSymbol { IsExtensionMethod: true } method => (method.ReducedFrom ?? method).Parameters[0].Type,
            { IsStatic: false, ContainingType.TypeKind: ExtensionBlock } => Instance?.Type,
            // A static member of an extension block has no parameter to look at, only the type in front of it.
            { IsStatic: true, ContainingType.TypeKind: ExtensionBlock } => Unwrapped(Operation.Syntax) is MemberAccessExpressionSyntax access
                ? Operation.SemanticModel?.GetSymbolInfo(access.Expression).Symbol as ITypeSymbol
                : null,
            _ => null,
        };

    // TypeKind.Extension, which Roslyn has since 5.0.
    private const TypeKind ExtensionBlock = (TypeKind)14;

    private static SyntaxNode Unwrapped(SyntaxNode syntax) =>
        syntax is InvocationExpressionSyntax call ? call.Expression : syntax;

    /// <summary>For messages: the type that <see cref="Member"/> is used on.</summary>
    public virtual string Owner => (Instance?.Type ?? Extended ?? Member?.ContainingType)?.Name ?? "";

    /// <summary>The lambda or local function.</summary>
    public IMethodSymbol? Function =>
        Operation switch
        {
            IAnonymousFunctionOperation lambda => lambda.Symbol,
            ILocalFunctionOperation local => local.Symbol,
            _ => null,
        };

    /// <summary>The call that has this as an argument.</summary>
    public Usage? CallAround
    {
        get
        {
            var around = Operation.Parent;
            while (around is IConversionOperation or IDelegateCreationOperation or IParenthesizedOperation)
            {
                around = around.Parent;
            }

            return around is IArgumentOperation { Parent: IInvocationOperation call } ? With(call) : null;
        }
    }

    private Usage With(IOperation operation) => new(operation, Compilation, Container, Cancellation);

    /// <summary>Whether a property or field gets a new value here.</summary>
    public bool IsWrite => Role.Writes;

    /// <summary>Whether the value of a property or field is used here. <c>nameof</c> only uses its name.</summary>
    public bool IsRead => Role.Reads;

    public virtual string Name =>
        Operation switch
        {
            _ when Member is { } member => member.Name,
            IAnonymousFunctionOperation => "lambda",
            ILocalFunctionOperation local => local.Symbol.Name,
            IAwaitOperation await => NameOf(await.Operation),
            IForEachLoopOperation loop => NameOf(loop.Collection),
            IUsingOperation or IUsingDeclarationOperation => "using",
            _ => Target?.Name ?? "",
        };

    private (bool Reads, bool Writes) Role
    {
        get
        {
            // In (a.X, b.Y) = pair the tuple is the target.
            var used = Operation;
            while (used.Parent is ITupleOperation tuple)
            {
                used = tuple;
            }

            return used.Parent switch
            {
                INameOfOperation => (false, false),
                ICompoundAssignmentOperation assignment when assignment.Target == used => (true, true),
                ICoalesceAssignmentOperation assignment when assignment.Target == used => (true, true),
                IAssignmentOperation assignment when assignment.Target == used => (false, true),
                IIncrementOrDecrementOperation => (true, true),
                IArgumentOperation { Parameter.RefKind: RefKind.Out } => (false, true),
                IArgumentOperation { Parameter.RefKind: RefKind.Ref } => (true, true),
                _ => (true, false),
            };
        }
    }

    private string NameOf(IOperation used)
    {
        used = Unconverted(used);
        return With(used).Member?.Name ?? used.Type?.Name ?? "";
    }

    private static IOperation Unconverted(IOperation operation)
    {
        while (operation is IConversionOperation { IsImplicit: true } conversion)
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    /// <summary>The member and the types around it, from the inside out.</summary>
    public IEnumerable<ISymbol> Enclosing
    {
        get
        {
            for (var symbol = Container; symbol is not (null or INamespaceSymbol); symbol = symbol.ContainingSymbol)
            {
                yield return symbol;
            }
        }
    }

    public virtual Location Location =>
        Operation.Syntax switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => access.Name.GetLocation(),
            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax binding } => binding.Name.GetLocation(),
            InvocationExpressionSyntax call => call.Expression.GetLocation(),
            ObjectCreationExpressionSyntax creation => creation.Type.GetLocation(),
            ImplicitObjectCreationExpressionSyntax creation => creation.NewKeyword.GetLocation(),
            MemberAccessExpressionSyntax access => access.Name.GetLocation(),
            MemberBindingExpressionSyntax binding => binding.Name.GetLocation(),
            ThrowStatementSyntax { Expression: { } thrown } => thrown.GetLocation(),
            ThrowExpressionSyntax @throw => @throw.Expression.GetLocation(),
            TypeOfExpressionSyntax typeOf => typeOf.Type.GetLocation(),
            AwaitExpressionSyntax @await => @await.AwaitKeyword.GetLocation(),
            CommonForEachStatementSyntax loop => loop.AwaitKeyword.GetLocation(),
            UsingStatementSyntax @using => @using.AwaitKeyword.GetLocation(),
            LocalDeclarationStatementSyntax declaration => declaration.AwaitKeyword.GetLocation(),
            LocalFunctionStatementSyntax local => local.Identifier.GetLocation(),
            LambdaExpressionSyntax lambda => Location.Create(
                lambda.SyntaxTree, TextSpan.FromBounds(lambda.SpanStart, lambda.ArrowToken.Span.End)),
            AnonymousMethodExpressionSyntax method => method.DelegateKeyword.GetLocation(),
            var other => other.GetLocation(),
        };

    /// <summary>Whether the member has a way through its branches without any use like this one.</summary>
    public bool CanBeSkipped
    {
        get
        {
            if (!IsInBranch(Operation))
            {
                return false;
            }

            var root = Operation;
            while (root.Parent is { } parent)
            {
                root = parent;
            }

            return !IsCertainIn(root, new HashSet<ISymbol>(SymbolEqualityComparer.Default));
        }
    }

    private bool IsSameUse(Usage other) =>
        Member is not null
            ? SymbolEqualityComparer.Default.Equals(Member.OriginalDefinition, other.Member?.OriginalDefinition)
                && (IsRead == other.IsRead || IsWrite == other.IsWrite)
            : Function is null && Target is not null && SymbolEqualityComparer.Default.Equals(Target, other.Target);

    // Whether running all of the code also runs a use like this one.
    private bool IsCertainIn(IOperation? code, HashSet<ISymbol> followed)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (code is null)
        {
            return false;
        }

        if (code.Kind == Operation.Kind && IsSameUse(With(code)))
        {
            return true;
        }

        return code switch
        {
            IConditionalOperation conditional =>
                IsCertainIn(conditional.Condition, followed) || IsCertainInAll([conditional.WhenTrue, conditional.WhenFalse]),
            ISwitchOperation { Cases: var cases } choice =>
                IsCertainIn(choice.Value, followed)
                || (CoversEveryValue(choice) && IsCertainInAll(cases)),
            // Without a matching arm it throws.
            ISwitchExpressionOperation choice =>
                IsCertainIn(choice.Value, followed) || IsCertainInAll(choice.Arms.Select(static arm => arm.Value)),
            ICatchClauseOperation or ILocalFunctionOperation => false,
            ICoalesceOperation coalesce => IsCertainIn(coalesce.Value, followed),
            ICoalesceAssignmentOperation assignment => IsCertainIn(assignment.Target, followed),
            IConditionalAccessOperation access => IsCertainIn(access.Operation, followed),
            IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr } both =>
                IsCertainIn(both.LeftOperand, followed),
            IBranchOperation { BranchKind: BranchKind.GoTo, Target: var label } =>
                followed.Add(label) && IsCertainIn(SectionAt(label, code), followed),
            _ => code.ChildOperations.Any(child => IsCertainIn(child, followed))
                || (LocalFunctionOf(code) is { } local
                    && followed.Add(local)
                    && IsCertainIn(BodyOf(local, code), followed)),
        };

        // A branch that throws leaves the member, so what it doesn't do says nothing about the others.
        bool IsCertainInAll(IEnumerable<IOperation?> branches)
        {
            var all = branches.ToList();
            var finishing = all.Where(static branch => !Throws(branch)).ToList();
            // Each branch starts with what was followed so far. One of them must not hide a call from the next.
            return (finishing.Count == 0 ? all : finishing).All(branch =>
                IsCertainIn(branch, new HashSet<ISymbol>(followed, SymbolEqualityComparer.Default)));
        }
    }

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

    // What `goto case` and `goto default` continue with.
    private static IOperation? SectionAt(ILabelSymbol label, IOperation jump)
    {
        for (var around = jump.Parent; around is not null; around = around.Parent)
        {
            if (around is ISwitchOperation choice && choice.Cases.FirstOrDefault(section => section.Clauses.Any(clause =>
                SymbolEqualityComparer.Default.Equals(clause.Label, label))) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool Throws(IOperation? branch) =>
        branch switch
        {
            IThrowOperation => true,
            IBlockOperation block => Throws(block.Operations.LastOrDefault()),
            ISwitchCaseOperation section => Throws(section.Body.LastOrDefault()),
            IExpressionStatementOperation statement => Throws(statement.Operation),
            IConditionalOperation { WhenFalse: { } otherwise } conditional => Throws(conditional.WhenTrue) && Throws(otherwise),
            IConversionOperation { IsImplicit: true } conversion => Throws(conversion.Operand),
            _ => false,
        };

    private static IOperation? BodyOf(IMethodSymbol localFunction, IOperation caller)
    {
        for (var around = caller.Parent; around is not null; around = around.Parent)
        {
            if (around.ChildOperations.OfType<ILocalFunctionOperation>().FirstOrDefault(local =>
                SymbolEqualityComparer.Default.Equals(local.Symbol, localFunction.OriginalDefinition)) is { } found)
            {
                return found.Body;
            }
        }

        return null;
    }

    private static bool IsInBranch(IOperation operation)
    {
        for (var inner = operation; inner.Parent is { } around; inner = around)
        {
            if (around switch
            {
                IConditionalOperation conditional => inner != conditional.Condition,
                ISwitchCaseOperation section => section.Body.Contains(inner),
                ISwitchExpressionArmOperation or ICatchClauseOperation or ILocalFunctionOperation => true,
                ICoalesceOperation coalesce => inner == coalesce.WhenNull,
                ICoalesceAssignmentOperation assignment => inner == assignment.Value,
                IConditionalAccessOperation access => inner == access.WhenNotNull,
                IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr } both =>
                    inner == both.RightOperand,
                _ => false,
            })
            {
                return true;
            }
        }

        return false;
    }

    public bool IsInside(ShapeDefinition[] places) =>
        Enclosing.Any(symbol => places.Any(place => place.AppliesTo(symbol, Compilation)));
}
