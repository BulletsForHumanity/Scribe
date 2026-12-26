using System.Collections.Generic;
using System.Linq;

namespace Scribe;

// The checked properties, the check methods and everything that creates an object.
internal sealed partial class ValueRenderer
{
    private const string List = "global::System.Collections.Generic.@List";
    private const string Issues = List + "<(string Member, string Message)>";
    private const string NotNullWhen = "global::System.Diagnostics.CodeAnalysis.@NotNullWhen";
    private const string MaybeNullWhen = "global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen";
    private const string ArgumentException = "global::System.@ArgumentException";

    private string CopyConstructor => $".ctor({FullName})";

    // The default of the struct is then empty text, so both are stored as null.
    private bool StoresEmptyAsNull => _check is { AllowsDefault: true, AllowsNull: false } && type.IsStruct && _value.IsText;

    /// <summary>The type of what a check method takes, which may be null even when the value can't be.</summary>
    internal static string InputOf(ValueMember value, ValueCheck check) => check.IsObject ? value.JsonType + "?" : value.Type;

    // The values were checked already, so they go past the checks in the properties.
    private string CreateUnchecked(string value) =>
        type.IsStruct ? $"default({Self}) with {{ {_checks!.Unchecked} = {value} }}"
        : _written.Contains(CopyConstructor)
            ? $"new {Self}({(_check is not null ? value : string.Join(", ", type.Values.Select((_, i) => $"{value}.Item{i + 1}")))})"
        : $"new {Self}(({Self}?)null) {{ {_checks!.Unchecked} = {value} }}";

    private IEnumerable<(string, string)> Checking(TypeCheck checks)
    {
        yield return ("", checks.Values.Count == 1 ? Property(checks, checks.Values[0]) : Properties(checks));
        if (!type.IsStruct)
        {
            yield return (CopyConstructor, $$"""
                {{(checks.IsSealed ? "private" : "protected")}} {{type.Name.Split('<')[0]}}({{Self}}? original)
                {
                    if (original is not null)
                    {
                        {{checks.Backing}} = original.{{checks.Backing}};
                    }
                }
                """);
        }

        for (var i = 0; i < checks.Values.Count; i++)
        {
            if (!checks.Values[i].IsReplaced)
            {
                yield return ("", CheckMethod(type.Values[i], checks.Values[i]));
            }
        }

        var plain = string.Join(", ", type.Values.Select(static value => value.JsonType.Replace("global::", "")));
        var parameters = string.Join(", ", type.Values.Select((value, i) => value.Type + " " + checks.Values[i].Parameter));
        var names = string.Join(", ", checks.Values.Select(static check => check.Parameter));
        var inputs = string.Concat(type.Values.Select((value, i) => "    " + Input(value, checks.Values[i]) + ",\n"));
        yield return ($"Create({plain})", $"""
            /// <summary>Creates it from {(checks.Values.Count == 1 ? "a value" : "its values")}.</summary>
            /// <exception cref="{ArgumentException}">{(checks.Values.Count == 1 ? "The value isn't" : "The values aren't")} valid.</exception>
            public static {Self} Create({parameters}) => new {Self}({names});
            """);
        yield return ($"TryCreate({plain}, {FullName})", $$"""
            /// <summary>Creates it if {{(checks.Values.Count == 1 ? "the value is" : "the values are")}} valid.</summary>
            public static bool TryCreate(
            {{inputs}}    [{{MaybeNullWhen}}(false)] out {{Self}} result)
            {
                {{Issues}}? issues = null;
                return TryCreate({{names}}, out result, ref issues);
            }
            """);
        yield return ("", checks.Values.Count == 1 ? TryCreateOne(checks, checks.Values[0], inputs) : TryCreateSeveral(checks, inputs, names));
        yield return ("", $$"""
            private static bool {{checks.Report}}(ref {{Issues}}? issues, string member, global::System.Collections.Generic.@IReadOnlyList<string> messages)
            {
                issues ??= new();
                foreach (var message in messages)
                {
                    issues.Add((member, message));
                }

                return false;
            }
            """);
        if (checks.Values.Count > 1)
        {
            yield return ("", $$"""
                private static string {{checks.Explain}}({{Issues}} issues)
                {
                    var text = "";
                    foreach (var (member, message) in issues)
                    {
                        text += (text.Length > 0 ? " " : "") + (member.Length > 0 ? member + ": " : "") + message;
                    }

                    return text;
                }
                """);
        }

        foreach (var check in checks.Values.Where(static check => check.Pattern is not null))
        {
            // Not a field of the type: a constant that the user declares there may be created before it.
            yield return ("", $$"""
                private static class {{check.PatternHolder}}
                {
                    public static readonly global::System.Text.RegularExpressions.@Regex Whole = new(
                        {{check.Pattern}},
                        global::System.Text.RegularExpressions.@RegexOptions.Compiled | global::System.Text.RegularExpressions.@RegexOptions.CultureInvariant);
                }
                """);
        }
    }

