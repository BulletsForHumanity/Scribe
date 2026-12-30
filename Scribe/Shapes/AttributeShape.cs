using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     Describes how an attribute has to be used. <see cref="Stencil.Attribute(string)"/> starts one.
/// </summary>
/// <remarks>
///     <para>Give it to <c>WithAttribute</c> or <c>MustHaveAttribute</c> of any shape, as often as you like. On
///     its own, it looks at every type, member and parameter with the attribute, and at the assembly.</para>
///     <para>What an attribute leaves out isn't checked: a missing optional argument breaks no rule.</para>
/// </remarks>
public sealed partial class AttributeShape : RuleSource
{
    private readonly ImmutableArray<ShapeCheck> _checks;

    internal AttributeShape(string metadataName)
        : this(metadataName, ImmutableArray<ShapeCheck>.Empty)
    {
    }

    private AttributeShape(string metadataName, ImmutableArray<ShapeCheck> checks)
    {
        Name = metadataName;
        _checks = checks;
    }

    internal string Name { get; }

    internal override IEnumerable<ShapeDefinition> Definitions =>
        _checks.IsEmpty
            ? []
            : new Shape[]
            {
                Stencil.Types().WithAttribute(this),
                Stencil.Members().WithAttribute(this),
                Stencil.Parameters().WithAttribute(this),
                Stencil.Assembly().WithAttribute(this),
            }.Select(static shape => shape.Definition);

    /// <summary>Add these rules to a shape whose matches carry the attribute.</summary>
    internal TShape AddTo<TShape>(TShape shape)
        where TShape : Shape =>
        (TShape)_checks.Aggregate((Shape)shape, static (current, check) => current.WithRule(check));

