using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>What the checks add to a type, ready to be written.</summary>
// Values: one for each of the type's values, in the same order.
// Invariants: names of the user's methods that check the whole object.
// Backing, Unchecked, ...: names of generated members that nothing in the type has yet.
internal sealed record TypeCheck(
    EquatableArray<ValueCheck> Values,
    EquatableArray<string> Invariants,
    bool IsSealed,
    string Backing,
    string Unchecked,
    string Throwing,
    string All,
    string Report,
    string Explain)
{
    /// <summary>Reads the checks, or returns <see langword="null"/> and says why there can't be any.</summary>
    public static TypeCheck? From(
        INamedTypeSymbol type, ISymbol[] members, ValueMember[] values, ValueChecks names, List<ValueProblem> problems)
    {
        // Only the property of a record's parameter can be replaced, which 'new' and 'with' then go through.
        if (type.IsAbstract || members.Any(static member => !IsPositional(member)))
        {
            var example = string.Join(", ", values.Select(static value => value.Type.Replace("global::", "") + " " + value.Name));
            problems.Add(new ValueProblem(ValueCheck.What,
                $"it has to be a record that isn't abstract and has {(members.Length == 1 ? "its value" : "all its values")} in parentheses, like 'record {type.Name}({example})'"));
            return null;
        }

        var properties = members.Cast<IPropertySymbol>().ToArray();
        var reader = new ValueCheckReader(type, properties, names, problems);
        if (properties.Length > 1)
        {
            reader.RefuseOnType();
        }

        return new TypeCheck(
            EquatableArray.From(properties.Select((property, i) => reader.Read(property, values[i]))),
            EquatableArray.From(reader.Invariants()),
            type.IsSealed,
            reader.Free(members.Length == 1 ? "_" + ValueCheckReader.Camel(members[0].Name) : "_values"),
            reader.Free("Checked"),
            reader.Free("CheckOrThrow"),
            reader.Free("CheckAll"),
            reader.Free("Report"),
            reader.Free("Explain"));

        static bool IsPositional(ISymbol member) =>
            member is IPropertySymbol property
            && property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax;
    }
}

/// <summary>The checks of one value, ready to be written.</summary>
// Parameter: the name that methods with one parameter for each value use.
// UnderlyingType: the type without the ? of a nullable struct or class.
// IsObject: null is possible, but refused.
// AllowsNull: null is fine and isn't checked further.
// IsRequiredInJson: the default is fine, but only when somebody sent it.
// JsonDefault: what the user wrote as the parameter's default, as code, or null when that is the default of the type
// anyway. It is the value when JSON has none.
// Attributes: the ones that the user put on the property, which C# drops when the property is generated.
// Conditions: what is wrong when the first is true, and the message as code. They read the variable 'checking'.
// JsonIgnore: the number of the JsonIgnoreCondition that the user put on the property, or null.
// Characters: a condition on the character 'c', or null.
// Normalizers, Rules: names of the user's methods.
// Format: the default format as code, or null.
// Order: where the value comes when objects are compared, or null.
internal sealed record ValueCheck(
    string MethodName,
    bool IsReplaced,
    bool CanBeSet,
    string Parameter,
    string UnderlyingType,
    bool IsObject,
    bool AllowsNull,
    EquatableArray<string> Attributes,
    string? JsonName,
    int? JsonIgnore,
    bool Trims,
    bool AllowsEmpty,
    bool AllowsWhiteSpace,
    bool AllowsDefault,
    bool IsRequiredInJson,
    string? JsonDefault,
    EquatableArray<(string Condition, string Message)> Conditions,
    (string Single, string Pair)? Characters,
    string? Pattern,
    string PatternHolder,
    EquatableArray<string> Normalizers,
    EquatableArray<string> Rules,
    string? Format,
    int? Order,
    bool IsDescending)
{
    /// <summary>The feature that messages name.</summary>
    public const string What = "checks";
}

