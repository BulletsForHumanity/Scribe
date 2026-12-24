namespace Scribe;

/// <summary>
///     A declarative hint — describing
///     how a violation of a <see cref="TypeShape"/> check should be auto-repaired.
/// </summary>
public readonly record struct FixSpec(FixKind Kind, string? EquivalenceKey = null);

/// <summary>
///     Catalog of built-in fix shapes that <c>Scribe.Fixes</c> knows.
/// </summary>
public enum FixKind
{
    /// <summary>No automatic fix — the diagnostic is informational or requires user judgement.</summary>
    None,

    /// <summary>Add the <c>partial</c> modifier to the type declaration.</summary>
    AddPartialModifier,

    /// <summary>Add the <c>sealed</c> modifier to the type declaration.</summary>
    AddSealedModifier,

    /// <summary>Add an interface to the base list.</summary>
    AddInterfaceToBaseList,

    /// <summary>Remove a specific entry from the base list.</summary>
    RemoveFromBaseList,

    /// <summary>Add an attribute to the declaration.</summary>
    AddAttribute,

    /// <summary>Rename the symbol everywhere (fix property <c>name</c>).</summary>
    RenameTo,

    /// <summary>Add an attribute, a base type or a member that a rule misses. Only the rule itself can say which.</summary>
    AddMissing,

    /// <summary>Move a type into the one it belongs to. Only the rule itself can say which.</summary>
    NestInside,

    /// <summary>Create a type that a rule misses. Only the rule itself can say which.</summary>
    CreateType,

    /// <summary>Turn the type into another kind (fix property <c>keyword</c>, such as <c>record</c>).</summary>
    ChangeKind,

    /// <summary>Add the <c>required</c> modifier.</summary>
    AddRequiredModifier,

    /// <summary>Add the <c>abstract</c> modifier to the type declaration.</summary>
    AddAbstractModifier,

    /// <summary>Remove the <c>abstract</c> modifier from the type declaration.</summary>
    RemoveAbstractModifier,

    /// <summary>Add the <c>static</c> modifier to the type declaration.</summary>
    AddStaticModifier,

    /// <summary>Add a base class to the type declaration (fix property <c>baseClass</c>).</summary>
    AddBaseClass,

    /// <summary>Remove the <c>partial</c> modifier from the type declaration.</summary>
    RemovePartialModifier,

    /// <summary>Remove the <c>sealed</c> modifier from the type declaration.</summary>
    RemoveSealedModifier,

    /// <summary>Remove the <c>static</c> modifier from the type declaration.</summary>
    RemoveStaticModifier,

    /// <summary>Remove an attribute from the declaration (fix property <c>attribute</c>).</summary>
    RemoveAttribute,

    /// <summary>Change the type's visibility modifier (fix property <c>visibility</c> — <c>public</c>/<c>internal</c>/<c>private</c>).</summary>
    SetVisibility,

    /// <summary>Add an explicit public parameterless constructor to the type.</summary>
    AddParameterlessConstructor,

    /// <summary>Add the <c>readonly</c> modifier to the type declaration.</summary>
    AddReadOnlyModifier,

    /// <summary>Remove the <c>readonly</c> modifier from the type declaration.</summary>
    RemoveReadOnlyModifier,

    /// <summary>Remove the <c>required</c> modifier.</summary>
    RemoveRequiredModifier,

    /// <summary>Add the <c>virtual</c> modifier.</summary>
    AddVirtualModifier,

    /// <summary>Remove the <c>virtual</c> modifier.</summary>
    RemoveVirtualModifier,

    /// <summary>Remove one of two attributes that name the same type. Only the rule itself can say which.</summary>
    RemoveRepeated,

    /// <summary>
    ///     Your own fix. The rule names a tag, and <c>ToCodeFixes</c> gets the fix for that tag.
    /// </summary>
    Custom,
}
