using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     Where a symbol names another type: in an attribute, a base type, its signature and so on.
///     <c>RelatedTo</c> hands you one to start from.
/// </summary>
public sealed class ReferencePaths
{
    internal static readonly ReferencePaths Instance = new();

    private ReferencePaths()
    {
    }

    /// <summary>In an attribute, such as <c>[Applies&lt;Order&gt;]</c> or <c>[Applies(typeof(Order))]</c>.</summary>
    /// <param name="metadataName">CLR metadata name, with the arity of a generic attribute.</param>
    public AttributePath Attribute(string metadataName) => new(Shape.ValidName(metadataName));

    /// <summary>In a base class, also one further up.</summary>
    /// <param name="metadataName">CLR metadata name of the base class, such as <c>Shop.Handler`1</c>.</param>
    public GenericPath BaseType(string metadataName) => new(Shape.ValidName(metadataName), AdditionKind.BaseType, BaseTypes);

    /// <summary>In an interface, also one that comes from a base type.</summary>
    /// <param name="metadataName">CLR metadata name of the interface, such as <c>Shop.IHandler`1</c>.</param>
    public GenericPath Interface(string metadataName) =>
        new(Shape.ValidName(metadataName), AdditionKind.Interface, static type => type.AllInterfaces);

    /// <summary>
    ///     Every base class and interface, also the ones that come from another base type. Only those that match the
    ///     target make a link: <c>Shape.RelatedTo(Marked, via => via.AnyBaseType())</c>.
    /// </summary>
    /// <remarks>
    ///     A type has one link to a generic base, also when it implements <c>IHandler&lt;A&gt;</c> and
    ///     <c>IHandler&lt;B&gt;</c>. The target is <c>IHandler&lt;T&gt;</c>.
    /// </remarks>
    public ReferencePath AnyBaseType() => new(static (symbol, ct) =>
        symbol is INamedTypeSymbol type
            ? Ancestry.Of(type).Where(static ancestor => ancestor.TypeKind != TypeKind.Error)
                .Select(ancestor => new TypeReference(ancestor, InBaseList(type, ancestor, ct)))
            : [])
    {
        IsAnyBaseType = true,
    };

    // Null when the type gets it from a base type or a generated part, which leaves only its own name to point at.
    private static Location? InBaseList(INamedTypeSymbol type, INamedTypeSymbol ancestor, CancellationToken ct) =>
        GeneratedCode.WrittenPartsOf(type)
            .Select(reference => reference.GetSyntax(ct))
            .OfType<BaseTypeDeclarationSyntax>()
            .SelectMany(static declaration => declaration.BaseList?.Types ?? default)
            .FirstOrDefault(entry => BaseListIndex.NameOf(entry.Type) == ancestor.Name)
            ?.Type.GetLocation();

    /// <summary>The return type of a method.</summary>
    public ReferencePath ReturnType() => TypeOf(static symbol =>
        symbol is IMethodSymbol method ? [method.ReturnType] : []);

    /// <summary>The types of all parameters of a method.</summary>
    public ReferencePath Parameters() => TypeOf(static symbol =>
        symbol is IMethodSymbol method ? method.Parameters.Select(static parameter => parameter.Type) : []);

    /// <summary>The type of a property, field, event or parameter.</summary>
    public ReferencePath Type() => TypeOf(static symbol =>
        symbol switch
        {
            IPropertySymbol property => [property.Type],
            IFieldSymbol field => [field.Type],
            IEventSymbol @event => [@event.Type],
            IParameterSymbol parameter => [parameter.Type],
            _ => [],
        });

    /// <summary>The type that the symbol sits in.</summary>
    public ReferencePath ContainingType() => TypeOf(static symbol =>
        symbol.ContainingType is { } type ? [type] : []);

    private static ReferencePath TypeOf(Func<ISymbol, IEnumerable<ITypeSymbol>> types) =>
        new((symbol, _) => types(symbol).Select(static type => new TypeReference(type, null)));

    private static IEnumerable<INamedTypeSymbol> BaseTypes(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }
}

/// <summary>A place where a symbol names another type. See <see cref="ReferencePaths"/>.</summary>
public sealed class ReferencePath
{
    internal ReferencePath(
        Func<ISymbol, CancellationToken, IEnumerable<TypeReference>> find, Func<string, Addition>? write = null)
    {
        Find = find;
        Write = write;
    }

    internal Func<ISymbol, CancellationToken, IEnumerable<TypeReference>> Find { get; }

    /// <summary>Whether this is <see cref="ReferencePaths.AnyBaseType"/>.</summary>
    internal bool IsAnyBaseType { get; init; }

    /// <summary>Writes a reference to a type, or <see langword="null"/> when that takes more than its name.</summary>
    internal Func<string, Addition>? Write { get; }

    /// <summary>
    ///     What a code fix puts in the parentheses when it adds this attribute. Needed when the attribute has a
    ///     required argument besides the type.
    /// </summary>
    /// <example><code>via.Attribute("Shop.MayRaiseAttribute`1").TypeArgument(0).FixWithArguments("\"when \"")</code></example>
    /// <param name="arguments">The arguments as C#, without the parentheses.</param>
    public ReferencePath FixWithArguments(string arguments) =>
        string.IsNullOrWhiteSpace(arguments) ? throw new ArgumentException("The arguments can't be empty.", nameof(arguments))
        : SyntaxFactory.ParseAttributeArgumentList("(" + arguments + ")") is not { ContainsDiagnostics: false }
            ? throw new ArgumentException($"'{arguments}' isn't a list of attribute arguments in C#.", nameof(arguments))
        : Write is not { } write || write("") is not { Kind: AdditionKind.Attribute } sample || sample.Text.EndsWith(")", StringComparison.Ordinal)
            ? throw new InvalidOperationException("Only a path through the type argument of an attribute can take arguments.")
            : new ReferencePath(Find, target => write(target).WithArguments(arguments, arguments));
}

