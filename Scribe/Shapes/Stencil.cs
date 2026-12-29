using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Caller = System.Reflection.Assembly;

namespace Scribe;

/// <summary>
///     Where every shape starts. Pick what to look at, say what identifies it, and then what must be
///     true of it.
/// </summary>
/// <example>
///     <code>
///         TypeShape widget = Stencil.Types()
///             .Implementing("Shop.IWidget")   // filter: other types are skipped
///             .Concrete()
///             .MustBeRecord()                 // rule: reported as an error
///             .ShouldBeSealed();              // rule: reported as a warning
///     </code>
/// </example>
public static partial class Stencil
{
    // Caller stands for System.Reflection.Assembly, because Assembly() has its name here.
    // GetCallingAssembly finds the author's RuleIds, and would find another one from an inlined method.

    /// <summary>
    ///     Look at types of every kind. Identify them with filters such as
    ///     <see cref="TypeShape.Implementing(string)"/> before adding rules, or the rules apply to
    ///     every type in the project.
    /// </summary>
    /// <remarks>
    ///     Require a kind with a rule such as <c>MustBeRecord</c> rather than with
    ///     <see cref="TypeShape.OfKind"/>. A filter silently skips a marked type of the wrong kind,
    ///     which is usually the mistake worth reporting.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static TypeShape Types() => new(RuleIds.Of(Caller.GetCallingAssembly()));

    /// <summary>Look at methods. Constructors, operators and conversions have their own stencils.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodShape Methods() => new(MemberRules.For(MemberSubject.Methods, Caller.GetCallingAssembly()));

    /// <summary>Look at constructors, including primary and static ones.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodShape Constructors() => new(MemberRules.For(MemberSubject.Constructors, Caller.GetCallingAssembly()));

    /// <summary>Look at operators such as <c>+</c>. Their names are the runtime's: <c>op_Addition</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodShape Operators() => new(MemberRules.For(MemberSubject.Operators, Caller.GetCallingAssembly()));

    /// <summary>Look at implicit and explicit conversions, named <c>op_Implicit</c> and <c>op_Explicit</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodShape Conversions() => new(MemberRules.For(MemberSubject.Conversions, Caller.GetCallingAssembly()));

    /// <summary>Look at properties, including the ones a record declares as parameters.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static PropertyShape Properties() => new(MemberRules.For(MemberSubject.Properties, Caller.GetCallingAssembly()));

    /// <summary>Look at indexers.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static PropertyShape Indexers() => new(MemberRules.For(MemberSubject.Indexers, Caller.GetCallingAssembly()));

    /// <summary>Look at fields and constants.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static FieldShape Fields() => new(MemberRules.For(MemberSubject.Fields, Caller.GetCallingAssembly()));

    /// <summary>Look at the members of enums.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static FieldShape EnumMembers() => new(MemberRules.For(MemberSubject.EnumMembers, Caller.GetCallingAssembly()));

    /// <summary>Look at events.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static EventShape Events() => new(MemberRules.For(MemberSubject.Events, Caller.GetCallingAssembly()));

    /// <summary>
    ///     Look at members of every kind, apart from nested types. Only the rules that all kinds share
    ///     are available.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static AnyMemberShape Members() => new(MemberRules.For(MemberSubject.Members, Caller.GetCallingAssembly()));

    /// <summary>Look at parameters of methods, constructors, indexers and delegates.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ParameterShape Parameters() => new(MemberRules.For(MemberSubject.Parameters, Caller.GetCallingAssembly()));

    /// <summary>Look at type parameters of generic types and methods.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static TypeParameterShape TypeParameters() => new(MemberRules.For(MemberSubject.TypeParameters, Caller.GetCallingAssembly()));

    /// <summary>
    ///     Look at the project itself, for attributes such as <c>[assembly: GenerateConverters]</c>. There is one
    ///     match or none.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static AssemblyShape Assembly() => new(RuleIds.Of(Caller.GetCallingAssembly()));

    /// <summary>
    ///     Describe how an attribute has to be used, to give to any shape:
    ///     <c>Stencil.Attribute("Shop.TableAttribute").ArgumentMustNotBeEmpty(0)</c>.
    /// </summary>
    /// <param name="metadataName">CLR metadata name, with the arity of a generic attribute.</param>
    public static AttributeShape Attribute(string metadataName) => new(Shape.ValidName(metadataName));

