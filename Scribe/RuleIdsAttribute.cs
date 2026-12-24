namespace Scribe;

/// <summary>
///     Chooses the IDs of the built-in rules in this assembly. With <c>"SHOP9000"</c>, <c>MustBeSealed</c> reports
///     <c>SHOP9005</c> instead of <c>SCRIBE005</c>. An ID that a rule sets itself stays as it is.
/// </summary>
/// <remarks>
///     Usually comes from the MSBuild property <c>ScribeRuleIds</c>. <c>SHOP9000</c> reserves <c>SHOP9000</c> to
///     <c>SHOP9999</c> for Scribe, also for rules that it gets later. All other IDs are yours.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class RuleIdsAttribute : Attribute
{
    /// <summary>The ID that the built-in rules count from.</summary>
    public string First { get; }

    /// <summary>Set the first ID.</summary>
    /// <param name="first">A name and a number that ends in 000, such as <c>SHOP9000</c>.</param>
    public RuleIdsAttribute(string first) => First = first;
}