    private string Input(ValueMember value, ValueCheck check) =>
        (check.IsObject ? $"[{NotNullWhen}(true)] " : "") + InputOf(value, check) + " " + check.Parameter;

    private static string AttributesOf(ValueCheck check) => string.Concat(check.Attributes.Select(static attribute => $"[{attribute}]\n"));

    private string Property(TypeCheck checks, ValueCheck check)
    {
        var stored = StoresEmptyAsNull ? "string?" : _value.Type;
        return $$"""
            private {{(check.CanBeSet ? "" : "readonly ")}}{{stored}} {{checks.Backing}} = {{checks.Throwing}}({{_value.Name}});

            /// <summary>The value, which is checked whenever it is set.</summary>
            /// <exception cref="{{ArgumentException}}">The value isn't valid.</exception>
            {{AttributesOf(check)}}public {{_value.Type}} {{_value.Name}}
            {
                get => {{checks.Backing}}{{(StoresEmptyAsNull ? " ?? \"\"" : "")}};
                {{(check.CanBeSet ? "set" : "init")}} => {{checks.Backing}} = {{checks.Throwing}}(value);
            }

            private {{_value.Type}} {{checks.Unchecked}} { init => {{checks.Backing}} = {{(StoresEmptyAsNull ? "value.Length == 0 ? null : value" : "value")}}; }

            private static {{stored}} {{checks.Throwing}}({{InputOf(_value, check)}} input) =>
                {{check.MethodName}}(input, out var value, out var issues)
                    ? {{(StoresEmptyAsNull ? "value.Length == 0 ? null : value" : "value")}}
                    : throw new {{ArgumentException}}(string.Join(" ", issues), nameof({{_value.Name}}));
            """;
    }

    private string TupleOf => "(" + string.Join(", ", type.Values.Select(static value => value.Type)) + ")";

    private string Properties(TypeCheck checks)
    {
        // Several checks need all values, and 'with' sets one after the other.
        var access = checks.Invariants.Count > 0 ? "private " : "";
        var properties = type.Values.Select((value, i) =>
        {
            var check = checks.Values[i];
            return $$"""
                /// <summary>The value, which is checked whenever it is set.</summary>
                /// <exception cref="{{ArgumentException}}">The value isn't valid.</exception>
                {{AttributesOf(check)}}public {{value.Type}} {{value.Name}}
                {
                    get => {{checks.Backing}}.Item{{i + 1}};
                    {{access}}{{(check.CanBeSet ? "set" : "init")}} => {{checks.Backing}}.Item{{i + 1}} = {{check.MethodName}}(value, out var valid, out var issues)
                        ? valid
                        : throw new {{ArgumentException}}(string.Join(" ", issues), nameof({{value.Name}}));
                }
                """;
        });
        var names = string.Join(", ", type.Values.Select(static value => value.Name));
        var inputs = string.Join(", ", type.Values.Select((value, i) => InputOf(value, checks.Values[i]) + " " + checks.Values[i].Parameter));
        return $$"""
            private {{(checks.Values.Any(static check => check.CanBeSet) ? "" : "readonly ")}}{{TupleOf}} {{checks.Backing}} = {{checks.Throwing}}({{names}});

            {{string.Join("\n\n", properties)}}

            private {{TupleOf}} {{checks.Unchecked}} { init => {{checks.Backing}} = value; }

            private static {{TupleOf}} {{checks.Throwing}}({{inputs}})
            {
                {{Issues}}? issues = null;
                return {{checks.All}}({{string.Join(", ", checks.Values.Select(static check => check.Parameter))}}, out var values, ref issues)
                    ? values
                    : throw new {{ArgumentException}}({{checks.Explain}}(issues!));
            }
            """;
    }

