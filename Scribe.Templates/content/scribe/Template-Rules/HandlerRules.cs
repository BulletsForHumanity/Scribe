using Scribe;

namespace Template_Rules;

/// <summary>Scribe writes the analyzer and the code fixes for these rules.</summary>
[ScribeRules]
public static class HandlerRules
{
    /// <summary>A class whose name ends with <c>Handler</c>.</summary>
    public static readonly TypeShape Handler =
        Stencil.Types()
            .Named("Handler$")
            .MustNotBeStatic("TMPL001")
            .ShouldBeSealed("TMPL002");
}
