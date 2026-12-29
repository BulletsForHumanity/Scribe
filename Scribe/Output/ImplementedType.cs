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
/// <param name="Features">
///     What was written. With <see cref="ValueFeatures.WherePossible"/>, that can be less than you asked for. A record
///     has its own equality, so <see cref="ValueFeatures.Equality"/> is missing there.
/// </param>
/// <param name="Members">
///     What the user wrote: other members by their name, and methods with the complete types of their parameters, such
///     as <c>Create(System.Guid)</c>. A conversion also has the type it returns: <c>op_Implicit(Shop.Key)~int</c>. Look
///     here before you write a member that may exist.
/// </param>
public sealed record ImplementedType(
    string Name,
    string Namespace,
    EquatableArray<string> Types,
    string FileName,
    bool IsStruct,
    EquatableArray<ImplementedValue> Values,
    bool IsChecked,
    ValueFeatures Features,
    EquatableArray<string> Members);

/// <summary>A value in an <see cref="ImplementedType"/>.</summary>
/// <param name="Name">The name of the field or property, as code writes it.</param>
/// <param name="Type">The complete name of its type, such as <c>global::System.Guid</c>.</param>
/// <param name="Parameter">Its name as a parameter of <c>Create</c> and <c>TryCreate</c>.</param>
/// <param name="InputType">
///     The type of that parameter in <c>TryCreate</c>, and of the first one in the check method. It ends in <c>?</c>
///     when the check refuses <see langword="null"/> instead of the compiler.
/// </param>
/// <param name="AllowsEmpty">Whether it is text that may be empty. The user's own rules can still refuse that.</param>
/// <param name="Text">How its type is read and written as text, for a type such as <c>NodaTime.LocalDate</c>.</param>
public sealed record ImplementedValue(string Name, string Type, string Parameter, string InputType, bool AllowsEmpty, TextForm? Text = null);
