using Scribe;

namespace Template_Rules;

/// <summary>Scribe writes the analyzer and the code fixes for these rules.</summary>
[ScribeRules]
public static class WidgetRules
{
    /// <summary>A class whose name ends with <c>Widget</c>. Usually you'd look for an attribute or an interface.</summary>
    public static readonly TypeShape Widget =
        Stencil.Types()
            .Named("Widget$")
            .ShouldBeSealed();
}
