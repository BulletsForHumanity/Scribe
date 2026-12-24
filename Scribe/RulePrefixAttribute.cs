namespace Scribe;

/// <summary>
///     Changes the default IDs of the rules in this assembly: with <c>"SHOP"</c>, <c>MustBeSealed</c> reports
///     <c>SHOP005</c> instead of <c>SCRIBE005</c>. An ID that a rule sets itself stays as it is.
/// </summary>
/// <remarks>
///     Usually comes from the MSBuild property <c>ScribeRulePrefix</c>. The number stays the same and has three
///     digits, so give rules of your own a different prefix or more digits.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class RulePrefixAttribute : Attribute
{
    /// <summary>What replaces <c>SCRIBE</c>.</summary>
    public string Prefix { get; }

    /// <summary>Set the prefix.</summary>
    /// <param name="prefix">Letters, digits and underscores, starting with a letter.</param>
    public RulePrefixAttribute(string prefix) => Prefix = prefix;
}
