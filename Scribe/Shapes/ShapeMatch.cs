using System.Threading;
using Microsoft.CodeAnalysis;
using Scribe.Attributes;

namespace Scribe.Shapes;

/// <summary>
///     A symbol that a shape matched, as <c>Select</c> hands it to you to build a model from.
/// </summary>
/// <remarks>
///     This is a <c>ref struct</c>, because it holds symbols that must not outlive the call. Put
///     only values that compare by content into the model.
/// </remarks>
public readonly ref struct ShapeMatch<TSymbol>
    where TSymbol : ISymbol
{
    private readonly SemanticModel? _semanticModel;

    internal ShapeMatch(
        TSymbol symbol,
        AttributeReader attribute,
        SemanticModel? semanticModel,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        Symbol = symbol;
        Attribute = attribute;
        _semanticModel = semanticModel;
        Compilation = compilation;
        CancellationToken = cancellationToken;
    }

    /// <summary>The matched symbol.</summary>
    public TSymbol Symbol { get; }

    /// <summary>The symbol's name, without its namespace.</summary>
    public string Name => Symbol.Name;

    /// <summary>
    ///     The symbol's name with its namespace and containing types. A type's starts with <c>global::</c>, so
    ///     generated code can use it in any namespace. For the name of a file, use <see cref="FileName"/>.
    /// </summary>
    public string Fqn => SymbolNames.InCode(Symbol);

    /// <summary>
    ///     The full name in a form that <c>AddSource</c> accepts, also for a generic type. Add the ending
    ///     yourself: <c>FileName + ".g.cs"</c>.
    /// </summary>
    public string FileName => SymbolNames.ForFile(Symbol);

    /// <summary>
    ///     Reads the arguments of the attribute that the shape's first <c>WithAttribute</c> names. Reads
    ///     nothing when the shape has none.
    /// </summary>
    public AttributeReader Attribute { get; }

    /// <summary>
    ///     Semantic model of the declaration's syntax tree, or <see langword="null"/> for a symbol from
    ///     a referenced project, which has no syntax here.
    /// </summary>
    /// <remarks>Reading it can be slow, because it may be created for this call. Prefer <see cref="Symbol"/>.</remarks>
    public SemanticModel? SemanticModel =>
        _semanticModel
        ?? (DeterministicLocations.PrimaryReference(Symbol)?.SyntaxTree is { } tree
            && Compilation.ContainsSyntaxTree(tree)
                ? Compilation.GetSemanticModel(tree)
                : null);

    /// <summary>The compilation being built.</summary>
    public Compilation Compilation { get; }

    /// <summary>Cancelled when the result is no longer needed.</summary>
    public CancellationToken CancellationToken { get; }
}

/// <summary>Builds a model from a matched symbol.</summary>
public delegate TModel ModelSelector<TSymbol, out TModel>(ShapeMatch<TSymbol> match)
    where TSymbol : ISymbol;