/// <summary>A type that a symbol names, and where. Without a location, the symbol itself is underlined.</summary>
internal readonly record struct TypeReference(ITypeSymbol Type, Location? Location);

/// <summary>An attribute that names another type.</summary>
public sealed class AttributePath
{
    private readonly string _name;

    internal AttributePath(string name) => _name = name;

    /// <summary>In a type argument: <c>[Applies&lt;Order&gt;]</c>.</summary>
    /// <param name="index">Which one, from 0.</param>
    public ReferencePath TypeArgument(int index) => In(attribute =>
        attribute.AttributeClass is { } type && index < type.TypeArguments.Length ? [type.TypeArguments[index]] : [],
        IsOnlyTypeArgument(_name, index) ? target => Addition.Of(AdditionKind.Attribute, _name, target) : null);

    /// <summary>In a constructor argument: <c>[Applies(typeof(Order))]</c>. Each type of an array counts.</summary>
    /// <param name="index">Which one, from 0.</param>
    public ReferencePath Argument(int index) => In(attribute =>
        index < attribute.ConstructorArguments.Length ? TypesIn(attribute.ConstructorArguments[index]) : [],
        index == 0 && !_name.Contains('`') ? target => WithTypeOf("", target) : null);

    /// <summary>In a named argument: <c>[Applies(To = typeof(Order))]</c>. Each type of an array counts.</summary>
    /// <param name="name">The property or field of the attribute.</param>
    public ReferencePath Argument(string name) => In(attribute =>
        attribute.NamedArguments.Where(argument => argument.Key == name)
            .SelectMany(static argument => TypesIn(argument.Value)),
        _name.Contains('`') ? null : target => WithTypeOf(name + " = ", target));

    private Addition WithTypeOf(string prefix, string target) =>
        Addition.Of(AdditionKind.Attribute, _name).WithArguments(
            prefix + "typeof(" + target + ")", prefix + "typeof(" + Addition.ShortName(target) + ")");

    internal static bool IsOnlyTypeArgument(string metadataName, int index) =>
        index == 0 && metadataName.EndsWith("`1", StringComparison.Ordinal);

    private ReferencePath In(
        Func<AttributeData, IEnumerable<ITypeSymbol>> types, Func<string, Addition>? write) =>
        new((symbol, ct) => symbol.GetAttributes()
            .Where(attribute => attribute.AttributeClass is { } type && MetadataName.Matches(type, _name))
            .SelectMany(attribute => types(attribute).Select(type =>
                new TypeReference(type, LocationOf(attribute, symbol, ct)))), write);

    // Null in a generated part, where the finding would be lost. That leaves the symbol itself to point at.
    private static Location? LocationOf(AttributeData attribute, ISymbol symbol, CancellationToken ct) =>
        attribute.ApplicationSyntaxReference is { } reference
        && !GeneratedCode.Contains(reference.SyntaxTree, GeneratedCode.OptionsOf(symbol))
            ? reference.GetSyntax(ct).GetLocation()
            : null;

    private static IEnumerable<ITypeSymbol> TypesIn(TypedConstant value) =>
        value.Kind switch
        {
            TypedConstantKind.Type when value.Value is ITypeSymbol type => [type],
            TypedConstantKind.Array when !value.IsNull => value.Values.SelectMany(TypesIn),
            _ => [],
        };
}

/// <summary>A generic base type or interface that names another type.</summary>
public sealed class GenericPath
{
    private readonly string _name;
    private readonly AdditionKind _kind;
    private readonly Func<INamedTypeSymbol, IEnumerable<INamedTypeSymbol>> _types;

    internal GenericPath(string name, AdditionKind kind, Func<INamedTypeSymbol, IEnumerable<INamedTypeSymbol>> types)
    {
        _name = name;
        _kind = kind;
        _types = types;
    }

    /// <summary>In a type argument: <c>class OrderHandler : Handler&lt;Order&gt;</c>.</summary>
    /// <param name="index">Which one, from 0.</param>
    public ReferencePath TypeArgument(int index) => new((symbol, ct) =>
        symbol is not INamedTypeSymbol type
            ? []
            : _types(type)
                .Where(generic => index < generic.TypeArguments.Length && MetadataName.Matches(generic, _name))
                .Select(generic => new TypeReference(
                    generic.TypeArguments[index], InBaseList(type, generic, generic.TypeArguments[index], ct))),
        AttributePath.IsOnlyTypeArgument(_name, index) ? target => Addition.Of(_kind, _name, target) : null);

    // Null when the type gets it from a base type or a generated part, which leaves only its own name to point at.
    private static Location? InBaseList(
        INamedTypeSymbol type, INamedTypeSymbol generic, ITypeSymbol argument, CancellationToken ct)
    {
        var entries = GeneratedCode.WrittenPartsOf(type)
            .Select(reference => reference.GetSyntax(ct))
            .OfType<BaseTypeDeclarationSyntax>()
            .SelectMany(static declaration => declaration.BaseList?.Types ?? default)
            .Select(static entry => entry.Type)
            .Where(entry => entry.DescendantNodesAndSelf().OfType<GenericNameSyntax>()
                .FirstOrDefault()?.Identifier.ValueText == generic.Name)
            .ToList();
        return (entries.FirstOrDefault(entry => entry.DescendantNodes().OfType<SimpleNameSyntax>()
                .Any(name => name.Identifier.ValueText == argument.Name))
            ?? entries.FirstOrDefault())?.GetLocation();
    }
}
