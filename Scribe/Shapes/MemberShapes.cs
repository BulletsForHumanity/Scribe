using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>Describes methods, constructors, operators or conversions.</summary>
public sealed partial class MethodShape : MemberShape<IMethodSymbol, MethodShape>
{
    internal MethodShape(MemberRules rules, ShapeLabel label = default)
        : base(rules, label)
    {
    }

    private protected override MethodShape Create(MemberRules rules, ShapeLabel label) => new(rules, label);

    /// <summary>Look only at methods that return <paramref name="typeName"/>.</summary>
    /// <param name="typeName">Metadata name or C# spelling, such as <c>void</c> or <c>int[]</c>. Any construction of a generic type matches.</param>
    public MethodShape Returning(string typeName)
    {
        var name = ValidName(typeName);
        return WithFilter(SymbolFilter.Where(
            method => MetadataName.MatchesType(((IMethodSymbol)method).ReturnType, name),
            "returning " + MetadataName.Short(name)));
    }

    /// <summary>
    ///     Require exactly these parameter types, in this order. To count parameters instead, use
    ///     <c>MustHaveAtLeast(1, Stencil.Parameters())</c> and the like.
    /// </summary>
    /// <param name="typeNames">Metadata names or C# spellings.</param>
    public MethodShape MustHaveParameters(params string[] typeNames) => MustHaveParameters(null, typeNames);

    /// <summary>As <see cref="MustHaveParameters(string[])"/>, with your own diagnostic.</summary>
    public MethodShape MustHaveParameters(DiagnosticSpec? spec, IReadOnlyList<string> typeNames)
    {
        if (typeNames is null || typeNames.Count == 0)
        {
            throw new ArgumentException("At least one type is needed. For none, use MustHaveNoParameters.", nameof(typeNames));
        }

        var names = typeNames.Select(ValidName).ToArray();
        var expected = string.Join(", ", names.Select(MetadataName.Short));
        return AddCheck(
            defaultId: "SCRIBE130",
            defaultTitle: "Member must have the right parameters",
            defaultMessage: "Member '{0}' must take the parameters ({1})",
            defaultSeverity: DiagnosticSeverity.Error,
            defaultSquiggle: SquiggleAt.Identifier,
            defaultFix: FixKind.None,
            predicate: (method, _, _) =>
                method.Parameters.Length == names.Length
                && method.Parameters.Zip(names, static (parameter, name) => MetadataName.MatchesType(parameter.Type, name))
                    .All(static matches => matches),
            messageArgs: method => EquatableArray.Create(Wording.NameOf(method), expected),
            spec: spec);
    }

    private static bool IsPartial(IMethodSymbol method) =>
        method.IsPartialDefinition || method.PartialDefinitionPart is not null;
}

/// <summary>Describes properties or indexers.</summary>
public sealed partial class PropertyShape : MemberShape<IPropertySymbol, PropertyShape>
{
    internal PropertyShape(MemberRules rules, ShapeLabel label = default)
        : base(rules, label)
    {
    }

    private protected override PropertyShape Create(MemberRules rules, ShapeLabel label) => new(rules, label);

    /// <summary>Look only at properties of type <paramref name="typeName"/>.</summary>
    /// <inheritdoc cref="MethodShape.Returning" path="/param"/>
    public PropertyShape OfType(string typeName) =>
        WithFilter(SymbolFilter.OfType(static symbol => ((IPropertySymbol)symbol).Type, ValidName(typeName)));
}

/// <summary>Describes fields or enum members.</summary>
public sealed partial class FieldShape : MemberShape<IFieldSymbol, FieldShape>
{
    internal FieldShape(MemberRules rules, ShapeLabel label = default)
        : base(rules, label)
    {
    }

    private protected override FieldShape Create(MemberRules rules, ShapeLabel label) => new(rules, label);

    /// <summary>Look only at fields of type <paramref name="typeName"/>.</summary>
    /// <inheritdoc cref="MethodShape.Returning" path="/param"/>
    public FieldShape OfType(string typeName) =>
        WithFilter(SymbolFilter.OfType(static symbol => ((IFieldSymbol)symbol).Type, ValidName(typeName)));
}

/// <summary>Describes events of a type.</summary>
public sealed partial class EventShape : MemberShape<IEventSymbol, EventShape>
{
    internal EventShape(MemberRules rules, ShapeLabel label = default)
        : base(rules, label)
    {
    }

    private protected override EventShape Create(MemberRules rules, ShapeLabel label) => new(rules, label);

    /// <summary>Look only at events whose delegate is <paramref name="typeName"/>.</summary>
    /// <inheritdoc cref="MethodShape.Returning" path="/param"/>
    public EventShape OfType(string typeName) =>
        WithFilter(SymbolFilter.OfType(static symbol => ((IEventSymbol)symbol).Type, ValidName(typeName)));
}

/// <summary>Describes members of every kind. It has only the rules that all of them share.</summary>
public sealed class AnyMemberShape : MemberShape<ISymbol, AnyMemberShape>
{
    internal AnyMemberShape(MemberRules rules, ShapeLabel label = default)
        : base(rules, label)
    {
    }

    private protected override AnyMemberShape Create(MemberRules rules, ShapeLabel label) => new(rules, label);
}

/// <summary>Describes parameters of methods, constructors, indexers and delegates.</summary>
public sealed partial class ParameterShape : SymbolShape<IParameterSymbol, ParameterShape>
{
    internal ParameterShape(MemberRules rules, ShapeLabel label = default)
        : base(rules, label)
    {
    }

    private protected override ParameterShape Create(MemberRules rules, ShapeLabel label) => new(rules, label);

    /// <summary>Look only at parameters of type <paramref name="typeName"/>.</summary>
    /// <inheritdoc cref="MethodShape.Returning" path="/param"/>
    public ParameterShape OfType(string typeName) =>
        WithFilter(SymbolFilter.OfType(static symbol => ((IParameterSymbol)symbol).Type, ValidName(typeName)));
}

/// <summary>Describes type parameters of generic types and methods.</summary>
public sealed partial class TypeParameterShape : SymbolShape<ITypeParameterSymbol, TypeParameterShape>
{
    internal TypeParameterShape(MemberRules rules, ShapeLabel label = default)
        : base(rules, label)
    {
    }

    private protected override TypeParameterShape Create(MemberRules rules, ShapeLabel label) => new(rules, label);
}
