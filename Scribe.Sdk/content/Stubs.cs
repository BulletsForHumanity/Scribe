// Polyfill stubs for modern C# language features on netstandard2.0.
//
// These types are recognised by the compiler by their well-known fully-qualified names.
// Marking them internal prevents conflicts with the real BCL types when the binary is
// loaded in a newer host (which already carries the real definitions).
//
// Each type is guarded by the framework version that added it, so a project that targets, say,
// net6.0 still gets the ones that arrived in .NET 7.
//
// Feature map:
//   C# 9   init setters / record types    → IsExternalInit
//   C# 9   [ModuleInitializer]            → ModuleInitializerAttribute
//   C# 9   [SkipLocalsInit]               → SkipLocalsInitAttribute
//   C# 10  CallerArgumentExpression       → CallerArgumentExpressionAttribute
//   C# 10  Interpolated string handlers   → InterpolatedStringHandlerAttribute
//                                           InterpolatedStringHandlerArgumentAttribute
//   C# 11  required members               → RequiredMemberAttribute
//                                           CompilerFeatureRequiredAttribute
//                                           SetsRequiredMembersAttribute
//   C# 11  scoped ref parameters          → ScopedRefAttribute
//   C# 8   indices, ranges, list patterns → System.Index, System.Range
//   Nullable flow analysis attributes     → System.Diagnostics.

// A project that can see the internals of another one sees that project's copy as well. Its own wins.
#pragma warning disable CS0436 // Type conflicts with imported type

// ── System.Runtime.CompilerServices ──────────────────────────────────────────

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace System.Runtime.CompilerServices
#pragma warning restore IDE0130 // Namespace does not match folder structure
{
#if !NET5_0_OR_GREATER
    /// <summary>
    ///     Marks the <c>init</c> accessor and is required for <c>record</c> types.
    ///     The compiler looks for this class by its fully-qualified name.
    /// </summary>
    internal static class IsExternalInit { }
#endif

#if !NET7_0_OR_GREATER
    /// <summary>Enables the <c>required</c> modifier on members (C# 11).</summary>
    [AttributeUsage(
        AttributeTargets.Class
            | AttributeTargets.Struct
            | AttributeTargets.Field
            | AttributeTargets.Property,
        Inherited = false,
        AllowMultiple = false
    )]
    internal sealed class RequiredMemberAttribute : Attribute { }
#endif

#if !NET7_0_OR_GREATER
    /// <summary>
    ///     Companion to <see cref="RequiredMemberAttribute" />. The compiler emits this on
    ///     every constructor of a type that has required members (C# 11).
    /// </summary>
    [AttributeUsage(AttributeTargets.All, Inherited = false, AllowMultiple = true)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;

        public string FeatureName { get; }

        /// <summary>
        ///     When <see langword="true" />, a compiler that does not understand this feature
        ///     is permitted to ignore it. When <see langword="false" /> (the default), the
        ///     compiler must reject the construct.
        /// </summary>
        public bool IsOptional { get; init; }

        public const string RefStructs = nameof(RefStructs);
        public const string RequiredMembers = nameof(RequiredMembers);
    }
#endif

#if !NET5_0_OR_GREATER
    /// <summary>Enables <c>[ModuleInitializer]</c> on a static void method (C# 9).</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
#endif

#if !NET5_0_OR_GREATER
    /// <summary>
    ///     Suppresses zero-initialisation of locals in the decorated method or type (C# 9).
    /// </summary>
    [AttributeUsage(
        AttributeTargets.Module
            | AttributeTargets.Class
            | AttributeTargets.Struct
            | AttributeTargets.Interface
            | AttributeTargets.Constructor
            | AttributeTargets.Method
            | AttributeTargets.Property
            | AttributeTargets.Event,
        Inherited = false
    )]
    internal sealed class SkipLocalsInitAttribute : Attribute { }
#endif

#if !NETCOREAPP3_0_OR_GREATER
    /// <summary>
    ///     Captures the source-text of the argument passed to a decorated parameter (C# 10).
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class CallerArgumentExpressionAttribute : Attribute
    {
        public CallerArgumentExpressionAttribute(string parameterName) =>
            ParameterName = parameterName;

        public string ParameterName { get; }
    }
#endif

#if !NET6_0_OR_GREATER
    /// <summary>Marks a type as a custom interpolated string handler (C# 10).</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
    internal sealed class InterpolatedStringHandlerAttribute : Attribute { }
#endif

#if !NET6_0_OR_GREATER
    /// <summary>
    ///     Specifies which arguments of a method call are passed to a custom interpolated
    ///     string handler (C# 10).
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class InterpolatedStringHandlerArgumentAttribute : Attribute
    {
        public InterpolatedStringHandlerArgumentAttribute(string argument) =>
            Arguments = [argument];

        public InterpolatedStringHandlerArgumentAttribute(params string[] arguments) =>
            Arguments = arguments;

        public string[] Arguments { get; }
    }
#endif

#if !NET7_0_OR_GREATER
    /// <summary>
    ///     Indicates that a parameter is <c>scoped</c> — its ref-safety scope does not
    ///     extend beyond the method boundary (C# 11).
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class ScopedRefAttribute : Attribute { }
#endif
}

// ── System.Diagnostics.CodeAnalysis — nullable flow analysis ─────────────────