    private string TryCreateOne(TypeCheck checks, ValueCheck check, string inputs) => $$"""
        // Adds what is wrong to the list. Other generated code calls it too.
        private static bool TryCreate(
        {{inputs}}    [{{MaybeNullWhen}}(false)] out {{Self}} result,
            ref {{Issues}}? issues)
        {
            if ({{check.MethodName}}({{check.Parameter}}, out var valid, out var found))
            {
                result = {{CreateUnchecked("valid")}};
                return true;
            }

            result = default;
            return {{checks.Report}}(ref issues, "", found);
        }
        """;

    private string TryCreateSeveral(TypeCheck checks, string inputs, string names)
    {
        var steps = string.Join("\n    ", type.Values.Select((value, i) =>
            $"isValid &= {checks.Values[i].MethodName}({checks.Values[i].Parameter}, out var valid{i}, out var found{i})"
            + $" || {checks.Report}(ref issues, \"{value.Name.TrimStart('@')}\", found{i});"));
        var valid = string.Join(", ", checks.Values.Select(static (check, i) => $"valid{i}{(check.IsObject ? "!" : "")}"));
        var invariants = checks.Invariants.Count == 0
            ? ""
            : $$"""

                    if (isValid)
                    {
                        var candidate = {{CreateUnchecked("values")}};
                        {{string.Join("\n        ", checks.Invariants.Select((name, i) =>
                            $"isValid &= candidate.{name}() is not {{ }} issue{i} || {checks.Report}(ref issues, \"\", new[] {{ issue{i} }});"))}}
                    }

                """;
        return $$"""
            // Adds what is wrong to the list. Other generated code calls it too.
            private static bool TryCreate(
            {{inputs}}    [{{MaybeNullWhen}}(false)] out {{Self}} result,
                ref {{Issues}}? issues)
            {
                if ({{checks.All}}({{names}}, out var values, ref issues))
                {
                    result = {{CreateUnchecked("values")}};
                    return true;
                }

                result = default;
                return false;
            }

            private static bool {{checks.All}}(
            {{inputs.Replace($"[{NotNullWhen}(true)] ", "")}}    out {{TupleOf}} values,
                ref {{Issues}}? issues)
            {
                var isValid = true;
                {{steps}}
                values = ({{valid}});
            {{invariants}}
                return isValid;
            }
            """;
    }

    private string CheckMethod(ValueMember value, ValueCheck check) => $$"""
        /// <summary>Cleans a value up and checks it, without an exception.</summary>
        /// <param name="input">The value to check.</param>
        /// <param name="value">The value as the type would hold it.</param>
        /// <param name="issues">Everything that is wrong, or <see langword="null"/>.</param>
        public static bool {{check.MethodName}}(
            {{InputOf(value, check)}} input,
            {{(check.IsObject ? $"[{NotNullWhen}(true)] " : "")}}out {{InputOf(value, check)}} value,
            [{{NotNullWhen}}(false)] out global::System.Collections.Generic.@IReadOnlyList<string>? issues)
        {
            value = default;
            issues = null;

            {{string.Join("\n\n", Steps(value, check)).Replace("\n", "\n    ")}}

            value = checking;
            return true;
        }
        """;

