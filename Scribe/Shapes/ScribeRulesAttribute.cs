namespace Scribe.Shapes;

/// <summary>
///     Ships the rules in this class. Scribe writes an analyzer for them, and code fixes too when the project
///     references <c>Scribe.Fixes</c>. For <c>WidgetRules</c> they are called <c>WidgetRulesAnalyzer</c> and
///     <c>WidgetRulesFixes</c>.
/// </summary>
/// <remarks>
///     <para>
///         Every static field and property that holds rules counts, unless it is private. A rule that several
///         shapes share, because one was built from the other, is reported once.
///     </para>
///     <para>
///         To write one of the two yourself, declare a class with its name. Scribe then leaves it out.
///     </para>
/// </remarks>
/// <example>
///     <code>
///         [ScribeRules]
///         public static class WidgetRules
///         {
///             public static readonly TypeShape Widget =
///                 Stencil.Types().Implementing("Shop.IWidget").MustBeSealed();
///         }
///     </code>
/// </example>
[System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct, Inherited = false)]
public sealed class ScribeRulesAttribute : System.Attribute;
