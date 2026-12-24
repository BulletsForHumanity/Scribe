namespace Scribe.Shapes;

/// <summary>
///     Which part of a declaration a diagnostic underlines. Every rule has a default. A part that a
///     declaration doesn't have, such as the base list of a method, falls back to the name.
/// </summary>
public enum SquiggleAt
{
    /// <summary>The <c>class</c> / <c>struct</c> / <c>record</c> keyword token.</summary>
    TypeKeyword,

    /// <summary>The name.</summary>
    Identifier,

    /// <summary>The modifier list (e.g., <c>public sealed</c>).</summary>
    ModifierList,

    /// <summary>The base list (e.g., <c>: IFoo, IDisposable</c>).</summary>
    BaseList,

    /// <summary>The attribute list preceding the declaration.</summary>
    AttributeList,

    /// <summary>The containing namespace declaration.</summary>
    ContainingNamespace,

    /// <summary>The entire declaration.</summary>
    EntireDeclaration,

    /// <summary>The first member of the offending kind.</summary>
    FirstMemberOfKind,

    /// <summary>The type of a property, field, event or parameter, or a method's return type.</summary>
    TypeAnnotation,
}
