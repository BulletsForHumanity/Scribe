using System.Collections.Generic;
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
            : "It treats the type like any other, without what the converter does";
    }

    private static IEnumerable<(INamedTypeSymbol Value, Location? Location)> Find(
        INamedTypeSymbol context, ShapeDefinition values, Compilation compilation, CancellationToken ct)
    {
        var attributes = context.GetAttributes();
        var includesFields = attributes.Any(static attribute =>
            Is(attribute, "JsonSourceGenerationOptionsAttribute")
            && attribute.NamedArguments.Any(static argument => argument is { Key: "IncludeFields", Value.Value: true }));

        // One warning for each value, at the first attribute that leads to it.
        var reached = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var attribute in attributes)
        {
            if (!Is(attribute, "JsonSerializableAttribute")
                || attribute.ConstructorArguments.FirstOrDefault() is not { Kind: TypedConstantKind.Type, Value: ITypeSymbol root })
            {
                continue;
            }

            foreach (var value in ReachableFrom(root, reached, includesFields, compilation.Assembly, ct)
                .Where(type => IsImplemented(type) && values.AppliesTo(type, compilation)))
            {
                if (!Provided.In(compilation, ct).Contains(value))
                {
                    yield return (value, LocationOf(attribute, ct));
                }
            }
        }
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
        ITypeSymbol root, HashSet<ITypeSymbol> reached, bool includesFields, IAssemblySymbol project, CancellationToken ct)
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
            foreach (var used in UsedBy(type, includesFields))
            {
                open.Push(used);
            }
        }
    }

    private static IEnumerable<ITypeSymbol> UsedBy(INamedTypeSymbol type, bool includesFields)
    {
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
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
        return derived.Concat(elements.Length > 0 ? elements : MembersOf(type, includesFields));
    }

    private static IEnumerable<ITypeSymbol> MembersOf(INamedTypeSymbol type, bool includesFields)
    {
        // A member that is overridden or hidden doesn't count again.
        var names = new HashSet<string>();
        var types = type.TypeKind == TypeKind.Interface ? type.AllInterfaces.Insert(0, type) : BasesOf(type);
        foreach (var member in types.SelectMany(static declaring => declaring.GetMembers()))
        {
            var used = member switch
            {
                IPropertySymbol { IsStatic: false, IsIndexer: false } property => property.Type,
                IFieldSymbol { IsStatic: false, IsImplicitlyDeclared: false } field => field.Type,
                _ => null,
            };
            if (used is null || !names.Add(member.Name))
            {
                continue;
            }

            var attributes = member.GetAttributes();
            var isIncluded = (member.DeclaredAccessibility == Accessibility.Public && (member is IPropertySymbol || includesFields))
                || attributes.Any(static attribute => Is(attribute, "JsonIncludeAttribute"));
            var isIgnored = attributes.Any(static attribute => Is(attribute, "JsonIgnoreAttribute")
                && attribute.NamedArguments.All(static argument => argument is not { Key: "Condition", Value.Value: not Always }));
            if (isIncluded && !isIgnored && !HasVisibleConverter(member))
            {
                yield return used;
            }
        }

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
    ///     The types whose converter some code of the project uses, or that have another one. Which context gets it can't be
    ///     seen, so this counts for all of them. Generated code counts too: a library can write a resolver that has the
    ///     converters.
    /// </summary>
    private static class Provided
    {
        private static readonly ConditionalWeakTable<Compilation, HashSet<ISymbol>> s_types = new();

        // After an edit, only the file that changed is read again.
        private static readonly ConditionalWeakTable<SyntaxTree, SimpleNameSyntax[]> s_names = new();

        public static HashSet<ISymbol> In(Compilation compilation, CancellationToken ct) =>
            s_types.GetValue(compilation, _ => Read(compilation, ct));

        private static HashSet<ISymbol> Read(Compilation compilation, CancellationToken ct)
        {
            var types = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            foreach (var tree in compilation.SyntaxTrees.Where(static tree => !IsGenerated(tree)))
            {
                var names = s_names.GetValue(tree, _ => NamesIn(tree, ct));
                if (names.Length == 0)
                {
                    continue;
                }

#pragma warning disable RS1030 // The use can be in any file. This runs once, and only for a project that may get the warning.
                var model = compilation.GetSemanticModel(tree);
#pragma warning restore RS1030
                foreach (var name in names)
                {
                    if (model.GetSymbolInfo(name, ct).Symbol is INamedTypeSymbol converter
                        && (name is GenericNameSyntax ? converter.TypeArguments[0] : converter.ContainingType) is { } type)
                    {
                        types.Add(type);
                    }
                }
            }

            return types;
        }

        // In an attribute, the name of the converter doesn't help: System.Text.Json can't see it there either.
        private static SimpleNameSyntax[] NamesIn(SyntaxTree tree, CancellationToken ct) =>
            tree.GetRoot(ct).DescendantNodes(static node => node is not AttributeListSyntax)
                .OfType<SimpleNameSyntax>()
                .Where(static name => name is IdentifierNameSyntax { Identifier.ValueText: "ValueJsonConverter" }
                    or GenericNameSyntax { Identifier.ValueText: "JsonConverter", Arity: 1 })
                .ToArray();
    }
}
