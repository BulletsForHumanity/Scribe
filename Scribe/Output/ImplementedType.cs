namespace Scribe;

/// <summary>
///     A type that <see cref="ValueImplementations.Implement"/> wrote code for, so that you can add your own in
///     another file.
/// </summary>
/// <param name="Name">The name with type parameters, as code inside the type writes it.</param>
/// <param name="Namespace">The namespace, or an empty string.</param>
/// <param name="Types">
///     Headers of the types around it and its own, from the outside in: <c>partial record struct OrderId</c>.
/// </param>
/// <param name="FileName">The full name in a form that <c>AddSource</c> accepts. Add your own ending.</param>
/// <param name="IsStruct">Whether it is a struct.</param>
/// <param name="Values">Its fields and automatic properties, in order.</param>
/// <param name="IsChecked">
///     Whether it has checks. Your code can then call the private
///     <c>TryCreate(value, out result, ref List&lt;(string Member, string Message)&gt;? issues)</c>, which adds what is
///     wrong to the list. With several values, there is a parameter for each. The member is the name of the value, or
///     empty when the type has only one value or the whole object is wrong.
/// </param>
public sealed record ImplementedType(
    string Name,
    string Namespace,
    EquatableArray<string> Types,
    string FileName,
    bool IsStruct,
    EquatableArray<ImplementedValue> Values,
    bool IsChecked);

/// <summary>A value in an <see cref="ImplementedType"/>.</summary>
/// <param name="Name">The name of the field or property, as code writes it.</param>
/// <param name="Type">The complete name of its type, such as <c>global::System.Guid</c>.</param>
/// <param name="Parameter">Its name as a parameter of <c>Create</c> and <c>TryCreate</c>.</param>
/// <param name="InputType">
///     The type of that parameter in <c>TryCreate</c>, and of the first one in the check method. It ends in <c>?</c>
///     when the check refuses <see langword="null"/> instead of the compiler.
/// </param>
public sealed record ImplementedValue(string Name, string Type, string Parameter, string InputType);
