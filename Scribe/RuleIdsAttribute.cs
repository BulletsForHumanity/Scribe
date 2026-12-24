namespace Scribe;

/// <summary>
///     Chooses the IDs of the built-in rules in this assembly. With <c>"SHOP000"</c>, <c>MustBeSealed</c> reports
///     <c>SHOP005</c> instead of <c>SCRIBE005</c>, and with <c>"SHOP9000"</c> it reports <c>SHOP9005</c>. An ID
///     that a rule sets itself stays as it is.
/// </summary>
/// <remarks>
///     Usually comes from the MSBuild property <c>ScribeRuleIds</c>. The built-in rules use 500 IDs from the first
///     one on, so give rules of your own an ID outside of that range.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class RuleIdsAttribute : Attribute
{
    /// <summary>The ID that the built-in rules count from.</summary>
    public string First { get; }

    /// <summary>Set the first ID.</summary>
    /// <param name="first">A name and at least three digits, such as <c>SHOP000</c>.</param>
    public RuleIdsAttribute(string first) => First = first;
}