namespace System.Diagnostics.CodeAnalysis
{
#if !NET7_0_OR_GREATER
    /// <summary>
    ///     Marks a constructor that sets every required member (C# 11). The compiler also needs it
    ///     for the copy constructor of a <c>record</c> with <c>required</c> members.
    /// </summary>
    [AttributeUsage(AttributeTargets.Constructor, Inherited = false)]
    internal sealed class SetsRequiredMembersAttribute : Attribute { }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>
    ///     Specifies that an output will not be <see langword="null" /> even if the
    ///     corresponding type allows it.
    /// </summary>
    [AttributeUsage(
        AttributeTargets.Field
            | AttributeTargets.Parameter
            | AttributeTargets.Property
            | AttributeTargets.ReturnValue,
        Inherited = false
    )]
    internal sealed class NotNullAttribute : Attribute { }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>
    ///     Specifies that an output may be <see langword="null" /> even if the
    ///     corresponding type does not allow it.
    /// </summary>
    [AttributeUsage(
        AttributeTargets.Field
            | AttributeTargets.Parameter
            | AttributeTargets.Property
            | AttributeTargets.ReturnValue,
        Inherited = false
    )]
    internal sealed class MaybeNullAttribute : Attribute { }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>Specifies that <see langword="null" /> is allowed as an input even if the type does not allow it.</summary>
    [AttributeUsage(
        AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.Property,
        Inherited = false
    )]
    internal sealed class AllowNullAttribute : Attribute { }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>Specifies that <see langword="null" /> is disallowed as an input even if the type allows it.</summary>
    [AttributeUsage(
        AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.Property,
        Inherited = false
    )]
    internal sealed class DisallowNullAttribute : Attribute { }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>
    ///     Specifies that when the method returns <see cref="ReturnValue" />, the
    ///     decorated parameter will not be <see langword="null" />.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class NotNullWhenAttribute : Attribute
    {
        public NotNullWhenAttribute(bool returnValue) => ReturnValue = returnValue;

        public bool ReturnValue { get; }
    }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>
    ///     Specifies that when the method returns <see cref="ReturnValue" />, the
    ///     decorated parameter or return value may be <see langword="null" />.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, Inherited = false)]
    internal sealed class MaybeNullWhenAttribute : Attribute
    {
        public MaybeNullWhenAttribute(bool returnValue) => ReturnValue = returnValue;

        public bool ReturnValue { get; }
    }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>
    ///     Specifies that the return value of the decorated member is non-null when the
    ///     named parameter is non-null.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, Inherited = false)]
    internal sealed class NotNullIfNotNullAttribute : Attribute
    {
        public NotNullIfNotNullAttribute(string parameterName) => ParameterName = parameterName;

        public string ParameterName { get; }
    }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>Applied to a method that will never return under any circumstance.</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class DoesNotReturnAttribute : Attribute { }
#endif

#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>
    ///     Specifies that the method will not return if the decorated boolean parameter
    ///     has the specified value.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class DoesNotReturnIfAttribute : Attribute
    {
        public DoesNotReturnIfAttribute(bool parameterValue) => ParameterValue = parameterValue;

        public bool ParameterValue { get; }
    }
#endif

#if !NET5_0_OR_GREATER
    /// <summary>
    ///     Specifies that the method or property ensures that the listed members are not
    ///     <see langword="null" />.
    /// </summary>
    [AttributeUsage(
        AttributeTargets.Method | AttributeTargets.Property,
        Inherited = false,
        AllowMultiple = true
    )]
    internal sealed class MemberNotNullAttribute : Attribute
    {
        public MemberNotNullAttribute(string member) => Members = [member];

        public MemberNotNullAttribute(params string[] members) => Members = members;

        public string[] Members { get; }
    }
#endif

#if !NET5_0_OR_GREATER
    /// <summary>
    ///     Specifies that the method or property ensures that the listed members are not
    ///     <see langword="null" /> when returning the specified value.
    /// </summary>
    [AttributeUsage(
        AttributeTargets.Method | AttributeTargets.Property,
        Inherited = false,
        AllowMultiple = true
    )]
    internal sealed class MemberNotNullWhenAttribute : Attribute
    {
        public MemberNotNullWhenAttribute(bool returnValue, string member)
        {
            ReturnValue = returnValue;
            Members = [member];
        }

        public MemberNotNullWhenAttribute(bool returnValue, params string[] members)
        {
            ReturnValue = returnValue;
            Members = members;
        }

        public bool ReturnValue { get; }
        public string[] Members { get; }
    }
#endif
}

// ── System ───────────────────────────────────────────────────────────────────

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace System
#pragma warning restore IDE0130 // Namespace does not match folder structure
{
#if !NETCOREAPP3_0_OR_GREATER && !NETSTANDARD2_1_OR_GREATER
    /// <summary>
    ///     A position from the start or the end, as in <c>x[^1]</c>. List patterns need it too.
    /// </summary>
    internal readonly struct Index
    {
        private readonly int _value;

        public Index(int value, bool fromEnd = false) => _value = fromEnd ? ~value : value;

        public static Index Start => new(0);

        public static Index End => new(0, fromEnd: true);

        public int Value => _value < 0 ? ~_value : _value;

        public bool IsFromEnd => _value < 0;

        public int GetOffset(int length) => IsFromEnd ? length - Value : Value;

        public static implicit operator Index(int value) => new(value);
    }

    /// <summary>
    ///     A part of a list, as in <c>x[1..]</c>. Strings and spans support it. Arrays don't on netstandard2.0.
    /// </summary>
    internal readonly struct Range
    {
        public Range(Index start, Index end)
        {
            Start = start;
            End = end;
        }

        public Index Start { get; }

        public Index End { get; }

        public static Range All => new(Index.Start, Index.End);

        public static Range StartAt(Index start) => new(start, Index.End);

        public static Range EndAt(Index end) => new(Index.Start, end);
    }
#endif
}