    // Each step reports all that it finds. The next one can rely on it.
    private IEnumerable<string> Steps(ValueMember value, ValueCheck check)
    {
        if (check.AllowsNull)
        {
            yield return """
                if (input is null)
                {
                    return true;
                }
                """;
        }
        else if (check.IsObject)
        {
            yield return Stop("input is null", value.IsText ? "Must not be empty." : "Must be set.");
        }

        yield return $"var checking = input{(check.Trims ? ".Trim()" : check.AllowsNull && !value.IsReference ? ".Value" : "")};";
        var missing = new List<string>();
        if (value.IsText)
        {
            if (!check.AllowsEmpty)
            {
                missing.Add(Stop("checking.Length == 0", "Must not be empty."));
            }

            if (!check.Trims && !check.AllowsWhiteSpace)
            {
                missing.Add(Stop("checking.Length > 0 && string.IsNullOrWhiteSpace(checking)", "Must not be only white space."));
            }
        }
        else if (!value.IsReference && !check.AllowsDefault)
        {
            missing.Add(Stop(
                $"global::System.Collections.Generic.@EqualityComparer<{check.UnderlyingType}>.Default.Equals(checking, default)", "Must be set."));
        }

        // Before the user's methods, which can then rely on it, and again after they changed the value.
        foreach (var step in missing)
        {
            yield return step;
        }

        if (check.Normalizers.Count > 0)
        {
            yield return string.Join("\n", check.Normalizers.Select(name => $"checking = {Self}.{name}(checking);"));
            foreach (var step in missing)
            {
                yield return step;
            }
        }

        var first = check.Conditions.Select(static found => AddIf(found.Condition, found.Message)).ToList();
        if (check.Characters is not null)
        {
            first.Add($$"""
                foreach (var c in checking)
                {
                    if (!({{check.Characters}}))
                    {
                        (found ??= new()).Add($"Must not contain '{c}'.");
                        break;
                    }
                }
                """);
        }

        if (check.Pattern is not null)
        {
            first.Add(AddIf($"!{check.PatternHolder}.Whole.IsMatch(checking)", "\"Has the wrong format.\""));
        }

        var rules = check.Rules.Select((rule, i) => AddIf($"{Self}.{rule}(checking) is {{ }} issue{i}", $"issue{i}")).ToList();
        if (type.HasIsValid)
        {
            rules.Add(AddIf($"!{Self}.IsValid(checking)", "\"Is not valid.\""));
        }

        if (first.Count + rules.Count > 0)
        {
            yield return $"{List}<string>? found = null;";
        }

        foreach (var step in new[] { first, rules }.Where(static step => step.Count > 0))
        {
            foreach (var condition in step)
            {
                yield return condition;
            }

            yield return """
                if (found is not null)
                {
                    issues = found;
                    return false;
                }
                """;
        }

        static string Stop(string condition, string message) => $$"""
            if ({{condition}})
            {
                issues = new[] { "{{message}}" };
                return false;
            }
            """;

        static string AddIf(string condition, string message) => $$"""
            if ({{condition}})
            {
                (found ??= new()).Add({{message}});
            }
            """;
    }