/// <summary>Reads the user's attributes and marked methods.</summary>
internal sealed class ValueCheckReader(
    INamedTypeSymbol type, IPropertySymbol[] properties, ValueChecks names, List<ValueProblem> problems)
{
    private readonly ILookup<string, string> _normalizers = Methods(type, properties, names.Normalize, normalizes: true, problems);
    private readonly ILookup<string, string> _rules = Methods(type, properties, names.Rule, normalizes: false, problems);

    // One for each value, all different, and not the names of the other parameters in the same methods.
    private readonly string[] _parameters = Parameters(properties);

    private static string[] Parameters(IPropertySymbol[] properties)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal) { "result", "issues" };
        return [.. properties.Select(property =>
        {
            var name = Camel(property.Name);
            while (!taken.Add(name))
            {
                name += "1";
            }

            return name;
        })];
    }

    /// <summary><paramref name="name"/> as a parameter or variable.</summary>
    public static string Camel(string name) => char.ToLowerInvariant(name[0]) + name.Substring(1);

    /// <summary>A name that nothing in the type has.</summary>
    public string Free(string name)
    {
        while (type.MemberNames.Contains(name) || name == type.Name)
        {
            name += "1";
        }

        return name;
    }

    /// <summary>With several values, nobody could tell which one an attribute on the type is for.</summary>
    public void RefuseOnType()
    {
        foreach (var name in new[]
        {
            names.Length, names.Range, names.Min, names.Max, names.Pattern, names.Characters, names.DisableTrim, names.AllowEmpty, names.AllowWhiteSpace, names.Format,
            names.Order,
        })
        {
            if (name is not null && AttributeSchema.Has(type, name))
            {
                Refuse(problems, $"[{MetadataName.ShortAttribute(name)}] is for one value, so it has to be on a parameter");
            }
        }
    }

    /// <summary>The methods that check the whole object.</summary>
    public IEnumerable<string> Invariants()
    {
        if (names.Invariant is not { } name)
        {
            yield break;
        }

        foreach (var found in type.GetMembers().OfType<IMethodSymbol>().Where(found => AttributeSchema.Has(found, name)))
        {
            if (properties.Length == 1)
            {
                Refuse(problems, $"'{found.Name}' checks the whole object, which has only one value. Use a rule for that value", found);
            }
            else if (found is not { IsStatic: false, IsGenericMethod: false, Parameters.IsEmpty: true, ReturnType.SpecialType: SpecialType.System_String })
            {
                Refuse(problems, $"'{found.Name}' has to look like 'string? {found.Name}()'", found);
            }
            else if (!type.IsSealed && !found.IsSealed && (found.IsVirtual || found.IsOverride))
            {
                // The values are checked before a derived record has set its own, so its version could only see half of them.
                Refuse(problems, $"'{found.Name}' can't be virtual, because the version of a derived record would never run", found);
            }
            else if (CopyConstructor() is { } copy)
            {
                // Without the generated one, an object can't be created before it is checked.
                Refuse(problems, $"a type with '{found.Name}' can't have its own copy constructor", copy);
            }
            else
            {
                yield return InCode(found.Name);
            }
        }

        IMethodSymbol? CopyConstructor() => type.IsValueType ? null : type.InstanceConstructors.FirstOrDefault(constructor =>
            !constructor.IsImplicitlyDeclared
            && constructor.Parameters.Length == 1
            && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type));
    }

    public ValueCheck Read(IPropertySymbol property, ValueMember member)
    {
        var parameter = type.InstanceConstructors.SelectMany(static constructor => constructor.Parameters)
            .First(candidate => candidate.Name == property.Name
                && candidate.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax { Parent.Parent: TypeDeclarationSyntax });
        var underlying = Underlying(property.Type);
        var isNullableStruct = !SymbolEqualityComparer.Default.Equals(underlying, property.Type);
        var allowsNull = isNullableStruct || (property.Type.IsReferenceType && property.NullableAnnotation == NullableAnnotation.Annotated);
        var allowsDefault = Find(names.AllowDefault) is not null;
        var conditions = new List<(string, string)>();
        var limits = Limits.From(Find, names, reason => Refuse(problems, reason));
        (string, string)? characters = null;
        string? pattern = null;

        if (limits is { } range)
        {
            ReadRange(range);
        }

        if (names.RefuseUnknownEnums && underlying is INamedTypeSymbol { TypeKind: TypeKind.Enum } known)
        {
            ReadEnum(known);
        }

        if (Text(names.Length) is { } length)
        {
            ReadLength(length);
        }

        if (Text(names.Characters) is { } allowed)
        {
            characters = ReadCharacters(allowed);
        }

        if (Text(names.Pattern) is { } matched)
        {
            pattern = ReadPattern(matched);
        }

        var method = "Check" + property.Name;
        var written = type.GetMembers(method).OfType<IMethodSymbol>().FirstOrDefault(static found => found.Parameters.Length == 3);
        if (written is not null)
        {
            ValueCheckReader.Refuse(problems, $"'{method}' is always generated. Use a rule or a normalizing method to change what it does", written);
        }

        var copied = property.GetAttributes().ToLookup(static attribute =>
            attribute.AttributeClass is { TypeKind: not TypeKind.Error } && Finished(attribute) is not null);
        foreach (var attribute in copied[false])
        {
            // The compiler doesn't: it no longer looks at them when the property is generated.
            problems.Add(new ValueProblem(
                ValueCheck.What, $"[{attribute.ApplicationSyntaxReference?.GetSyntax()}] on '{property.Name}' can't be read here",
                attribute.ApplicationSyntaxReference is { } place ? LocationInfo.From(Location.Create(place.SyntaxTree, place.Span)) : null));
        }

        var order = Find(names.Order);
        return new ValueCheck(
            method,
            written is not null,
            property.SetMethod is { IsInitOnly: false },
            InCode(_parameters[Array.IndexOf(properties, property)]),
            isNullableStruct ? member.Type.TrimEnd('?') : member.JsonType,
            property.Type.IsReferenceType && !allowsNull,
            allowsNull,
            EquatableArray.From(copied[true].Select(Code)),
            Finished(property.GetAttributes().FirstOrDefault(static attribute =>
                attribute.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute"))
                ?.ConstructorArguments.FirstOrDefault().Value is string json ? Quote(json) : null,
            JsonIgnoreOf(property),
            member.IsText && Find(names.DisableTrim) is null,
            Find(names.AllowEmpty) is not null || (member.IsText && allowsDefault),
            Find(names.AllowWhiteSpace) is not null,
            allowsDefault || isNullableStruct || limits is not null || HasMeaningfulDefault(underlying, names),
            names.RefuseMissingJson && !allowsNull && !allowsDefault && !underlying.IsReferenceType && !AllowsItsDefault(underlying, names)
                && !parameter.HasExplicitDefaultValue && (limits is not null || HasMeaningfulDefault(underlying, names)),
            parameter.HasExplicitDefaultValue && parameter.ExplicitDefaultValue is { } preset
                && (isNullableStruct || preset is string || !preset.Equals(Convert.ChangeType(0, preset.GetType(), CultureInfo.InvariantCulture)))
                ? Code(preset, underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)) : null,
            EquatableArray.From(conditions),
            characters,
            pattern,
            Free(property.Name + "Pattern"),
            EquatableArray.From(_normalizers[property.Name]),
            EquatableArray.From(_rules[property.Name]),
            Find(names.Format) is { } format && Arguments(format).Select(static argument => argument.Value).OfType<string>().FirstOrDefault() is { } text
                ? Quote(text) : null,
            order is null ? null
                : Arguments(order).FirstOrDefault(static argument => argument.Value is int).Value as int? ?? 0,
            order is not null && Arguments(order).Any(static argument =>
                argument.Value is true && string.Equals(argument.Name, "descending", StringComparison.OrdinalIgnoreCase)));

        void Refuse(List<ValueProblem> problems, string reason) => ValueCheckReader.Refuse(problems, reason, properties.Length == 1 ? null : parameter);

        AttributeData? Find(string? name)
        {
            if (name is null)
            {
                return null;
            }

            if ((AttributeSchema.Find(parameter, name) ?? AttributeSchema.Find(property, name)) is { } own)
            {
                return Finished(own);
            }

            // With several values, only the default of the type can be meant.
            return properties.Length == 1 ? Finished(AttributeSchema.Find(type, name)) : null;
        }

        AttributeData? Text(string? name)
        {
            var found = Find(name);
            if (found is not null && !member.IsText)
            {
                Refuse(problems, $"[{MetadataName.ShortAttribute(name!)}] is only for text");
                return null;
            }

            return found;
        }

        void ReadLength(AttributeData attribute)
        {
            var (min, max) = (Limit.Of(attribute, "min"), Limit.Of(attribute, "max"));
            if (min is null && max is null)
            {
                Refuse(problems, Limits.Missing(attribute));
            }

            var least = min?.Number is int from and > 0 ? from : (int?)null;
            var most = max?.Number is int to and < int.MaxValue ? to : (int?)null;
            if (least > most)
            {
                Refuse(problems, "the length allows no text");
                return;
            }

            if (least is not null && least == most)
            {
                conditions.Add(($"checking.Length != {Number(least)}", Quote($"Must have {Characters(least)}.")));
                return;
            }

            if (least is not null)
            {
                conditions.Add(($"checking.Length < {Number(least)}", Quote($"Must have at least {Characters(least)}.")));
            }

            if (most is not null)
            {
                conditions.Add(($"checking.Length > {Number(most)}", Quote($"Must have at most {Characters(most)}.")));
            }

            static string Characters(int? count) => Number(count) + (count == 1 ? " character" : " characters");
        }

        void ReadRange(Limits range)
        {
            var (min, max) = (range.Min?.Number, range.Max?.Number);
            var (overMin, underMax) = (range.Min?.IsExclusive == true, range.Max?.IsExclusive == true);
            var number = underlying.SpecialType;
            if (number is < SpecialType.System_SByte or > SpecialType.System_Double)
            {
                foreach (var name in new[] { names.Range, names.Min, names.Max }.Where(name => Find(name) is not null))
                {
                    Refuse(problems, $"[{MetadataName.ShortAttribute(name!)}] is only for numbers");
                }

                return;
            }

            var (lowest, highest) = LimitsOf(number);
            if ((min is not null && highest is not null && Compare(min, highest) > 0)
                || (max is not null && lowest is not null && Compare(max, lowest) < 0))
            {
                Refuse(problems, "the range allows no number");
                return;
            }

            // Every number of the type passes such a limit, and the compiler warns about comparing with it.
            var checksMin = min is not null && (lowest is null || Compare(min, lowest) >= 0);
            var checksMax = max is not null && (highest is null || Compare(max, highest) <= 0);
            if ((checksMin && Literal(min!, number) is null) || (checksMax && Literal(max!, number) is null))
            {
                Refuse(problems, $"the range doesn't fit '{property.Type.ToDisplayString()}'");
                return;
            }

            if (min is not null && max is not null
                && Compare(min, max) is var order && (order > 0 || (order == 0 && (overMin || underMax))))
            {
                Refuse(problems, "the range allows no number");
                return;
            }

            // Written this way round, NaN is out of every range.
            var inside = string.Join(" && ", new[]
            {
                checksMin ? $"checking >{(overMin ? "" : "=")} {Literal(min!, number)}" : null,
                checksMax ? $"checking <{(underMax ? "" : "=")} {Literal(max!, number)}" : null,
            }.OfType<string>());
            if (inside.Length > 0)
            {
                var least = min is null ? null : (overMin ? "more than " : "at least ") + Number(min);
                var most = max is null ? null : (underMax ? "less than " : "at most ") + Number(max);
                conditions.Add(($"!({inside})", Quote(
                    least is not null && most is not null && !overMin && !underMax
                        ? $"Must be between {Number(min)} and {Number(max)}."
                        : $"Must be {string.Join(" and ", new[] { least, most }.OfType<string>())}.")));
            }
        }

        // Not with Enum.IsDefined, which uses reflection. An enum without members only gives a number a type.
        void ReadEnum(INamedTypeSymbol known)
        {
            var name = known.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var fields = known.GetMembers().OfType<IFieldSymbol>().Where(static field => field.HasConstantValue)
                .GroupBy(static field => field.ConstantValue).Select(static same => same.First()).ToArray();
            if (fields.Length == 0)
            {
                return;
            }

            var members = fields.Select(InCode).ToList();
            var isFlags = known.GetAttributes().Any(static attribute => attribute.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");
            if (!isFlags && (allowsDefault || AllowsItsDefault(known, names)) && !HasZero(known))
            {
                members.Add($"default({name})");
            }

            conditions.Add((
                isFlags ? $"(checking & ~({string.Join(" | ", members)})) != 0" : $"checking is not ({string.Join(" or ", members)})",
                Quote($"Must be a known {known.Name}.")));

            // The compiler warns about using a member that is obsolete or experimental, but not about its number.
            string InCode(IFieldSymbol field) =>
                field.GetAttributes().Any(static attribute => attribute.AttributeClass?.Name is "ObsoleteAttribute" or "ExperimentalAttribute")
                    ? $"({name})({Number(field.ConstantValue)})"
                    : $"{name}.{ValueCheckReader.InCode(field.Name)}";
        }

        string? ReadPattern(AttributeData attribute)
        {
            if (Arguments(attribute).Select(static argument => argument.Value).OfType<string>().FirstOrDefault() is not { } text)
            {
                Refuse(problems, $"[{MetadataName.ShortAttribute(names.Pattern!)}] needs a regular expression");
                return null;
            }

            try
            {
                _ = new Regex(text);
            }
            catch (ArgumentException error)
            {
                Refuse(problems, $"the pattern isn't a regular expression: {error.Message}");
                return null;
            }

            var whole = $@"\A(?:{text})\z";
            try
            {
                _ = new Regex(whole);
            }
            catch (ArgumentException)
            {
                // The pattern ends in a comment, which goes on until the end of the line.
                whole = $"\\A(?:{text}\n)\\z";
            }

            return Quote(whole);
        }

        (string Single, string Pair)? ReadCharacters(AttributeData attribute)
        {
            var arguments = Arguments(attribute).ToArray();
            var allowed = new List<string>();
            foreach (var (name, condition) in new[]
            {
                ("lower", "c is >= 'a' and <= 'z'"), ("upper", "c is >= 'A' and <= 'Z'"), ("digits", "c is >= '0' and <= '9'"),
            })
            {
                if (arguments.Any(argument => argument.Value is true && string.Equals(argument.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    allowed.Add(condition);
                }
            }

            var others = string.Concat(arguments.Select(static argument => argument.Value).OfType<string>());
            var pairs = "";
            for (var i = 0; i < others.Length - 1; i++)
            {
                if (char.IsSurrogatePair(others, i))
                {
                    pairs += others.Substring(i, 2);
                    others = others.Remove(i--, 2);
                }
            }

            if (others.Length > 0)
            {
                allowed.Add($"{Quote(others)}.IndexOf(c) >= 0");
            }

            if (allowed.Count == 0 && pairs.Length == 0)
            {
                Refuse(problems, $"[{MetadataName.ShortAttribute(names.Characters!)}] allows no character");
                return null;
            }

            return (
                allowed.Count == 0 ? "true" : $"!({string.Join(" || ", allowed)})",
                pairs.Length == 0 ? "true" : $"{Quote(pairs)}.IndexOf(checking.Substring(i, 2), global::System.@StringComparison.Ordinal) < 0");
        }
    }

    // False is an answer, and so are an enum's member for 0 and January 1st. A type that allows its default says so itself.
    private static bool HasMeaningfulDefault(ITypeSymbol value, ValueChecks names) =>
        value.SpecialType == SpecialType.System_Boolean
        || (value.TypeKind == TypeKind.Enum && HasZero(value))
        || value is INamedTypeSymbol { Name: "AnnualDate" } annual && MetadataName.Of(annual) == "NodaTime.AnnualDate"
        || AllowsItsDefault(value, names);

    private static bool HasZero(ITypeSymbol type) => type.GetMembers().OfType<IFieldSymbol>()
        .Any(static field => field.HasConstantValue && Convert.ToDecimal(field.ConstantValue, CultureInfo.InvariantCulture) == 0);

    private static bool AllowsItsDefault(ITypeSymbol value, ValueChecks names) =>
        names.AllowDefault is { } name && AttributeSchema.Has(value, name);

    /// <summary>Whether the default of a struct with this one value would pass, apart from the user's rules.</summary>
    internal static bool AcceptsDefault(INamedTypeSymbol type, IParameterSymbol value, ValueChecks names)
    {
        AttributeData? Find(string? name) => name is null ? null : AttributeSchema.Find(value, name) ?? AttributeSchema.Find(type, name);
        if (Find(names.AllowDefault) is not null
            || value.NullableAnnotation == NullableAnnotation.Annotated
            || HasMeaningfulDefault(value.Type, names))
        {
            return true;
        }

        return Limits.From(Find, names, static _ => { }) is { } limits
            && (limits.Min ?? limits.Max) is not null
            && (limits.Min is not { } min || Compare(0, min.Number) is var over && (over > 0 || (over == 0 && !min.IsExclusive)))
            && (limits.Max is not { } max || Compare(0, max.Number) is var under && (under < 0 || (under == 0 && !max.IsExclusive)));
    }

    /// <summary>The condition of <c>[JsonIgnore]</c>, or <see langword="null"/> when there is no such attribute.</summary>
    private static int? JsonIgnoreOf(IPropertySymbol property)
    {
        const int always = 1;
        return property.GetAttributes().FirstOrDefault(static attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute") is { } ignore
            ? ignore.NamedArguments.FirstOrDefault(static argument => argument.Key == "Condition").Value.Value as int? ?? always
            : null;
    }

    // The smallest and the largest number of a type for whole numbers.
    private static (object? Lowest, object? Highest) LimitsOf(SpecialType number) => number switch
    {
        SpecialType.System_SByte => (sbyte.MinValue, sbyte.MaxValue),
        SpecialType.System_Byte => (byte.MinValue, byte.MaxValue),
        SpecialType.System_Int16 => (short.MinValue, short.MaxValue),
        SpecialType.System_UInt16 => (ushort.MinValue, ushort.MaxValue),
        SpecialType.System_Int32 => (int.MinValue, int.MaxValue),
        SpecialType.System_UInt32 => (uint.MinValue, uint.MaxValue),
        SpecialType.System_Int64 => (long.MinValue, long.MaxValue),
        SpecialType.System_UInt64 => (ulong.MinValue, ulong.MaxValue),
        _ => (null, null),
    };

    // As decimals where possible, because a double can't tell large whole numbers apart.
    private static int Compare(object left, object right)
    {
        try
        {
            return Convert.ToDecimal(left, CultureInfo.InvariantCulture).CompareTo(Convert.ToDecimal(right, CultureInfo.InvariantCulture));
        }
        catch (OverflowException)
        {
            return Convert.ToDouble(left, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(right, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>The smallest or the largest number.</summary>
    private readonly record struct Limit(object Number, bool IsExclusive)
    {
        /// <summary>
        ///     Reads the first number whose name starts with <paramref name="side"/>. Its own name can say that it is
        ///     left out, as in <c>maxExclusive</c>, or an option can, as in <c>MaximumIsExclusive = true</c>. Such a
        ///     name can have the side anywhere, as in <c>ExclusiveMaximum</c>.
        /// </summary>
        public static Limit? Of(AttributeData attribute, string side)
        {
            var arguments = Arguments(attribute).Where(argument =>
                argument.Name.StartsWith(side, StringComparison.OrdinalIgnoreCase)
                || (SaysExclusive(argument.Name) && Has(argument.Name, side))).ToArray();
            var number = arguments.FirstOrDefault(static argument => argument.Value is not (null or string or bool or char));
            return number.Value is null ? null : new Limit(number.Value, arguments.Any(argument =>
                SaysExclusive(argument.Name) && (argument.Value is true || argument.Name == number.Name)));
        }

        /// <summary>An option such as <c>Exclusive = true</c>, which could be about either limit.</summary>
        public static string? Unclear(AttributeData attribute) => Arguments(attribute).FirstOrDefault(static argument =>
            argument.Value is true && SaysExclusive(argument.Name) && !Has(argument.Name, "min") && !Has(argument.Name, "max")).Name;

        private static bool SaysExclusive(string name) => Has(name, "exclusive");

        private static bool Has(string name, string part) => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>What the attributes for a range, a minimum and a maximum say together.</summary>
    private readonly record struct Limits(Limit? Min, Limit? Max)
    {
        /// <summary>Reads them, or returns <see langword="null"/> when there is no such attribute.</summary>
        public static Limits? From(Func<string?, AttributeData?> find, ValueChecks names, Action<string> refuse)
        {
            var range = find(names.Range);
            var (smallest, largest) = (find(names.Min), find(names.Max));
            if (range is null && smallest is null && largest is null)
            {
                return null;
            }

            var min = range is null ? null : Limit.Of(range, "min");
            var max = range is null ? null : Limit.Of(range, "max");
            if (range is not null && min is null && max is null)
            {
                refuse(Missing(range));
            }

            if (range is not null && Limit.Unclear(range) is { } option)
            {
                refuse($"'{option}' of [{NameOf(range)}] needs 'min' or 'max' in its name, to say which number it leaves out");
            }

            return new Limits(Add(min, smallest, "smallest"), Add(max, largest, "largest"));

            Limit? Add(Limit? limit, AttributeData? attribute, string which)
            {
                if (attribute is null)
                {
                    return limit;
                }

                var own = Limit.Of(attribute, "");
                if (own is null)
                {
                    refuse($"[{NameOf(attribute)}] needs a number");
                }
                else if (limit is not null)
                {
                    refuse($"[{NameOf(range!)}] and [{NameOf(attribute)}] both give the {which} number");
                }

                return limit ?? own;
            }
        }

        public static string Missing(AttributeData attribute) =>
            $"[{NameOf(attribute)}] needs a number whose name starts with 'min' or 'max'";

        private static string NameOf(AttributeData attribute) => MetadataName.ShortAttribute(MetadataName.Of(attribute.AttributeClass!));
    }

    private static ITypeSymbol Underlying(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    private static void Refuse(List<ValueProblem> problems, string reason, ISymbol? at = null) => problems.Add(new ValueProblem(
        ValueCheck.What, reason, at is null ? null : LocationInfo.From(at.Locations.FirstOrDefault())));

    // The marked methods by the name of the value that they are for.
    private static ILookup<string, string> Methods(
        INamedTypeSymbol type, IPropertySymbol[] properties, string? name, bool normalizes, List<ValueProblem> problems)
    {
        var methods = new List<(string Value, string Method)>();
        foreach (var found in type.GetMembers().OfType<IMethodSymbol>())
        {
            if (name is null || Finished(AttributeSchema.Find(found, name)) is not { } attribute)
            {
                continue;
            }

            var named = Arguments(attribute).Select(static argument => argument.Value).OfType<string>().FirstOrDefault();
            var meant = named ?? found.Parameters.FirstOrDefault()?.Name;
            var property = properties.FirstOrDefault(candidate => string.Equals(candidate.Name, meant, StringComparison.OrdinalIgnoreCase));
            var example = property ?? properties[0];
            var value = Underlying(example.Type);
            if (found is not { IsStatic: true, IsGenericMethod: false, Parameters.Length: 1 }
                || found.Parameters[0].RefKind is not (RefKind.None or RefKind.In)
                || (property is not null && !SymbolEqualityComparer.Default.Equals(found.Parameters[0].Type, value))
                || (normalizes ? !SymbolEqualityComparer.Default.Equals(found.ReturnType, found.Parameters[0].Type)
                    : found.ReturnType.SpecialType != SpecialType.System_String))
            {
                var bare = value.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
                Refuse(problems, $"'{found.Name}' has to look like 'static {(normalizes ? bare : "string?")} {found.Name}({bare} {Camel(example.Name)})'", found);
            }
            else if (property is null)
            {
                var possible = string.Join(" or ", properties.Select(static candidate => $"'{Camel(candidate.Name)}'"));
                Refuse(problems, named is null
                    ? $"the parameter of '{found.Name}' names the value, so it has to be {possible}, not '{meant}'"
                    : $"'{found.Name}' is for '{named}', which isn't a value of the type", found);
            }
            else
            {
                methods.Add((property.Name, InCode(found.Name)));
            }
        }

        return methods.ToLookup(static method => method.Value, static method => method.Method, StringComparer.Ordinal);
    }

    // While someone types, an attribute can lack arguments or have wrong ones.
    private static AttributeData? Finished(AttributeData? attribute)
    {
        return attribute is { AttributeConstructor: not null }
            && attribute.ConstructorArguments.Concat(attribute.NamedArguments.Select(static argument => argument.Value)).All(IsKnown)
            ? attribute
            : null;

        static bool IsKnown(TypedConstant constant) => constant.Kind switch
        {
            TypedConstantKind.Error => false,
            TypedConstantKind.Array => constant.IsNull || constant.Values.All(IsKnown),
            TypedConstantKind.Type => constant.Value is not IErrorTypeSymbol,
            _ => true,
        };
    }

    private static IEnumerable<(string Name, object? Value)> Arguments(AttributeData attribute) =>
        attribute.ConstructorArguments
            .Zip(attribute.AttributeConstructor!.Parameters, static (argument, parameter) => (parameter.Name, argument))
            .Concat(attribute.NamedArguments.Select(static argument => (argument.Key, argument.Value)))
            .Where(static argument => argument.Item2.Kind == TypedConstantKind.Primitive)
            .Select(static argument => (argument.Item1, argument.Item2.Value));

    private static string Code(AttributeData attribute) =>
        attribute.AttributeClass!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
        + "(" + string.Join(", ", attribute.ConstructorArguments.Select(Code)
            .Concat(attribute.NamedArguments.Select(static argument => argument.Key + " = " + Code(argument.Value)))) + ")";

    // With its exact type, because the parameter may be an object.
    private static string Code(TypedConstant constant)
    {
        var type = constant.Type!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (constant.IsNull)
        {
            return $"({type})null!";
        }

        return constant.Kind switch
        {
            TypedConstantKind.Array => $"new {type} {{ {string.Join(", ", constant.Values.Select(Code))} }}",
            TypedConstantKind.Type => $"typeof({((ITypeSymbol)constant.Value!).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})",
            _ => Code(constant.Value!, type),
        };
    }

    // The type is an enum's, when the number is one of its members.
    private static string Code(object value, string type)
    {
        return value switch
        {
            string or char or bool => SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false)!,
            double real when double.IsNaN(real) || double.IsInfinity(real) => "double." + NameOf(real),
            float real when float.IsNaN(real) || float.IsInfinity(real) => "float." + NameOf(real),
            double real => Number(real) + "d",
            float real => Number(real) + "f",
            decimal real => Number(real) + "m",
            int number when type == "int" => Number(number),
            _ => $"({type})({Number(value)})",
        };

        static string NameOf(double real) => double.IsNaN(real) ? "NaN" : real > 0 ? "PositiveInfinity" : "NegativeInfinity";
    }

    // A literal that can be compared with the number, or null when it can't.
    private static string? Literal(object bound, SpecialType number)
    {
        if (number == SpecialType.System_Decimal)
        {
            try
            {
                return Number(Convert.ToDecimal(bound, CultureInfo.InvariantCulture)) + "m";
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        return bound switch
        {
            double real when double.IsNaN(real) => null,
            double real when double.IsInfinity(real) => real > 0 ? "double.PositiveInfinity" : "double.NegativeInfinity",
            // As a double, the float 0.1f is more than 0.1.
            double or float when number == SpecialType.System_Single =>
                float.IsInfinity(Convert.ToSingle(bound, CultureInfo.InvariantCulture)) ? Number(bound) + "d"
                : Number(Convert.ToSingle(bound, CultureInfo.InvariantCulture)) + "f",
            double or float => Number(bound) + "d",
            // A ulong can't be compared with a negative number.
            _ when number == SpecialType.System_UInt64 && Convert.ToDecimal(bound, CultureInfo.InvariantCulture) < 0 => null,
            ulong when number is not (SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double) => null,
            long.MinValue => "long.MinValue",
            _ => Number(bound) + (bound is ulong ? "UL" : "L"),
        };
    }

    private static string Number(object? number) => number switch
    {
        double real => real.ToString("R", CultureInfo.InvariantCulture),
        float real => real.ToString("R", CultureInfo.InvariantCulture),
        _ => Convert.ToString(number, CultureInfo.InvariantCulture)!,
    };

    private static string Quote(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    private static string InCode(string name) => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
}
