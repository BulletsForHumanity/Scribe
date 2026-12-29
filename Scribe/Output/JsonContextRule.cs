using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     Finds each <c>JsonSerializerContext</c> that should use a converter from <see cref="ValueRenderer"/> but doesn't,
///     because the generator of System.Text.Json can't see code that is generated in the same project.
/// </summary>
internal static class JsonContextRule
{
    private const string Json = "System.Text.Json.Serialization.";

    /// <param name="values">The types with a generated converter.</param>
    /// <param name="hasInvariant">Whether the setters of a type became private, because it is checked as a whole.</param>
    public static TypeShape For(TypeShape values, Func<INamedTypeSymbol, bool> hasInvariant) =>
        new TypeShape(values.Definition.FirstRuleId)
            .DerivedFrom(Json + "JsonSerializerContext")
            .CheckEach(
                (context, compilation, ct) => Find(context, values.Definition, compilation, ct),
                "SCRIBE410",
                "JSON context can't see a converter",
                "'{0}' can't see the JSON converter of '{1}', because it is generated in the same project. {2}. Add 'new {1}.ValueJsonConverter()' to the converters in the options of the context, or move '{1}' to another project.",
                (context, missed) => EquatableArray.Create(context.Name, NameOf(missed.Value), ConsequenceOf(missed.Value, hasInvariant)),
                location: static missed => missed.Location);

