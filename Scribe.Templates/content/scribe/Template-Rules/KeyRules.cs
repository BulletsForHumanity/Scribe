using Scribe;

namespace Template_Rules;

/// <summary>Scribe writes the analyzer and the code fixes for these rules.</summary>
[ScribeRules]
public static class KeyRules
{
    /// <summary>A type with <c>[Key]</c>, which wraps one value.</summary>
    public static readonly TypeShape Key =
        Stencil.Types()
            .WithAttribute("Template_Rules.KeyAttribute")
            .MustBePartial("TMPL001")
            .ShouldBeReadOnly("TMPL002");
}