    // Reads each value by its name, in any order, and creates the object from all of them at once.
    private string JsonObject(TypeCheck checks)
    {
        const string options = "global::System.Text.Json.@JsonSerializerOptions options";
        var name = _checks!.Values.Select((check, i) =>
            $"var name{i} = {check.JsonName ?? $"options.PropertyNamingPolicy?.ConvertName(\"{type.Values[i].Name.TrimStart('@')}\") ?? \"{type.Values[i].Name.TrimStart('@')}\""};").ToArray();
        var declare = type.Values.Select((value, i) => $"{(value.Type.EndsWith("?", StringComparison.Ordinal) || !value.IsNullable ? value.Type : value.Type + "?")} value{i} = default;");
        var read = type.Values.Select((value, i) => $$"""
            {{(i == 0 ? "" : "else ")}}if (IsNamed(ref reader, name{{i}}, options))
                    {
                        reader.Read();
                        value{{i}} = {{(value.Json is { } method
                            ? $"reader.Get{method}()"
                            : $"global::System.Text.Json.@JsonSerializer.Deserialize(ref reader, {TypeInfoOf(value)})")}};
                    }
            """);
        var write = type.Values.Select((value, i) =>
        {
            var bare = $"value.{value.Name}";
            var one = $"writer.WritePropertyName(name{i});\n" + (value.Json switch
            {
                null => $"global::System.Text.Json.@JsonSerializer.Serialize(writer, {bare}, {TypeInfoOf(value)});",
                "Boolean" => $"writer.WriteBooleanValue({bare});",
                "String" or "Guid" or "DateTime" or "DateTimeOffset" => $"writer.WriteStringValue({bare});",
                _ => $"writer.WriteNumberValue({bare});",
            });
            return value.IsNullable
                ? $$"""
                    if ({{bare}} is not null || options.DefaultIgnoreCondition != global::System.Text.Json.Serialization.@JsonIgnoreCondition.WhenWritingNull)
                    {
                        {{one.Replace("\n", "\n    ")}}
                    }
                    """
                : one;
        });
        return $$"""
            /// <summary>Reads and writes an object, and checks the values when they are all there.</summary>
            public sealed class ValueJsonConverter : global::System.Text.Json.Serialization.@JsonConverter<{{Self}}>
            {
                /// <inheritdoc/>
                public override {{Other}} Read(
                    ref global::System.Text.Json.@Utf8JsonReader reader, global::System.@Type typeToConvert, {{options}})
                {
                    if (reader.TokenType != global::System.Text.Json.@JsonTokenType.StartObject)
                    {
                        throw new global::System.Text.Json.@JsonException("The value is not a valid {{Self}}. Must be an object.");
                    }

                    {{string.Join("\n        ", name)}}
                    {{string.Join("\n        ", declare)}}
                    while (reader.Read() && reader.TokenType != global::System.Text.Json.@JsonTokenType.EndObject)
                    {
                        {{string.Join("\n            ", read.Select(static found => found.Replace("\n", "\n    ")))}}
                        else
                        {
                            reader.Read();
                            reader.Skip();
                        }
                    }

                    {{Issues}}? issues = null;
                    return TryCreate({{string.Join(", ", type.Values.Select(static (_, i) => $"value{i}"))}}, out var result, ref issues)
                        ? result
                        : throw new global::System.Text.Json.@JsonException("The value is not a valid {{Self}}. " + {{checks.Explain}}(issues!));
                }

                /// <inheritdoc/>
                public override void Write(
                    global::System.Text.Json.@Utf8JsonWriter writer, {{Self}} value, {{options}})
                {
                    {{string.Join("\n        ", name)}}
                    writer.WriteStartObject();
                    {{string.Join("\n", write).Replace("\n", "\n        ")}}
                    writer.WriteEndObject();
                }

                private static bool IsNamed(ref global::System.Text.Json.@Utf8JsonReader reader, string name, {{options}}) =>
                    options.PropertyNameCaseInsensitive
                        ? string.Equals(reader.GetString(), name, global::System.@StringComparison.OrdinalIgnoreCase)
                        : reader.ValueTextEquals(name);
            }
            """;
    }

    private static string TypeInfoOf(ValueMember value) =>
        $"(global::System.Text.Json.Serialization.Metadata.@JsonTypeInfo<{value.JsonType}>)options.GetTypeInfo(typeof({value.JsonType}))";
}
