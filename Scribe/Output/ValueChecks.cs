namespace Scribe;

/// <summary>
///     Which of your attributes say what a value has to look like. Give each as <c>Shop.RuleAttribute</c>, and leave
///     out what your library doesn't have. Pass it to <see cref="ValueImplementations.Implement"/>.
/// </summary>
/// <example>
///     <code>
///         context.Implement(shape, ValueFeatures.All, new ValueChecks { Rule = "Shop.RuleAttribute", Length = "Shop.LengthAttribute" });
///     </code>
/// </example>
/// <remarks>
///     <para>
///         <see cref="Rule"/>, <see cref="Normalize"/> and <see cref="Invariant"/> are for methods. The others are
///         for the parameters of the record. When there is only one, they can be on the type too.
///     </para>
///     <para>
///         Without any attribute, text is trimmed and can't be empty, and a number, a <c>Guid</c> or another struct
///         can't be the default of its type. A value of a type such as <c>string?</c> can be <see langword="null"/>.
///     </para>
/// </remarks>
public sealed record ValueChecks
{
    /// <summary>
    ///     Marks a method that says what is wrong, or returns <see langword="null"/>:
    ///     <c>static string? NoSpaces(string value)</c>. The parameter has the name of the value, or the attribute
    ///     gives it: <c>[Rule(nameof(Value))]</c>.
    /// </summary>
    public string? Rule { get; init; }

    /// <summary>
    ///     Marks a method that cleans the value up before it is checked: <c>static string Upper(string value)</c>.
    ///     The parameter has the name of the value.
    /// </summary>
    public string? Normalize { get; init; }

    /// <summary>
    ///     Marks a method that checks several values together, once each is fine: <c>string? EndsAfterStart()</c>. The
    ///     setters of the type become private, because <c>with</c> would set one value after the other.
    /// </summary>
    public string? Invariant { get; init; }

    /// <summary>
    ///     Marks the values that decide how types with several values are compared. Reads the first whole number as
    ///     the position, and <c>descending</c>. The other values only break ties. Such a type can't be compared
    ///     without this attribute.
    /// </summary>
    public string? Order { get; init; }

    /// <summary>How long text can be. Reads the arguments whose names start with <c>min</c> and <c>max</c>.</summary>
    public string? Length { get; init; }

    /// <summary>
    ///     The smallest and the largest number, both allowed. Reads the arguments whose names start with <c>min</c>
    ///     and <c>max</c>. The default of the type is then allowed when it is in the range.
    /// </summary>
    public string? Range { get; init; }

    /// <summary>A regular expression that the whole text has to match. Reads the first text argument.</summary>
    public string? Pattern { get; init; }

    /// <summary>
    ///     The only characters that text can have. Reads the arguments <c>lower</c>, <c>upper</c> and <c>digits</c>,
    ///     which are true or false and mean ASCII, and takes the characters of every text argument.
    /// </summary>
    public string? Characters { get; init; }

    /// <summary>Keeps white space at the start and the end of text.</summary>
    public string? DisableTrim { get; init; }

    /// <summary>Allows empty text.</summary>
    public string? AllowEmpty { get; init; }

    /// <summary>Allows text that is only white space. This needs <see cref="DisableTrim"/> too.</summary>
    public string? AllowWhiteSpace { get; init; }

    /// <summary>
    ///     Allows the default of the value's type, such as 0 or empty text. When a struct has only one text, its own
    ///     default is then the same as empty text.
    /// </summary>
    public string? AllowDefault { get; init; }
}
