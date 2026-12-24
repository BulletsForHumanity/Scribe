namespace Scribe;

/// <summary>
///     Leaves the decorative header and the closing line out of every file that this assembly generates.
///     <c>// &lt;auto-generated/&gt;</c> and <c>#nullable enable</c> stay, because the compiler reads them.
/// </summary>
/// <remarks>
///     Usually comes from the MSBuild property <c>ScribeHeader</c>, set to <c>false</c>. It also turns off a
///     header from <see cref="ScribeHeaderAttribute"/> or <see cref="Quill.Header"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class NoScribeHeaderAttribute : Attribute;