    private static string NameOf(INamedTypeSymbol value) =>
        value.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);

    private static string ConsequenceOf(INamedTypeSymbol value, Func<INamedTypeSymbol, bool> hasInvariant)
    {
        // The code of the context sets the values of a struct one by one, unless this attribute names a constructor.
        if (value.IsValueType && hasInvariant(value)
            && !value.InstanceConstructors.Any(static constructor => constructor.GetAttributes().Any(static attribute => Is(attribute, "JsonConstructorAttribute"))))
        {
            return "Its code for the type doesn't even compile until the type has '[method: JsonConstructor]'";
        }

        // Generated code keeps several checked values in one tuple.
        return value.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic).ToArray() is [{ Type.IsTupleType: false }]
            ? "It writes an object instead of the value alone, and can't read the value"
            : "It reads the type without the converter, so bad values throw an ArgumentException instead of a JsonException";
    }

    private static IEnumerable<(INamedTypeSymbol Value, Location? Location)> Find(
        INamedTypeSymbol context, ShapeDefinition values, Compilation compilation, CancellationToken ct)
    {
        var settings = Settings.Of(context);
        if (!Walk(settings).Any())
        {
            return [];
        }

        // Only now, because this reads the whole project.
        var provided = Provided.In(compilation, ct);
        return Walk(settings with { Converted = [.. settings.Converted, .. provided.Converted] })
            .Where(found => !provided.Used.Contains(found.Value));

        // One warning for each value, at the first attribute that leads to it.
        IEnumerable<(INamedTypeSymbol Value, Location? Location)> Walk(Settings settings)
        {
            var reached = new HashSet<ITypeSymbol>(settings.Converted, SymbolEqualityComparer.Default);
            return context.GetAttributes()
                .Where(static attribute => Is(attribute, "JsonSerializableAttribute"))
                .SelectMany(attribute => attribute.ConstructorArguments.FirstOrDefault() is { Kind: TypedConstantKind.Type, Value: ITypeSymbol root }
                    ? ReachableFrom(root, reached, settings, compilation.Assembly, ct)
                        .Where(type => IsImplemented(type) && values.AppliesTo(type, compilation))
                        .Select(type => (type, LocationOf(attribute, ct)))
                    : []);
        }
    }

    /// <summary>What the options of a context say about the types it writes code for.</summary>
    /// <param name="IncludesFields">Whether public fields count.</param>
    /// <param name="IgnoresReadOnly">Whether properties without a public setter don't count.</param>
    /// <param name="Converted">Types with a converter that the user wrote. The context doesn't look into them.</param>
    private sealed record Settings(bool IncludesFields, bool IgnoresReadOnly, ITypeSymbol[] Converted)
    {
        public static Settings Of(INamedTypeSymbol context)
        {
            var options = context.GetAttributes().Where(static attribute => Is(attribute, "JsonSourceGenerationOptionsAttribute"))
                .SelectMany(static attribute => attribute.NamedArguments)
                .ToArray();
            return new Settings(
                options.Any(static option => option is { Key: "IncludeFields", Value.Value: true }),
                options.Any(static option => option is { Key: "IgnoreReadOnlyProperties", Value.Value: true }),
                [
                    .. options.Where(static option => option is { Key: "Converters", Value: { Kind: TypedConstantKind.Array, IsNull: false } })
                        .SelectMany(static option => option.Value.Values)
                        .Select(static converter => converter.Value)
                        .OfType<INamedTypeSymbol>()
                        .Where(static converter => !converter.Locations.Any(IsGenerated))
                        .Select(ConvertedBy)
                        .OfType<ITypeSymbol>(),
                ]);
        }
    }

    /// <summary>The <c>T</c> of the <c>JsonConverter&lt;T&gt;</c> that <paramref name="converter"/> is.</summary>
    private static ITypeSymbol? ConvertedBy(INamedTypeSymbol converter)
    {
        for (var type = converter; type is not null; type = type.BaseType)
        {
            if (type.OriginalDefinition.ToDisplayString() == Json + "JsonConverter<T>")
            {
                return type.TypeArguments[0];
            }
        }

        return null;
    }

    private static Location? LocationOf(AttributeData attribute, CancellationToken ct) =>
        attribute.ApplicationSyntaxReference?.GetSyntax(ct) is not AttributeSyntax syntax ? null
            : syntax.ArgumentList?.Arguments.FirstOrDefault()?.Expression is TypeOfExpressionSyntax typeOf ? typeOf.Type.GetLocation()
            : syntax.GetLocation();

    /// <summary>
    ///     The types that the context writes code for, as far as they can lead to a type of this project. It follows the
    ///     same properties and elements as the generator of System.Text.Json.
    /// </summary>
    private static IEnumerable<INamedTypeSymbol> ReachableFrom(
        ITypeSymbol root, HashSet<ITypeSymbol> reached, Settings settings, IAssemblySymbol project, CancellationToken ct)
    {
        var open = new Stack<ITypeSymbol>();
        open.Push(root);
        while (open.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var next = open.Pop();
            if (next is IArrayTypeSymbol array)
            {
                open.Push(array.ElementType);
                continue;
            }

            // A type from elsewhere can only lead back to this project through its type arguments.
            if (next is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface } type
                || (!type.IsGenericType && !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, project))
                || !reached.Add(type))
            {
                continue;
            }

            yield return type;
            foreach (var used in UsedBy(type, settings))
            {
                open.Push(used);
            }
        }
    }

    private static IEnumerable<ITypeSymbol> UsedBy(INamedTypeSymbol type, Settings settings)
    {
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || type.OriginalDefinition.ToDisplayString() is "System.Memory<T>" or "System.ReadOnlyMemory<T>")
        {
            return type.TypeArguments;
        }

        // The context sees a converter that the user wrote. A generated one asks the context for the values in the type.
        if (HasVisibleConverter(type))
        {
            return [];
        }

        var derived = type.GetAttributes()
            .Where(static attribute => Is(attribute, "JsonDerivedTypeAttribute"))
            .Select(static attribute => attribute.ConstructorArguments.FirstOrDefault())
            .Where(static argument => argument.Kind == TypedConstantKind.Type)
            .Select(static argument => argument.Value)
            .OfType<ITypeSymbol>();
        var elements = type.AllInterfaces.Add(type)
            .Where(static face => face.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                || face.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IAsyncEnumerable<T>")
            .Select(static face => face.TypeArguments[0])
            .ToArray();
        return derived.Concat(elements.Length > 0 ? elements : MembersOf(type, settings));
    }

    private static IEnumerable<ITypeSymbol> MembersOf(INamedTypeSymbol type, Settings settings)
    {
        // A member that is overridden or hidden doesn't count again.
        var names = new HashSet<string>();
        var types = type.TypeKind == TypeKind.Interface ? type.AllInterfaces.Insert(0, type) : BasesOf(type);
        foreach (var member in types.SelectMany(static declaring => declaring.GetMembers()))
        {
            var used = member switch
            {
                IPropertySymbol { IsStatic: false, IsIndexer: false, Type: var of } => of,
                IFieldSymbol { IsStatic: false, IsImplicitlyDeclared: false } field => field.Type,
                _ => null,
            };
            if (used is null || !names.Add(member.Name))
            {
                continue;
            }

            var attributes = member.GetAttributes();
            var isIncluded = (member.DeclaredAccessibility == Accessibility.Public
                    && (member is IPropertySymbol property ? !settings.IgnoresReadOnly || CanBeSet(property) : settings.IncludesFields))
                || attributes.Any(static attribute => Is(attribute, "JsonIncludeAttribute"));
            var isIgnored = attributes.Any(static attribute => Is(attribute, "JsonIgnoreAttribute")
                && attribute.NamedArguments.All(static argument => argument is not { Key: "Condition", Value.Value: not Always }));
            if (isIncluded && !isIgnored && !HasVisibleConverter(member))
            {
                yield return used;
            }
        }

        // JSON can also set a property through the parameter of a constructor.
        static bool CanBeSet(IPropertySymbol property) =>
            property.SetMethod is { DeclaredAccessibility: Accessibility.Public }
            || property.ContainingType.InstanceConstructors.SelectMany(static constructor => constructor.Parameters)
                .Any(parameter => string.Equals(parameter.Name, property.Name, StringComparison.OrdinalIgnoreCase));

        static IEnumerable<INamedTypeSymbol> BasesOf(INamedTypeSymbol type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                yield return current;
            }
        }
    }

    // JsonIgnoreCondition.Always, which is also the default.
    private const int Always = 1;

    private static bool Is(AttributeData attribute, string name) => attribute.AttributeClass?.ToDisplayString() == Json + name;

    private static bool HasVisibleConverter(ISymbol symbol) =>
        ConverterOf(symbol) is { } attribute
        && !(attribute.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol converter && converter.Locations.Any(IsGenerated));

    /// <summary>Whether Scribe wrote the converter of <paramref name="type"/>, in this project.</summary>
    private static bool IsImplemented(INamedTypeSymbol type) =>
        ConverterOf(type)?.ApplicationSyntaxReference is { SyntaxTree: var tree } && IsGenerated(tree);

    private static AttributeData? ConverterOf(ISymbol symbol) =>
        symbol.GetAttributes().FirstOrDefault(static attribute => Is(attribute, "JsonConverterAttribute"));

    private static bool IsGenerated(Location location) => location.SourceTree is { } tree && IsGenerated(tree);

    private static bool IsGenerated(SyntaxTree tree) => tree.FilePath.EndsWith(ValueType.HintEnding, StringComparison.Ordinal);

    /// <summary>
    ///     The types that already get a converter somewhere in the project. Which context gets it can't be seen, so this
    ///     counts for all of them. Generated code counts too: a library can write a resolver that has the converters.
    /// </summary>
    /// <param name="used">Types whose generated converter is used.</param>
    /// <param name="converted">Types with a converter that the user wrote.</param>
    private sealed class Provided(HashSet<ISymbol> used, HashSet<ITypeSymbol> converted)
    {
        private static readonly ConditionalWeakTable<Compilation, Provided> s_known = new();

        // After an edit, only the file that changed is read again.
        private static readonly ConditionalWeakTable<SyntaxTree, SimpleNameSyntax[]> s_names = new();

        public HashSet<ISymbol> Used { get; } = used;

        public HashSet<ITypeSymbol> Converted { get; } = converted;

        public static Provided In(Compilation compilation, CancellationToken ct) =>
            s_known.GetValue(compilation, _ => Read(compilation, ct));

        private static Provided Read(Compilation compilation, CancellationToken ct)
        {
            var used = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            var converted = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var trees = compilation.SyntaxTrees.Where(static tree => !IsGenerated(tree)).ToArray();

            // Such as KeyConverter, for class KeyConverter<T> : JsonConverter<T>.
            var ownConverters = new HashSet<string>(
                BaseListIndex.Follow(trees.Select(tree => BaseListIndex.Read(tree, ct)).ToImmutableArray(), ["JsonConverter"], ct).Select(MetadataName.Short));
            foreach (var tree in trees)
            {
                var names = s_names.GetValue(tree, _ => NamesIn(tree, ct))
                    .Where(name => name is IdentifierNameSyntax || IsOfPackage(name) || ownConverters.Contains(name.Identifier.ValueText))
                    .ToArray();
                if (names.Length == 0)
                {
                    continue;
                }

#pragma warning disable RS1030 // The use can be in any file. This runs once, and only for a project that may get the warning.
                var model = compilation.GetSemanticModel(tree);
#pragma warning restore RS1030
                foreach (var name in names)
                {
                    if (model.GetSymbolInfo(name, ct).Symbol is not INamedTypeSymbol converter)
                    {
                        continue;
                    }

                    if (name is IdentifierNameSyntax)
                    {
                        used.Add(converter.ContainingType ?? converter);
                    }
                    else if (ConvertedBy(converter) is { } type and not ITypeParameterSymbol)
                    {
                        converted.Add(type);
                    }
                }
            }

            return new Provided(used, converted);
        }

        // A generic converter from a package, by the usual ending of its name.
        private static bool IsOfPackage(SimpleNameSyntax name) => name.Identifier.ValueText.EndsWith("Converter", StringComparison.Ordinal);

        // In an attribute, the name of the generated converter doesn't help: System.Text.Json can't see it there either.
        // JsonConverter<T> itself says something only as a base type. Elsewhere it can be any converter.
        private static SimpleNameSyntax[] NamesIn(SyntaxTree tree, CancellationToken ct) =>
            tree.GetRoot(ct).DescendantNodes(static node =>
                    node is not (AttributeListSyntax or InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }))
                .OfType<SimpleNameSyntax>()
                .Where(static name => name is IdentifierNameSyntax { Identifier.ValueText: "ValueJsonConverter" }
                    || (name is GenericNameSyntax
                        && (name.Identifier.ValueText != "JsonConverter" || name.FirstAncestorOrSelf<BaseListSyntax>() is not null)))
                .ToArray();
    }
}
