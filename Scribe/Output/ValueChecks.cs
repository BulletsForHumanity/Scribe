using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Scribe;

/// <summary>
///     Which of your attributes say what a value has to look like. Give each as <c>Shop.RuleAttribute</c>, and leave
///     out what your library doesn't have: a name that doesn't exist is an error on every type. Pass it to
///     <see cref="ValueImplementations.Implement"/>.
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

    /// <summary>
    ///     Other types of the project that generated code makes comparable, such as those of another
    ///     <see cref="ValueImplementations.Implement"/>. A generator doesn't see what is generated for them, so values
    ///     of these types would otherwise count as not comparable.
    /// </summary>
    public TypeShape? Comparable { get; init; }

    /// <summary>How long text can be. Reads the arguments whose names start with <c>min</c> and <c>max</c>.</summary>
    public string? Length { get; init; }

    /// <summary>
    ///     The smallest and the largest number, both allowed. Reads the arguments whose names start with <c>min</c>
    ///     and <c>max</c>. A name with <c>exclusive</c> in it, such as <c>maxExclusive</c>, leaves out the number
    ///     itself, and so does an option such as <c>MaximumIsExclusive = true</c> or <c>ExclusiveMaximum = true</c>. The default of the type is then
    ///     allowed when it is in the range.
    /// </summary>
    public string? Range { get; init; }

    /// <summary>
    ///     The smallest number, for an attribute that has only this one: <c>[Min(1)]</c>. Reads the first number. An
    ///     argument with <c>exclusive</c> in its name works as for <see cref="Range"/>, and so does the default of
    ///     the type. Can be used together with <see cref="Max"/>.
    /// </summary>
    public string? Min { get; init; }

    /// <summary>The largest number, for an attribute that has only this one: <c>[Max(100)]</c>. Works like <see cref="Min"/>.</summary>
    public string? Max { get; init; }

    /// <summary>A regular expression that the whole text has to match. Reads the first text argument.</summary>
    public string? Pattern { get; init; }

    /// <summary>
    ///     The only characters that text can have. Reads the arguments <c>lower</c>, <c>upper</c> and <c>digits</c>,
    ///     which are true or false and mean ASCII, and takes the characters of every text argument.
    /// </summary>
    public string? Characters { get; init; }

    /// <summary>Keeps white space at the start and the end of text.</summary>
    public string? DisableTrim { get; init; }

    /// <summary>
    ///     Gives the format that a type with one value uses for text when nobody asks for another one:
    ///     <c>[Format("yyyy-MM")]</c>. Reads the first text argument.
    /// </summary>
    public string? Format { get; init; }

    /// <summary>Allows empty text.</summary>
    public string? AllowEmpty { get; init; }

    /// <summary>Allows text that is only white space. This needs <see cref="DisableTrim"/> too.</summary>
    public string? AllowWhiteSpace { get; init; }

    /// <summary>
    ///     Allows the default of the value's type, such as 0 or empty text. When a struct has only one text, its own
    ///     default is then the same as empty text.
    /// </summary>
    public string? AllowDefault { get; init; }

    /// <summary>
    ///     Refuses the JSON of a type with several values when it leaves out a value whose default is fine, such as a
    ///     <see langword="bool"/>, an enum or a number in a range with 0. Otherwise it silently becomes that default.
    ///     A value can still be missing when it can be <see langword="null"/>, has <see cref="AllowDefault"/> or a
    ///     default of its own, as in <c>bool News = true</c>, or when <c>[JsonIgnore]</c> or the options leave it out.
    /// </summary>
    public bool RefuseMissingJson { get; init; }

    /// <summary>
    ///     Refuses a number that isn't a member of its enum, such as <c>(Role)77</c>, everywhere and not only in JSON.
    ///     An enum with <c>[Flags]</c> can have any combination of its members. An enum without members isn't checked,
    ///     and neither are the elements of a list.
    /// </summary>
    public bool RefuseUnknownEnums { get; init; }

    /// <summary>
    ///     Rules for code that uses the checked types, to put into a class with <see cref="ScribeRulesAttribute"/>.
    ///     They cover what generated code can't prevent:
    ///     <list type="bullet">
    ///         <item><c>SCRIBE407</c>, an error: the default of a struct, which nothing checked. Not for a type that
    ///         allows it, or whose only value may be its default.</item>
    ///         <item><c>SCRIBE408</c>, an error: <c>with</c> inside a type with an <see cref="Invariant"/>, which would
    ///         be skipped. Elsewhere the compiler refuses it already.</item>
    ///         <item><c>SCRIBE409</c>, a warning: calling a method that returns a changed object, and ignoring it.</item>
    ///         <item><c>SCRIBE410</c>, a warning: a <c>JsonSerializerContext</c> in the same project as the type, which
    ///         can't see its generated converter. Not when code in the project uses that converter, such as
    ///         <c>new OrderId.ValueJsonConverter()</c>, or has another one for the type. Generated code counts too, so a
    ///         generator that gives the converters to the context turns the warning off.</item>
    ///     </list>
    /// </summary>
    /// <param name="shape">The shape that you pass to <see cref="ValueImplementations.Implement"/>.</param>
    /// <example>
    ///     <code>
    ///         [ScribeRules]
    ///         public static class KeyRules
    ///         {
    ///             public static readonly ShapeSet Checked = Checks.RulesFor(Key);
    ///         }
    ///     </code>
    /// </example>
    public ShapeSet RulesFor(TypeShape shape)
    {
        var first = (shape ?? throw new ArgumentNullException(nameof(shape))).Definition.FirstRuleId;
        var author = typeof(ValueChecks).Assembly;
        return new ShapeSet(
            new DefaultShape(DefaultShape.RulesOf(author) with { FirstRuleId = first })
                .Of(shape)
                .Matching(usage => usage.Type is INamedTypeSymbol { IsValueType: true } type && !AllowsDefaultOf(type))
                .Report(
                    new DiagnosticSpec("SCRIBE407", "Default was never checked", "The default of '{0}' was never checked. Create it from a value, or allow the default on the type"),
                    DiagnosticSeverity.Error),
            new WithShape(UsageRules.For(OperationKind.With, author) with { FirstRuleId = first })
                .Of(shape)
                .Matching(usage => !usage.Initializer.Initializers.IsEmpty && HasInvariant(usage.Type))
                .Report(
                    new DiagnosticSpec("SCRIBE408", "'with' skips a check", "'with' doesn't check '{0}' as a whole. Use 'new' with all values"),
                    DiagnosticSeverity.Error),
            new CallShape(UsageRules.For(OperationKind.Invocation, author) with { FirstRuleId = first })
                .On(shape)
                .Matching(static usage => usage.TargetMethod is { IsStatic: false } method
                    && SymbolEqualityComparer.Default.Equals(method.ReturnType, method.ContainingType))
                .Ignored()
                .Report(
                    new DiagnosticSpec("SCRIBE409", "Changed object is ignored", "'{0}' returns a new '{1}' and doesn't change the old one. Use what it returns"),
                    DiagnosticSeverity.Warning),
            JsonContextRule.For(shape, HasInvariant));
    }

    private bool HasInvariant(ITypeSymbol? type) =>
        Invariant is { } name && type is not null && type.GetMembers().OfType<IMethodSymbol>().Any(method => AttributeSchema.Has(method, name));

    // Types from other projects count too, so this looks only at symbols.
    private bool AllowsDefaultOf(INamedTypeSymbol type)
    {
        if (AllowDefault is { } name && AttributeSchema.Has(type, name))
        {
            return true;
        }

        // The user may have added constructors. The one of the record has a property for each parameter.
        var values = type.InstanceConstructors
            .Where(constructor => constructor.Parameters.All(parameter => type.GetMembers(parameter.Name).OfType<IPropertySymbol>()
                .Any(property => SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type))))
            .OrderByDescending(static constructor => constructor.Parameters.Length)
            .FirstOrDefault()?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty;
        return values.Length == 1 && ValueCheckReader.AcceptsDefault(type, values[0], this);
    }

    /// <summary>The names of attributes that the project doesn't have.</summary>
    internal IEnumerable<string> Unknown(Compilation compilation) =>
        new[]
        {
            Rule, Normalize, Invariant, Order, Length, Range, Min, Max, Pattern, Characters, DisableTrim, Format, AllowEmpty, AllowWhiteSpace, AllowDefault,
        }.OfType<string>().Where(name => compilation.GetTypesByMetadataName(name).IsEmpty);
}