    /// <summary>
    ///     Add your own rule for a constructor argument. It runs for each element of an array.
    ///     <paramref name="predicate"/> returns <see langword="true"/> when the value is fine.
    /// </summary>
    /// <typeparam name="T">Type of the argument. For an enum, name the enum, or <c>int</c> to get its number.</typeparam>
    /// <param name="index">Which argument, from 0.</param>
    /// <param name="predicate">Whether the value satisfies the rule.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message. <c>{0}</c> is the value and <c>{1}</c> the attribute.</param>
    /// <param name="severity">Severity.</param>
    public AttributeShape CheckArgument<T>(
        int index,
        Func<T, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        Check(new ArgumentKey(index), predicate, id, title, message, severity);

    /// <summary>Add your own rule for a named argument, such as <c>Name = "x"</c>.</summary>
    /// <inheritdoc cref="CheckArgument{T}(int, Func{T, bool}, string, string, string, DiagnosticSeverity)"/>
    public AttributeShape CheckArgument<T>(
        string name,
        Func<T, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        Check(new ArgumentKey(name), predicate, id, title, message, severity);

    private AttributeShape Check<T>(
        ArgumentKey key, Func<T, bool> predicate, string id, string title, string message, DiagnosticSeverity severity) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : AddForValues(null, severity, new DiagnosticSpec(id, title, message), key,
                (value, type) => value switch
                {
                    T typed => predicate(typed),
                    // The compiler gives the number of an enum's member.
                    not null when type is { TypeKind: TypeKind.Enum } && typeof(T).IsEnum => predicate((T)Enum.ToObject(typeof(T), value)),
                    _ => true,
                });

    private AttributeShape TypeArgumentIs(
        DiagnosticSpec? spec, DiagnosticSeverity severity, ArgumentKey key, TypeShape shape) =>
        AddForTypes(spec, severity, "SCRIBE201", shape, new AttributePath(Name).TypeArgument(key.Index), (attribute, ct) =>
            attribute.AttributeClass is { } type && key.Index < type.TypeArguments.Length
                ? [(type.TypeArguments[key.Index], TypeArgumentLocation(attribute, key.Index, ct))]
                : []);

    private AttributeShape ArgumentIs(
        DiagnosticSpec? spec, DiagnosticSeverity severity, ArgumentKey key, TypeShape shape) =>
        AddForTypes(spec, severity, "SCRIBE202", shape,
            key.Name is null ? new AttributePath(Name).Argument(key.Index) : new AttributePath(Name).Argument(key.Name), (attribute, ct) => Values(attribute, key)
            .Select((value, element) => (type: value.Value as ITypeSymbol, element))
            .Where(static entry => entry.type is not null)
            .Select(entry => (entry.type!, ArgumentLocation(attribute, key, entry.element, ct))));

    private AttributeShape ArgumentMatches(
        DiagnosticSpec? spec, DiagnosticSeverity severity, ArgumentKey key, string pattern)
    {
        var regex = Shape.ValidPattern(pattern);
        return AddForValues(
            spec,
            severity,
            new DiagnosticSpec("SCRIBE203", "Wrong attribute argument", "The argument '{0}' of [{1}] must match '{2}'"),
            key,
            (value, _) => value is not string text || regex.IsMatch(text),
            pattern);
    }

    private AttributeShape ArgumentNotEmpty(DiagnosticSpec? spec, DiagnosticSeverity severity, ArgumentKey key) =>
        AddForValues(
            spec,
            severity,
            new DiagnosticSpec("SCRIBE204", "Empty attribute argument", "The argument {2} of [{1}] must not be empty"),
            key,
            static (value, type) => type is not { SpecialType: SpecialType.System_String }
                || !string.IsNullOrWhiteSpace((string?)value),
            key.ToString());

    private AttributeShape AddForTypes(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        string id,
        TypeShape shape,
        ReferencePath path,
        Func<AttributeData, CancellationToken, IEnumerable<(ITypeSymbol Type, Location? Location)>> types)
    {
        var definition = (shape ?? throw new ArgumentNullException(nameof(shape))).Definition;
        var name = MetadataName.ShortAttribute(Name);
        return Add(
            spec,
            severity,
            new DiagnosticSpec(id, "Wrong type in an attribute", "'{0}' in [{1}] must be {2}"),
            (attribute, compilation, ct) => types(attribute, ct)
                .Where(found => found.Type.TypeKind != TypeKind.Error
                    && !(found.Type is INamedTypeSymbol type && definition.AppliesTo(type, compilation)))
                .Select(found => new CheckFinding(
                    EquatableArray.Create(
                        found.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                        name,
                        definition.DescribeOne()),
                    Location: found.Location)),
            new ExpectedType(null, path, shape));
    }

    private AttributeShape AddForValues(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        ArgumentKey key,
        Func<object?, ITypeSymbol?, bool> isFine,
        string? extra = null)
    {
        var name = MetadataName.ShortAttribute(Name);
        return Add(spec, severity, defaults, (attribute, _, ct) => Values(attribute, key)
            .Select(static (value, element) => (value, element))
            .Where(entry => !isFine(entry.value.Value, entry.value.Type))
            .Select(entry => new CheckFinding(
                EquatableArray.Create(
                    Convert.ToString(entry.value.Value, CultureInfo.InvariantCulture) ?? "", name, extra ?? ""),
                Location: ArgumentLocation(attribute, key, entry.element, ct))));
    }

    private AttributeShape Add(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        Func<AttributeData, Compilation, CancellationToken, IEnumerable<CheckFinding>> find,
        ExpectedType? expects = null)
    {
        var diagnostic = RuleIds.Resolve(spec, defaults, severity);
        return new(Name, _checks.Add(new ShapeCheck(
            Id: diagnostic.Id!,
            Title: diagnostic.Title!,
            MessageFormat: diagnostic.Message!,
            Severity: diagnostic.Severity!.Value,
            SquiggleAt: diagnostic.Target ?? SquiggleAt.AttributeList,
            FixKind: diagnostic.Fix?.Kind ?? FixKind.None,
            Find: (symbol, compilation, ct) => symbol.GetAttributes()
                .Where(attribute => attribute.AttributeClass is { } type
                    && MetadataName.Matches(type, Name))
                .SelectMany(attribute => find(attribute, compilation, ct)))
        {
            Expects = expects is null ? ImmutableArray<ExpectedType>.Empty : ImmutableArray.Create(expects),
        }));
    }

    private static IEnumerable<TypedConstant> Values(AttributeData attribute, ArgumentKey key)
    {
        if (key.Name is null)
        {
            return key.Index < attribute.ConstructorArguments.Length
                ? Flatten(attribute.ConstructorArguments[key.Index])
                : [];
        }

        return attribute.NamedArguments.Where(argument => argument.Key == key.Name)
            .SelectMany(static argument => Flatten(argument.Value));
    }

    private static IEnumerable<TypedConstant> Flatten(TypedConstant value) =>
        value.Kind switch
        {
            TypedConstantKind.Error => [],
            TypedConstantKind.Array => value.IsNull ? [] : value.Values.SelectMany(Flatten),
            _ => [value],
        };

    private static Location? TypeArgumentLocation(AttributeData attribute, int index, CancellationToken ct) =>
        Syntax(attribute, ct) is { } syntax
            ? (syntax.Name.DescendantNodesAndSelf().OfType<GenericNameSyntax>().FirstOrDefault()
                ?.TypeArgumentList.Arguments.ElementAtOrDefault(index) ?? (SyntaxNode)syntax).GetLocation()
            : null;

    private static Location? ArgumentLocation(
        AttributeData attribute, ArgumentKey key, int element, CancellationToken ct)
    {
        if (Syntax(attribute, ct) is not { } syntax)
        {
            return null;
        }

        var arguments = syntax.ArgumentList?.Arguments ?? default;
        var parameter = key.Name is null
            ? attribute.AttributeConstructor?.Parameters.ElementAtOrDefault(key.Index)
            : null;
        var argument = key.Name is not null
            ? arguments.FirstOrDefault(entry => entry.NameEquals?.Name.Identifier.ValueText == key.Name)
            : arguments.FirstOrDefault(entry => entry.NameColon is { } colon && colon.Name.Identifier.ValueText == parameter?.Name)
                ?? (parameter is { IsParams: true } ? arguments.ElementAtOrDefault(key.Index + element) : null)
                ?? arguments.ElementAtOrDefault(key.Index);
        return argument is null ? syntax.GetLocation() : argument.Expression.GetLocation();
    }

    private static AttributeSyntax? Syntax(AttributeData attribute, CancellationToken ct) =>
        attribute.ApplicationSyntaxReference?.GetSyntax(ct) as AttributeSyntax;

    /// <summary>A constructor argument by position, or a named one.</summary>
    private readonly struct ArgumentKey
    {
        public ArgumentKey(int index) =>
            Index = index < 0 ? throw new ArgumentOutOfRangeException(nameof(index)) : index;

        public ArgumentKey(string name)
        {
            Index = 0;
            Name = Shape.ValidName(name);
        }

        public int Index { get; }

        public string? Name { get; }

        public override string ToString() =>
            Name is null ? "number " + (Index + 1).ToString(CultureInfo.InvariantCulture) : "'" + Name + "'";
    }
}
