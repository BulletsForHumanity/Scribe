using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>Why a feature can't be written.</summary>
// Location: where, if not at the name of the type.
internal sealed record ValueProblem(string Feature, string Reason, LocationInfo? Location = null);

/// <summary>What the runtime and the value's type offer, which decides what can be written.</summary>
[Flags]
internal enum ValueAbilities
{
    None = 0,
    Parsable = 1,
    SpanParsable = 2,
    Utf8SpanParsable = 4,
    Formattable = 8,
    SpanFormattable = 16,
    Utf8SpanFormattable = 32,
}

/// <summary>A field or an automatic property.</summary>
// Name: its name in code.
// Type: a type reference for Quill.
// Abilities: what its type can do. Text can do everything the framework has.
// Json: the suffix of the reader's method, such as Int32, or null.
// JsonType: Type, without the ? of a class, which typeof doesn't accept.
// Text: how to read and write it as text when .NET doesn't say, or null.
// IsParsedAsText: whether parsing needs Text, because the type has no interface for it.
internal sealed record ValueMember(
    string Name, string Type, bool IsText, bool IsReference, bool IsNullable, ValueAbilities Abilities, string? Json, string JsonType,
    TextForm? Text, bool IsParsedAsText)
{
    /// <summary>Whether the default format would lose something, as it does with fractions of a second.</summary>
    public bool IsTime => Type is "global::System.DateTime" or "global::System.DateTimeOffset"
        or "global::System.DateOnly" or "global::System.TimeOnly";

    /// <summary>Whether it can be text and back, which the key of a JSON object has to be.</summary>
    public bool CanBeText => IsText || (Text is not null && !JsonType.EndsWith("?", StringComparison.Ordinal)) || Can(ValueAbilities.Parsable | ValueAbilities.Formattable)
        // It has no formats, but ToString() writes what it reads.
        || (Type == "bool" && Can(ValueAbilities.Parsable));

    public bool Can(ValueAbilities abilities) => (Abilities & abilities) == abilities;
}

