using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>Writes the bodies of partial methods that the user marked with an attribute.</summary>
public static class MarkedMethods
{
    /// <summary>
    ///     Give every partial method with <paramref name="attribute"/> a body. The signature, the types around it
    ///     and the file are taken care of.
    /// </summary>
    /// <example>
    ///     <code>
    ///         context.FillMarkedMethods(
    ///             "Shop.AddWidgetsAttribute",
    ///             widgets.ToCollectedProvider(context),
    ///             static (quill, method, widgets) =&gt;
    ///             {
    ///                 quill.LinesFor(widgets, widget =&gt; $"{method.Parameters[0].Name}.Add(new {widget.Name}());");
    ///             });
    ///     </code>
    /// </example>
    /// <remarks>
    ///     The user's project doesn't compile without a body, so <paramref name="write"/> also runs when there is
    ///     nothing to register.
    /// </remarks>
    /// <param name="context">The generator's context.</param>
    /// <param name="attribute">CLR metadata name of the attribute.</param>
    /// <param name="input">What the bodies depend on.</param>
    /// <param name="write">Writes the statements of one body.</param>
    public static void FillMarkedMethods<TInput>(
        this IncrementalGeneratorInitializationContext context,
        string attribute,
        IncrementalValueProvider<TInput> input,
        Action<Quill, MarkedMethod, TInput> write)
    {
        if (write is null)
        {
            throw new ArgumentNullException(nameof(write));
        }

        // The header settings of the author's assembly, not of Scribe.
        var author = write.Method.Module.Assembly;
        context.RegisterSourceOutput(
            context.ToMarkedMethods(attribute).Combine(input),
            (output, pair) => output.AddSource(pair.Left.HintName, Render(pair.Left, pair.Right, write, author)));
    }

    /// <summary>
    ///     The partial methods with <paramref name="attribute"/> that have no body yet, to build something
    ///     that <see cref="FillMarkedMethods{TInput}"/> can't.
    /// </summary>
    public static IncrementalValuesProvider<MarkedMethod> ToMarkedMethods(
        this IncrementalGeneratorInitializationContext context, string attribute) =>
        context.SyntaxProvider.ForAttributeWithMetadataName(
                attribute,
                static (node, _) => node is MethodDeclarationSyntax,
                static (found, _) => MarkedMethod.From((IMethodSymbol)found.TargetSymbol, found.TargetNode))
            .Where(static method => method is not null)
            .Select(static (method, _) => method!);

    private static string Render<TInput>(
        MarkedMethod method, TInput input, Action<Quill, MarkedMethod, TInput> write, Assembly author)
    {
        var quill = new Quill().For(author).InUserCode(method.NamesAround);
        if (method.Namespace.Length > 0)
        {
            quill.FileNamespace(method.Namespace);
        }

        var blocks = new Stack<Quill.BlockScope>();
        foreach (var type in method.Types)
        {
            blocks.Push(quill.Block(type));
        }

        blocks.Push(quill.Block(method.Signature));
        write(quill, method, input);
        while (blocks.Count > 0)
        {
            blocks.Pop().Dispose();
        }

        return quill.Inscribe();
    }
}
