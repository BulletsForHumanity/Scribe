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

        Fill(
            context,
            context.ToMarkedMethods(attribute),
            static method => method,
            input,
            write,
            write.Method.Module.Assembly);
    }

    /// <summary>
    ///     The same as <see cref="FillMarkedMethods{TInput}"/>, for an attribute that has settings.
    /// </summary>
    /// <example>
    ///     <code>
    ///         // [AddWidgets(Lifetime = "Scoped")]
    ///         context.FillMarkedMethods(
    ///             "Shop.AddWidgetsAttribute",
    ///             static (ref attribute) =&gt; attribute.Named("Lifetime", "Singleton"),
    ///             widgets.ToCollectedProvider(context),
    ///             static (quill, method, lifetime, widgets) =&gt;
    ///                 quill.LinesFor(widgets, widget =&gt; $"{method.Parameters[0].Name}.Add{lifetime}&lt;{widget.Fqn}&gt;();"));
    ///     </code>
    /// </example>
    /// <param name="context">The generator's context.</param>
    /// <param name="attribute">CLR metadata name of the attribute.</param>
    /// <param name="read">Reads the settings from the attribute on the method.</param>
    /// <param name="input">What the bodies depend on.</param>
    /// <param name="write">Writes the statements of one body.</param>
    /// <typeparam name="TSettings">Has to compare by value, so hold no symbols.</typeparam>
    /// <typeparam name="TInput">Has to compare by value.</typeparam>
    public static void FillMarkedMethods<TSettings, TInput>(
        this IncrementalGeneratorInitializationContext context,
        string attribute,
        AttributeProjection<TSettings> read,
        IncrementalValueProvider<TInput> input,
        Action<Quill, MarkedMethod, TSettings, TInput> write)
    {
        if (write is null)
        {
            throw new ArgumentNullException(nameof(write));
        }

        Fill(
            context,
            context.ToMarkedMethods(attribute, read),
            static found => found.Method,
            input,
            (quill, found, all) => write(quill, found.Method, found.Settings, all),
            write.Method.Module.Assembly);
    }

    /// <summary>
    ///     The partial methods with <paramref name="attribute"/> that have no body yet, to build something
    ///     that <see cref="FillMarkedMethods{TInput}"/> can't.
    /// </summary>
    public static IncrementalValuesProvider<MarkedMethod> ToMarkedMethods(
        this IncrementalGeneratorInitializationContext context, string attribute) =>
        context.ToMarkedMethods(attribute, static (ref _) => true).Select(static (found, _) => found.Method);

    /// <summary>
    ///     The same as <see cref="ToMarkedMethods(IncrementalGeneratorInitializationContext, string)"/>, with
    ///     what <paramref name="read"/> takes from the attribute.
    /// </summary>
    public static IncrementalValuesProvider<(MarkedMethod Method, TSettings Settings)> ToMarkedMethods<TSettings>(
        this IncrementalGeneratorInitializationContext context,
        string attribute,
        AttributeProjection<TSettings> read)
    {
        if (read is null)
        {
            throw new ArgumentNullException(nameof(read));
        }

        return context.SyntaxProvider.ForAttributeWithMetadataName(
                attribute,
                static (node, _) => node is MethodDeclarationSyntax,
                (found, _) =>
                {
                    if (MarkedMethod.From((IMethodSymbol)found.TargetSymbol, found.TargetNode, attribute) is not { } method)
                    {
                        return ((MarkedMethod Method, TSettings Settings)?)null;
                    }

                    var reader = new AttributeReader(found.Attributes[0]);
                    return (method, read(ref reader));
                })
            .Where(static found => found is not null)
            .Select(static (found, _) => found!.Value);
    }

    private static void Fill<TFound, TInput>(
        IncrementalGeneratorInitializationContext context,
        IncrementalValuesProvider<TFound> methods,
        Func<TFound, MarkedMethod> methodOf,
        IncrementalValueProvider<TInput> input,
        Action<Quill, TFound, TInput> write,
        Assembly author) =>
        // The header settings of the author's assembly, not of Scribe.
        context.RegisterSourceOutput(
            methods.Combine(input),
            (output, pair) =>
            {
                var method = methodOf(pair.Left);
                output.AddSource(method.HintName, Render(method, quill => write(quill, pair.Left, pair.Right), author));
            });

    private static string Render(MarkedMethod method, Action<Quill> write, Assembly author)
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
        write(quill);
        while (blocks.Count > 0)
        {
            blocks.Pop().Dispose();
        }

        return quill.Inscribe();
    }
}
