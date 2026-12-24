using System;
using Microsoft.CodeAnalysis.CodeFixes;
using Scribe.Shapes;

namespace Scribe.Fixes;

/// <summary>Turns rules into code fixes.</summary>
public static class CodeFixes
{
    /// <summary>
    ///     Code fixes for everything that these rules report and know how to repair. Useful in tests. To ship
    ///     them, derive from <see cref="ShapeCodeFixProvider"/>.
    /// </summary>
    /// <param name="rules">A shape, a relation or a <see cref="ShapeSet"/>. Pass the same one as to the analyzer.</param>
    /// <param name="customFixes">Your own fixes, by the tag that their rules name.</param>
    public static CodeFixProvider ToCodeFixes(
        this RuleSource rules, params (string Tag, IShapeCustomFix Fix)[] customFixes) =>
        rules is null
            ? throw new ArgumentNullException(nameof(rules))
            : new ShapeCodeFixProvider(rules, customFixes);

    /// <summary>Code fixes for the rules of a shape with a model.</summary>
    /// <param name="shape">Pass the same one as to the analyzer.</param>
    /// <param name="customFixes">Your own fixes, by the tag that their rules name.</param>
    public static CodeFixProvider ToCodeFixes<TModel>(
        this Shape<TModel> shape, params (string Tag, IShapeCustomFix Fix)[] customFixes)
        where TModel : IEquatable<TModel> =>
        shape is null
            ? throw new ArgumentNullException(nameof(shape))
            : shape.Rules.ToCodeFixes(customFixes);
}
