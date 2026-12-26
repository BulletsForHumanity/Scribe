using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>The checks of a type with one value, ready to be written.</summary>
// Attributes: the ones that the user put on the property, which C# drops when the property is generated.
// Conditions: what is wrong when the first is true, and the message, both as code. They read the variable 'checking'.
// Characters: a condition on the character 'c', or null.
// Normalizers, Rules: names of the user's methods.
// Backing, Unchecked, Throwing, PatternHolder: names of generated members that nothing in the type has yet.
internal sealed record ValueCheck(
    string MethodName,
    bool IsReplaced,
    bool CanBeSet,
    bool IsSealed,
    EquatableArray<string> Attributes,
    bool Trims,
    bool AllowsEmpty,
    bool AllowsWhiteSpace,
    bool AllowsDefault,
    EquatableArray<(string Condition, string Message)> Conditions,
    string? Characters,
    string? Pattern,
    EquatableArray<string> Normalizers,
    EquatableArray<string> Rules,
    string Backing,
    string Unchecked,
    string Throwing,
    string PatternHolder)
{
    private const string What = "checks";

    /// <summary>Reads the checks, or returns <see langword="null"/> and says why there can't be any.</summary>
    public static ValueCheck? From(
        INamedTypeSymbol type, ISymbol[] members, ValueMember member, ValueChecks names, List<ValueProblem> problems)
    {
        if (members.Length != 1)
        {
            Refuse("it needs exactly one value, but has " + members.Length);
            return null;
        }

        // Only the property of a record's parameter can be replaced, which 'new' and 'with' then go through.
        if (type.IsAbstract || members[0] is not IPropertySymbol property
            || property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not ParameterSyntax)
        {
            Refuse($"it has to be a record that isn't abstract and has its value in parentheses, like 'record {type.Name}({member.Type.Replace("global::", "")} {member.Name})'");
            return null;
        }

        var parameter = type.InstanceConstructors.SelectMany(static constructor => constructor.Parameters)
            .First(candidate => candidate.Name == property.Name
                && candidate.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax { Parent.Parent: TypeDeclarationSyntax });
        var conditions = new List<(string, string)>();
        var range = Find(names.Range);
        string? characters = null;
        string? pattern = null;

        if (range is not null)
        {
            ReadRange(range);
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
            Refuse($"'{method}' is always generated. Use a rule or a normalizing method to change what it does", written);
        }

        return new ValueCheck(
            method,
            written is not null,
            property.SetMethod is { IsInitOnly: false },
            type.IsSealed,
            EquatableArray.From(property.GetAttributes()
                .Where(static attribute => attribute.AttributeClass is { TypeKind: not TypeKind.Error })
                .Select(Code)),
            member.IsText && Find(names.DisableTrim) is null,
            Find(names.AllowEmpty) is not null,
            Find(names.AllowWhiteSpace) is not null,
            Find(names.AllowDefault) is not null || range is not null || property.Type.SpecialType == SpecialType.System_Boolean,
            EquatableArray.From(conditions),
            characters,
            pattern,
            EquatableArray.From(Methods(names.Normalize, "")),
            EquatableArray.From(Methods(names.Rule, "?")),
            Free("_" + char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1)),
            Free("Checked"),
            Free("CheckOrThrow"),
            Free("ValuePattern"));

        void Refuse(string reason, ISymbol? at = null) => problems.Add(new ValueProblem(
            What, reason, at is null ? null : LocationInfo.From(at.Locations.FirstOrDefault())));

        AttributeData? Find(string? name) => name is null
            ? null
            : AttributeSchema.Find(parameter, name) ?? AttributeSchema.Find(property, name) ?? AttributeSchema.Find(type, name);

        AttributeData? Text(string? name)
        {
            var found = Find(name);
            if (found is not null && !member.IsText)
            {
                Refuse($"[{MetadataName.ShortAttribute(name!)}] is only for text");
                return null;
            }

            return found;
        }

        string Free(string name)
        {
            while (type.MemberNames.Contains(name) || name == type.Name)
            {
                name += "1";
            }

            return name;
        }

        IEnumerable<string> Methods(string? name, string nullable)
        {
            if (name is null)
            {
                yield break;
            }

            foreach (var found in type.GetMembers().OfType<IMethodSymbol>().Where(found => AttributeSchema.Has(found, name)))
            {
                var normalizes = nullable.Length == 0;
                var bare = member.JsonType.Replace("global::", "");
                var camel = char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
                if (found is not { IsStatic: true, IsGenericMethod: false, Parameters.Length: 1 }
                    || found.Parameters[0].RefKind is not (RefKind.None or RefKind.In)
                    || !SymbolEqualityComparer.Default.Equals(found.Parameters[0].Type, property.Type)
                    || (normalizes ? !SymbolEqualityComparer.Default.Equals(found.ReturnType, property.Type)
                        : found.ReturnType.SpecialType != SpecialType.System_String))
                {
                    Refuse($"'{found.Name}' has to look like 'static {(normalizes ? bare : "string?")} {found.Name}({bare} {camel})'", found);
                }
                else if (!string.Equals(found.Parameters[0].Name, property.Name, StringComparison.OrdinalIgnoreCase))
                {
                    Refuse($"the parameter of '{found.Name}' names the value, so it has to be '{camel}', not '{found.Parameters[0].Name}'", found);
                }
                else
                {
                    yield return InCode(found.Name);
                }
            }
        }

        void ReadLength(AttributeData attribute)
        {
            var (min, max) = Bounds(attribute);
            var least = min is int from and > 0 ? from : (int?)null;
            var most = max is int to and < int.MaxValue ? to : (int?)null;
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

        void ReadRange(AttributeData attribute)
        {
            var (min, max) = Bounds(attribute);
            var number = property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0].SpecialType
                : property.Type.SpecialType;
            if (number is < SpecialType.System_SByte or > SpecialType.System_Double)
            {
                Refuse($"[{MetadataName.ShortAttribute(names.Range!)}] is only for numbers");
                return;
            }

            if ((min is not null && Literal(min, number) is null) || (max is not null && Literal(max, number) is null))
            {
                Refuse($"the range doesn't fit '{property.Type.ToDisplayString()}'");
                return;
            }

            // Written this way round, NaN is out of every range.
            var inside = string.Join(" && ", new[]
            {
                min is null ? null : $"checking >= {Literal(min, number)}",
                max is null ? null : $"checking <= {Literal(max, number)}",
            }.OfType<string>());
            if (inside.Length > 0)
            {
                conditions.Add(($"!({inside})", Quote(
                    max is null ? $"Must be at least {Number(min)}."
                    : min is null ? $"Must be at most {Number(max)}."
                    : $"Must be between {Number(min)} and {Number(max)}.")));
            }
        }

        (object? Min, object? Max) Bounds(AttributeData attribute)
        {
            var bounds = Arguments(attribute)
                .Where(static argument => argument.Value is not (null or string or bool or char)).ToArray();
            var min = bounds.FirstOrDefault(static argument => argument.Name.StartsWith("min", StringComparison.OrdinalIgnoreCase)).Value;
            var max = bounds.FirstOrDefault(static argument => argument.Name.StartsWith("max", StringComparison.OrdinalIgnoreCase)).Value;
            if (min is null && max is null)
            {
                Refuse($"[{MetadataName.ShortAttribute(MetadataName.Of(attribute.AttributeClass!))}] needs a number whose name starts with 'min' or 'max'");
            }

            return (min, max);
        }

        string? ReadPattern(AttributeData attribute)
        {
            if (Arguments(attribute).Select(static argument => argument.Value).OfType<string>().FirstOrDefault() is not { } text)
            {
                Refuse($"[{MetadataName.ShortAttribute(names.Pattern!)}] needs a regular expression");
                return null;
            }

            try
            {
                _ = new Regex(text);
            }
            catch (ArgumentException error)
            {
                Refuse($"the pattern isn't a regular expression: {error.Message}");
                return null;
            }

            return Quote($@"\A(?:{text})\z");
        }

        string? ReadCharacters(AttributeData attribute)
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
            if (others.Length > 0)
            {
                allowed.Add($"{Quote(others)}.IndexOf(c) >= 0");
            }

            if (allowed.Count == 0)
            {
                Refuse($"[{MetadataName.ShortAttribute(names.Characters!)}] allows no character");
                return null;
            }

            return string.Join(" || ", allowed);
        }
    }

    private static IEnumerable<(string Name, object? Value)> Arguments(AttributeData attribute) =>
        attribute.ConstructorArguments
            .Zip(attribute.AttributeConstructor!.Parameters, static (argument, parameter) => (parameter.Name, argument))
            .Concat(attribute.NamedArguments.Select(static argument => (argument.Key, argument.Value)))
            .Where(static argument => argument.Item2.Kind == TypedConstantKind.Primitive)
            .Select(static argument => (argument.Item1, argument.Item2.Value));

    private static string Code(AttributeData attribute) =>
        attribute.AttributeClass!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
        + "(" + string.Join(", ", attribute.ConstructorArguments.Select(static argument => argument.ToCSharpString())
            .Concat(attribute.NamedArguments.Select(static argument => argument.Key + " = " + argument.Value.ToCSharpString()))) + ")";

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