/// <summary>A type that gets implementations.</summary>
// Name: the name with type parameters, as code inside the type writes it.
// Types: headers of the types around it and its own, from the outside in.
// PathInNamespace: the name with the types around it.
// Written: members that the user wrote, such as CompareTo(object).
// Checks: null when the values aren't checked.
// HasNullAttributes: whether the project can use NotNullWhen and MaybeNullWhen.
// CanRefuseUnknownJson: whether the options for JSON have that setting, which is new in System.Text.Json 8.
// Taken: names that mean something else where the type is, so they can't be shortened.
internal sealed record ValueType(
    string Name,
    string Namespace,
    string FileName,
    EquatableArray<string> Types,
    string PathInNamespace,
    bool IsStruct,
    bool HasUtf8,
    bool HasNullAttributes,
    bool CanRefuseUnknownJson,
    ValueFeatures Features,
    EquatableArray<ValueMember> Values,
    bool HasConstructor,
    bool HasIsValid,
    TypeCheck? Checks,
    EquatableArray<string> Written,
    EquatableArray<string> Taken,
    EquatableArray<ValueProblem> Problems,
    LocationInfo? Location)
{
    /// <summary>Tells apart the shapes that one generator implements.</summary>
    public string ShapeHash { get; init; } = "";

    /// <summary>The end of each file with implementations, by which <see cref="JsonContextRule"/> knows them.</summary>
    public const string HintEnding = ".Values.g.cs";

    /// <summary>
    ///     Differs between shapes, because a type can match two of them while someone types. A second file with the same
    ///     name would take away the code of all types.
    /// </summary>
    public string HintName => FileName + "." + ShapeHash + HintEnding;

    /// <summary>Every name that <see cref="ValueRenderer"/> marks for Quill to shorten.</summary>
    private static readonly HashSet<string> s_shortened = new(StringComparer.Ordinal)
    {
        "ArgumentException", "ArgumentNullException", "ArrayPool", "Comparer", "CultureInfo", "DateTimeStyles", "Encoding",
        "EqualityComparer", "FormatException", "HashCode", "IComparable", "IEquatable", "IFormatProvider", "IFormattable",
        "IParsable", "IReadOnlyList", "ISpanFormattable", "ISpanParsable", "IUtf8SpanFormattable", "IUtf8SpanParsable", "JsonConverter",
        "JsonException", "JsonIgnoreCondition", "JsonNumberHandling", "JsonSerializer", "JsonSerializerOptions", "JsonTokenType", "JsonTypeInfo",
        "JsonUnmappedMemberHandling", "List", "MaybeNullWhen", "NotNullWhen", "NumberStyles", "OperationStatus", "ReadOnlySpan", "Regex",
        "RegexMatchTimeoutException", "RegexOptions", "Span", "StringComparison", "TimeSpan", "Type", "Utf8", "Utf8JsonReader", "Utf8JsonWriter", "ValueText",
    };

    private static readonly SymbolDisplayFormat s_type = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static ValueType From(ShapeMatch<INamedTypeSymbol> match, TypeShape shape, ValueFeatures features, ValueChecks? checks)
    {
        var type = match.Symbol;
        var compilation = match.Compilation;
        var problems = new List<ValueProblem>();
        var lenient = (features & ValueFeatures.WherePossible) != 0;
        features &= ValueFeatures.All;
        var members = ValuesOf(type);
        var values = members.Select(member => Describe(member, compilation)).ToArray();
        var constructor = members.Length == 1 && TakesValue(type, TypeOf(members[0]));

        TypeCheck? check = null;

        if (type.IsRecord)
        {
            features &= ~ValueFeatures.Equality;
        }

        if (members.Any(static member => member.Name.Length == 0))
        {
            // Someone is typing 'record Email(string', and the compiler reports it.
            features = default;
        }
        else if (WhyNever(type, compilation) is { } never)
        {
            lenient = false;
            Refuse(features, "generated code", never, always: checks is not null);
        }
        else if (values.Length == 0)
        {
            lenient = false;
            Refuse(features, "generated code", "it has no field or automatic property", always: checks is not null);
        }
        else if (members.FirstOrDefault(member => IsTaken(member.Name)) is { } clash)
        {
            lenient = false;
            Refuse(features, "generated code", $"a value can't be called '{clash.Name}', because a generated member has that name", always: checks is not null);
        }
        else
        {
            if (checks is not null)
            {
                // Otherwise a misspelled name would turn a check off without anyone noticing.
                problems.AddRange(checks.Unknown(compilation).Select(static name =>
                    new ValueProblem(ValueCheck.What, $"the generator looks for '{name}', which doesn't exist")));
                check = TypeCheck.From(type, members, values, checks, problems);
            }

            if (check is not null && values.Length > 1 && !HasOrder(type, checks))
            {
                // The declared order would silently change when somebody moves a value.
                features &= ~ValueFeatures.Comparison;
            }
            else if (members.FirstOrDefault(member => !WillCompare(TypeOf(member))) is { } incomparable)
            {
                // Whoever wrote an order asked for a comparison.
                Refuse(
                    ValueFeatures.Comparison, "a comparison", $"the type of '{incomparable.Name}' can't be compared",
                    always: (features & ValueFeatures.Comparison) != 0 && values.Length > 1 && HasOrder(type, checks));
            }

            var single = values[0];
            var onlyOne = values.Length > 1 ? "it needs exactly one value, but has " + values.Length : null;
            var create = onlyOne ?? (constructor || CanInitialize(type, members[0])
                ? null
                : $"it needs a constructor that takes '{single.Type.Replace("global::", "")}'");
            if ((create ?? (single.Can(ValueAbilities.Parsable) ? null
                : Exists(compilation, "System.IParsable`1") ? $"the type of '{single.Name}' can't be parsed" : "it needs .NET 7 or later")) is { } noParsing)
            {
                Refuse(ValueFeatures.Parsing, "parsing", noParsing);
            }

            if ((onlyOne ?? (single.Can(ValueAbilities.Formattable) ? null : $"the type of '{single.Name}' can't be formatted")) is { } noFormatting)
            {
                Refuse(ValueFeatures.Formatting, "formatting", noFormatting);
            }

            if (((check is { Values.Count: > 1 } ? null : create)
                ?? (Exists(compilation, "System.Text.Json.Serialization.Metadata.JsonTypeInfo`1") ? null : "it needs System.Text.Json 7 or later")
                ?? (IsGeneric(type) ? "generic types aren't supported" : null)) is { } noJson)
            {
                Refuse(ValueFeatures.Json, "a JSON converter", noJson);
            }
        }

        if (type.GetAttributes().Any(static attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonConverterAttribute"))
        {
            features &= ~ValueFeatures.Json;
        }

        if ((features & ValueFeatures.Json) != 0)
        {
            // System.Text.Json throws for an attribute on a type that has a converter.
            var onType = type.GetAttributes().Select(static attribute => attribute.AttributeClass).OfType<INamedTypeSymbol>()
                .Where(IsForJson).Select(attribute => ((ISymbol)type, attribute));
            foreach (var (member, attribute) in JsonAttributes(members).Concat(onType).ToArray())
            {
                // Always an error: the user would otherwise believe that it works.
                problems.Add(new ValueProblem(
                    "a JSON converter", $"it can't use [{MetadataName.ShortAttribute(MetadataName.Of(attribute))}] on '{member.Name}'",
                    LocationInfo.From(member.Locations.FirstOrDefault())));
                features &= ~ValueFeatures.Json;
            }
        }

        return new ValueType(
            type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            type.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() : "",
            match.FileName,
            EquatableArray.From(MarkedMethod.TypesAround(type)),
            PathOf(type),
            type.IsValueType,
            Exists(compilation, "System.IUtf8SpanParsable`1"),
            compilation.GetTypesByMetadataName("System.Diagnostics.CodeAnalysis.NotNullWhenAttribute")
                .Any(found => compilation.IsSymbolAccessibleWithin(found, compilation.Assembly)),
            Exists(compilation, "System.Text.Json.Serialization.JsonUnmappedMemberHandling"),
            features,
            EquatableArray.From(values),
            constructor,
            members.Length == 1 && ValidatesValue(type, TypeOf(members[0])),
            check,
            EquatableArray.From(type.GetMembers().Where(static member => !member.IsImplicitlyDeclared).Select(Signature)),
            EquatableArray.From(TakenNames(type)),
            EquatableArray.From(problems),
            LocationInfo.From(DeterministicLocations.PrimaryLocation(type)));

        // Create isn't here: 'new' does the same, so it is left out.
        bool IsTaken(string name) => name switch
        {
            "Parse" or "TryParse" => members.Length == 1 && (features & ValueFeatures.Parsing) != 0,
            "TryFormat" => members.Length == 1 && (features & ValueFeatures.Formatting) != 0,
            "CompareTo" => (features & ValueFeatures.Comparison) != 0,
            "ValueJsonConverter" => (features & ValueFeatures.Json) != 0,
            "TryCreate" => checks is not null,
            _ => checks is not null && members.Any(member => name == "Check" + member.Name),
        };

        // What the same generator writes for another type isn't there yet.
        bool WillCompare(ITypeSymbol value) =>
            CanCompare(value)
            || (checks is not null && (features & ValueFeatures.Comparison) != 0
                && WithoutNullable(value) is INamedTypeSymbol { TypeKind: not TypeKind.Error } named
                && SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, compilation.Assembly)
                && !SymbolEqualityComparer.Default.Equals(named, type)
                && (checks.Comparable?.IsMatch(named, compilation) == true
                    || (shape.IsMatch(named, compilation)
                        && ValuesOf(named) is { Length: > 0 } inner
                        && (inner.Length == 1 ? CanCompare(TypeOf(inner[0])) : HasOrder(named, checks)))));

        void Refuse(ValueFeatures refused, string what, string reason, bool always = false)
        {
            if (always || ((features & refused) != 0 && !lenient))
            {
                problems.Add(new ValueProblem(what, reason));
            }

            features &= ~refused;
        }
    }

    private static string? WhyNever(INamedTypeSymbol type, Compilation compilation)
    {
        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            return "it is in another project";
        }

        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.IsStatic || type.IsRefLikeType)
        {
            return "only classes, structs and records can have it";
        }

        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (!current.DeclaringSyntaxReferences.Any(static reference =>
                reference.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
            {
                return $"'{current.Name}' has to be partial";
            }
        }

        // Comparing or parsing half of the values would be wrong without anyone noticing.
        return type.IsValueType || type.BaseType is null or { SpecialType: SpecialType.System_Object }
            ? null
            : "it has a base class";
    }

    private static ISymbol[] ValuesOf(INamedTypeSymbol type)
    {
        var fields = type.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic).ToArray();
        return type.GetMembers()
            .Where(member => member switch
            {
                IFieldSymbol field => !field.IsStatic && !field.IsImplicitlyDeclared,
                IPropertySymbol property => fields.Any(field =>
                    SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property)),
                _ => false,
            })
            .ToArray();
    }

    // The attributes for System.Text.Json that the generated converter can't follow.
    private static IEnumerable<(ISymbol Member, INamedTypeSymbol Attribute)> JsonAttributes(ISymbol[] members)
    {
        foreach (var member in members)
        {
            foreach (var found in member.GetAttributes().Select(static attribute => attribute.AttributeClass).OfType<INamedTypeSymbol>())
            {
                if (IsForJson(found) && found.ToDisplayString() is var name
                    && name is not ("System.Text.Json.Serialization.JsonPropertyNameAttribute" or "System.Text.Json.Serialization.JsonIncludeAttribute")
                    && (members.Length == 1 || name != "System.Text.Json.Serialization.JsonIgnoreAttribute"))
                {
                    yield return (member, found);
                }
            }
        }
    }

    private static bool IsForJson(INamedTypeSymbol? attribute)
    {
        for (; attribute is not null; attribute = attribute.BaseType)
        {
            if (attribute.ToDisplayString() == "System.Text.Json.Serialization.JsonAttribute")
            {
                return true;
            }
        }

        return false;
    }

    private static ITypeSymbol TypeOf(ISymbol member) =>
        member is IFieldSymbol field ? field.Type : ((IPropertySymbol)member).Type;

    private static ValueMember Describe(ISymbol member, Compilation compilation)
    {
        var type = TypeOf(member);
        var isText = type.SpecialType == SpecialType.System_String;
        var abilities = ValueAbilities.None;
        var isParsedAsText = false;
        foreach (var (name, ability) in new[]
        {
            ("IParsable`1", ValueAbilities.Parsable), ("ISpanParsable`1", ValueAbilities.SpanParsable),
            ("IUtf8SpanParsable`1", ValueAbilities.Utf8SpanParsable), ("IFormattable", ValueAbilities.Formattable),
            ("ISpanFormattable", ValueAbilities.SpanFormattable), ("IUtf8SpanFormattable", ValueAbilities.Utf8SpanFormattable),
        })
        {
            // An enum has some of these, but formats through reflection and can't be parsed the same way.
            if (Exists(compilation, "System." + name)
                && (isText || (type.TypeKind != TypeKind.Enum && type.AllInterfaces.Any(candidate => MetadataName.Matches(candidate, "System." + name)))))
            {
                abilities |= ability;
            }
        }

        // Generated code calls it by name.
        if (!isText && !type.GetMembers("ToString").OfType<IMethodSymbol>().Any(static method =>
            method is { DeclaredAccessibility: Accessibility.Public, Parameters.Length: 2 }))
        {
            abilities &= ~(ValueAbilities.Formattable | ValueAbilities.SpanFormattable | ValueAbilities.Utf8SpanFormattable);
        }

        var text = TextForm.Of(WithoutNullable(type));
        if (text is not null && (abilities & ValueAbilities.Parsable) == 0
            && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T && Exists(compilation, "System.IParsable`1"))
        {
            // Version reads UTF-8 on its own. All text goes the same way instead.
            abilities = (abilities | ValueAbilities.Parsable | ValueAbilities.SpanParsable) & ~ValueAbilities.Utf8SpanParsable;
            isParsedAsText = true;
        }

        var name2 = SyntaxFacts.GetKeywordKind(member.Name) == SyntaxKind.None ? member.Name : "@" + member.Name;
        return new ValueMember(
            name2, type.ToDisplayString(s_type), isText, type.IsReferenceType,
            type.IsReferenceType || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T,
            abilities, JsonMethod(type),
            type.WithNullableAnnotation(type.IsReferenceType ? NullableAnnotation.None : type.NullableAnnotation).ToDisplayString(s_type),
            text, isParsedAsText);
    }

    private static string? JsonMethod(ITypeSymbol type) =>
        type.SpecialType switch
        {
            SpecialType.System_String => "String",
            SpecialType.System_Boolean => "Boolean",
            SpecialType.System_Byte => "Byte",
            SpecialType.System_SByte => "SByte",
            SpecialType.System_Int16 => "Int16",
            SpecialType.System_UInt16 => "UInt16",
            SpecialType.System_Int32 => "Int32",
            SpecialType.System_UInt32 => "UInt32",
            SpecialType.System_Int64 => "Int64",
            SpecialType.System_UInt64 => "UInt64",
            SpecialType.System_Single => "Single",
            SpecialType.System_Double => "Double",
            SpecialType.System_Decimal => "Decimal",
            SpecialType.System_DateTime => "DateTime",
            _ when type.ToDisplayString() is "System.Guid" or "System.DateTimeOffset" => type.Name,
            _ => null,
        };

    private static bool HasOrder(INamedTypeSymbol type, ValueChecks? checks) =>
        checks?.Order is { } order && type.InstanceConstructors.Any(constructor =>
            constructor.Parameters.Any(parameter => AttributeSchema.Has(parameter, order)));

    private static bool CanCompare(ITypeSymbol type)
    {
        type = WithoutNullable(type);
        return type.TypeKind == TypeKind.Enum
            || (type is ITypeParameterSymbol parameter ? parameter.ConstraintTypes.SelectMany(static found => found.AllInterfaces.Concat([(INamedTypeSymbol)found])) : type.AllInterfaces)
                .Any(static candidate => MetadataName.Matches(candidate, "System.IComparable`1") || MetadataName.Matches(candidate, "System.IComparable"));
    }

    private static ITypeSymbol WithoutNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    private static bool TakesValue(INamedTypeSymbol type, ITypeSymbol value) =>
        !type.IsAbstract && type.InstanceConstructors.Any(constructor =>
            constructor.Parameters.Length == 1
            && constructor.Parameters[0].RefKind is RefKind.None or RefKind.In
            && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, value));

    private static bool CanInitialize(INamedTypeSymbol type, ISymbol value) =>
        !type.IsAbstract
        && type.InstanceConstructors.Any(static constructor => constructor.Parameters.IsEmpty)
        && value is IPropertySymbol { SetMethod: not null } or IFieldSymbol { IsReadOnly: false };

    private static bool ValidatesValue(INamedTypeSymbol type, ITypeSymbol value) =>
        type.GetMembers("IsValid").OfType<IMethodSymbol>().Any(method =>
            method is { IsStatic: true, ReturnType.SpecialType: SpecialType.System_Boolean, Parameters.Length: 1 }
            && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, value));

    private static bool IsGeneric(INamedTypeSymbol type) =>
        type.IsGenericType || (type.ContainingType is { } outer && IsGeneric(outer));

    private static string PathOf(INamedTypeSymbol type) =>
        (type.ContainingType is { } outer ? PathOf(outer) + "." : "") + type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

    private static bool Exists(Compilation compilation, string metadataName) =>
        !compilation.GetTypesByMetadataName(metadataName).IsEmpty;

    // Only conversions can differ in nothing but what they return.
    private static string Signature(ISymbol member) =>
        member is not IMethodSymbol method ? member.Name
        : method.Name + "(" + string.Join(", ", method.Parameters.Select(static parameter => InSignature(parameter.Type))) + ")"
            + (method.MethodKind == MethodKind.Conversion ? "~" + InSignature(method.ReturnType) : "");

    private static string InSignature(ITypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "");

    // A type in the same namespace, or in one around it, wins over a using.
    private static IEnumerable<string> TakenNames(INamedTypeSymbol type)
    {
        var taken = new SortedSet<string>(StringComparer.Ordinal);
        for (INamespaceOrTypeSymbol? around = type; around is not null;
            around = (INamespaceOrTypeSymbol?)around.ContainingType ?? around.ContainingNamespace)
        {
            foreach (var name in s_shortened)
            {
                // System itself is around types in System.Something.
                if (around is INamedTypeSymbol ? !around.GetMembers(name).IsEmpty
                    : around.GetTypeMembers(name).Any(found => found.ContainingNamespace.ToDisplayString() is var space
                        && space != "System" && !space.StartsWith("System.", StringComparison.Ordinal)))
                {
                    taken.Add(name);
                }
            }
        }

        return taken;
    }
}
