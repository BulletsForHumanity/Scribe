using System;

namespace Scribe.Shapes;

/// <summary>
///     Kinds of type, for <see cref="TypeShape.OfKind"/> and <see cref="TypeShape.MustBeOfKind"/>. Each
///     value is one keyword in the source, so <see cref="Class"/> doesn't include records.
/// </summary>
[Flags]
public enum TypeKinds
{
    /// <summary>No kind.</summary>
    None = 0,

    /// <summary>A <c>class</c>, but not a <c>record</c>.</summary>
    Class = 1,

    /// <summary>A <c>record</c> or <c>record class</c>.</summary>
    Record = 2,

    /// <summary>A <c>struct</c>, but not a <c>record struct</c>.</summary>
    Struct = 4,

    /// <summary>A <c>record struct</c>.</summary>
    RecordStruct = 8,

    /// <summary>An <c>interface</c>.</summary>
    Interface = 16,

    /// <summary>An <c>enum</c>.</summary>
    Enum = 32,

    /// <summary>A <c>delegate</c>.</summary>
    Delegate = 64,

    /// <summary>Every kind.</summary>
    All = Class | Record | Struct | RecordStruct | Interface | Enum | Delegate,
}