    /// <summary>Look at code that calls a method.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static CallShape Calls() => new(UsageRules.For(OperationKind.Invocation, Caller.GetCallingAssembly()));

    /// <summary>Look at code that creates an object with <c>new</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static CreationShape Creations() => new(UsageRules.For(OperationKind.ObjectCreation, Caller.GetCallingAssembly()));

    /// <summary>Look at code that reads a property or field.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static AccessShape Reads() => new(UsageRules.For([OperationKind.PropertyReference, OperationKind.FieldReference], static usage => usage.IsRead, Caller.GetCallingAssembly()), writes: false);

    /// <summary>Look at code that gives a property or field a new value, also in an object initializer.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static AccessShape Writes() => new(UsageRules.For([OperationKind.PropertyReference, OperationKind.FieldReference], static usage => usage.IsWrite, Caller.GetCallingAssembly()), writes: true);

    /// <summary>Look at code that passes a method on without calling it, such as <c>Action save = store.Save</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodReferenceShape MethodReferences() => new(UsageRules.For(OperationKind.MethodReference, Caller.GetCallingAssembly()));

    /// <summary>
    ///     Start with places that create an empty struct or a <see langword="null"/>: <c>default</c>,
    ///     <c>default(T)</c>, and <c>new T()</c> of a struct that declares no such constructor.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DefaultShape Defaults() => new(DefaultShape.RulesOf(Caller.GetCallingAssembly()));

    /// <summary>Start with <c>with { }</c>, which copies an object and changes some of its properties.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static WithShape Withs() => new(UsageRules.For(OperationKind.With, Caller.GetCallingAssembly()));

    /// <summary>Look at code that throws an exception.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ThrowShape Throws() => new(UsageRules.For([OperationKind.Throw], static usage => usage.Operation is IThrowOperation { Exception: not null }, Caller.GetCallingAssembly()));

    /// <summary>Look at <c>typeof</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static TypeOfShape TypeOfs() => new(UsageRules.For(OperationKind.TypeOf, Caller.GetCallingAssembly()));

    /// <summary>Look at <c>await</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static AwaitShape Awaits() => new(UsageRules.For(
        [OperationKind.Await, OperationKind.Loop, OperationKind.Using, OperationKind.UsingDeclaration],
        static usage => usage.Operation is IAwaitOperation or IForEachLoopOperation { IsAsynchronous: true }
            or IUsingOperation { IsAsynchronous: true } or IUsingDeclarationOperation { IsAsynchronous: true },
        Caller.GetCallingAssembly()));

    /// <summary>Look at lambdas.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static LambdaShape Lambdas() => new(UsageRules.For(OperationKind.AnonymousFunction, Caller.GetCallingAssembly()));

    /// <summary>Look at local functions.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static LocalFunctionShape LocalFunctions() => new(UsageRules.For(OperationKind.LocalFunction, Caller.GetCallingAssembly()));

    /// <summary>
    ///     Look at every place that names a type: in signatures, base lists, attributes, <c>using</c> directives,
    ///     type arguments and inside method bodies. <c>var</c> names none.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static TypeUseShape TypeUses() => new(TypeUseShape.RulesOf(Caller.GetCallingAssembly()));

    /// <summary>
    ///     Compose alternatives. A type passes when it satisfies all rules of at least one of them.
    ///     When none is satisfied, a single diagnostic lists what each one is missing.
    /// </summary>
    /// <param name="alternatives">Two or more shapes, each with its own filters and rules.</param>
    public static OneOfTypeShape OneOf(params TypeShape[] alternatives) =>
        new(alternatives, fusionSpec: null);

    /// <summary>Compose two alternatives, with your own diagnostic for when neither fits.</summary>
    /// <param name="first">One alternative. Use brackets for more than two.</param>
    /// <param name="second">The other one.</param>
    /// <param name="spec">The diagnostic.</param>
    public static OneOfTypeShape OneOf(TypeShape first, TypeShape second, DiagnosticSpec spec) =>
        new([first, second], spec);

    /// <summary>Compose alternatives, with your own diagnostic for when none of them fits.</summary>
    /// <param name="alternatives">Two or more shapes, each with its own filters and rules.</param>
    /// <param name="spec">The diagnostic.</param>
    public static OneOfTypeShape OneOf(TypeShape[] alternatives, DiagnosticSpec spec) =>
        new(alternatives, spec);
}
