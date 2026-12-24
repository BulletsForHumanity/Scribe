using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Shapes;

namespace Scribe.Output;

/// <summary>
///     Something about the user's project that decides whether a generator writes a file. Combine conditions
///     with <c>&amp;</c>, <c>|</c> and <c>!</c>.
/// </summary>
/// <example>
///     <code>
///         widgets
///             .OnlyWhen(context, Condition.AssemblyReferenced("Microsoft.AspNetCore.SignalR")
///                 &amp; !Condition.ProjectProperty("ShopWithoutHubs"))
///             ...
///     </code>
/// </example>
public sealed class Condition
{
    private readonly Func<IncrementalGeneratorInitializationContext, IncrementalValueProvider<bool>> _create;

    private Condition(Func<IncrementalGeneratorInitializationContext, IncrementalValueProvider<bool>> create) =>
        _create = create;

    /// <summary>The project or something it references has this type.</summary>
    /// <param name="metadataName">CLR metadata name, with the arity of a generic type.</param>
    public static Condition TypeExists(string metadataName)
    {
        Check(metadataName, nameof(metadataName));
        return OfCompilation(compilation => !compilation.GetTypesByMetadataName(metadataName).IsEmpty);
    }

    /// <summary>
    ///     The project references this assembly, directly or through a package. The compiler doesn't know
    ///     package names, but most packages name their assembly the same.
    /// </summary>
    public static Condition AssemblyReferenced(string name)
    {
        Check(name, nameof(name));
        return OfCompilation(compilation => compilation.ReferencedAssemblyNames
            .Any(assembly => string.Equals(assembly.Name, name, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The project has an assembly attribute: <c>[assembly: UseHubs]</c>.</summary>
    /// <param name="metadataName">CLR metadata name, with the arity of a generic attribute.</param>
    public static Condition AssemblyHas(string metadataName)
    {
        Check(metadataName, nameof(metadataName));
        return OfCompilation(compilation => compilation.Assembly.GetAttributes()
            .Any(attribute => attribute.AttributeClass is { } type && MetadataName.Matches(type, metadataName)));
    }

    /// <summary>
    ///     The project sets an MSBuild property to anything but <c>false</c>: <c>&lt;ShopHubs&gt;true&lt;/ShopHubs&gt;</c>.
    /// </summary>
    /// <remarks>
    ///     The compiler only sees properties that a <c>CompilerVisibleProperty</c> item names. With Scribe.Sdk, add
    ///     <c>&lt;ScribeProjectProperty Include="ShopHubs" /&gt;</c> to the generator's project, and its package brings that item.
    /// </remarks>
    public static Condition ProjectProperty(string name) =>
        OfProperty(name, static value =>
            !string.IsNullOrWhiteSpace(value) && !string.Equals(value!.Trim(), "false", StringComparison.OrdinalIgnoreCase));

    /// <summary>The project sets an MSBuild property to <paramref name="value"/>. Case doesn't matter.</summary>
    /// <inheritdoc cref="ProjectProperty(string)"/>
    public static Condition ProjectProperty(string name, string value) =>
        OfProperty(name, actual => string.Equals(actual?.Trim() ?? "", value, StringComparison.OrdinalIgnoreCase));

    /// <summary>The project has at least one match of <paramref name="shape"/>, such as a type with some attribute.</summary>
    public static Condition Any(TypeShape shape)
    {
        if (shape is null)
        {
            throw new ArgumentNullException(nameof(shape));
        }

        var matches = shape.Select(static _ => true);
        return new Condition(context => matches.ToProvider(context).Collect().Select(static (found, _) => !found.IsEmpty));
    }

    /// <summary>Both hold.</summary>
    public static Condition operator &(Condition left, Condition right) =>
        Combine(left, right, static (a, b) => a && b);

    /// <summary>At least one holds.</summary>
    public static Condition operator |(Condition left, Condition right) =>
        Combine(left, right, static (a, b) => a || b);

    /// <summary>It doesn't hold.</summary>
    public static Condition operator !(Condition condition) =>
        condition is null
            ? throw new ArgumentNullException(nameof(condition))
            : new Condition(context => condition.ToProvider(context).Select(static (holds, _) => !holds));

    /// <summary>
    ///     The answer as a pipeline step. It is a plain <see langword="bool"/>, so nothing after it runs
    ///     again until the answer changes.
    /// </summary>
    public IncrementalValueProvider<bool> ToProvider(IncrementalGeneratorInitializationContext context) => _create(context);

    private static Condition Combine(Condition left, Condition right, Func<bool, bool, bool> join) =>
        left is null ? throw new ArgumentNullException(nameof(left))
        : right is null ? throw new ArgumentNullException(nameof(right))
        : new Condition(context => left.ToProvider(context).Combine(right.ToProvider(context))
            .Select((both, _) => join(both.Left, both.Right)));

    private static Condition OfCompilation(Func<Compilation, bool> holds) =>
        new(context => context.CompilationProvider.Select((compilation, _) => holds(compilation)));

    private static Condition OfProperty(string name, Func<string?, bool> holds)
    {
        Check(name, nameof(name));
        return new Condition(context => context.AnalyzerConfigOptionsProvider.Select((options, _) =>
            holds(options.GlobalOptions.TryGetValue("build_property." + name, out var value) ? value : null)));
    }

    private static void Check(string value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A name is needed.", parameter);
        }
    }
}
