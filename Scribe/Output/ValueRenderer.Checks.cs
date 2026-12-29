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

    // A project for .NET Standard 2.0 may not have the attributes.
    private string NotNull(string when) => type.HasNullAttributes ? $"[{NotNullWhen}({when})] " : "";

    // A variable where the values are parameters, which may already have its name.
    private string Local(string name)
    {
        while (_checks!.Values.Any(check => check.Parameter.TrimStart('@') == name))
        {
            name += "_";
        }

        return name;
    }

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

    private void WriteChecking(TypeCheck checks)
    {
        if (checks.Values.Count == 1)
        {
            WriteProperty(checks, checks.Values[0]);
        }
        else
        {
            WriteProperties(checks);
        }

        if (!type.IsStruct && IsMissing(CopyConstructor))
        {
            using (Member($"{(checks.IsSealed ? "private" : "protected")} {type.Name.Split('<')[0]}({Self}? original)"))
            {
                quill.Line($"{checks.Backing} = original is null ? default! : original.{checks.Backing};");
            }
        }

        for (var i = 0; i < checks.Values.Count; i++)
        {
            if (!checks.Values[i].IsReplaced)
            {
                WriteCheckMethod(type.Values[i], checks.Values[i]);
            }
        }

        WriteCreate(checks);
        using (Member($"private static bool {checks.Report}(ref {Issues}? issues, string member, global::System.Collections.Generic.@IReadOnlyList<string> messages)"))
        {
            quill.Lines("""
                issues ??= new();
                foreach (var message in messages)
                {
                    issues.Add((member, message));
                }

                return false;
                """);
        }

        if (checks.Values.Count > 1)
        {
            using (Member($"private static string {checks.Explain}({Issues} issues)"))
            {
                quill.Lines("""
                    var text = "";
                    foreach (var (member, message) in issues)
                    {
                        text += (text.Length > 0 ? " " : "") + (member.Length > 0 ? member + ": " : "") + message;
                    }

                    return text;
                    """);
            }
        }

        foreach (var check in checks.Values.Where(static check => check.Pattern is not null))
        {
            // Not a field of the type: a constant that the user declares there may be created before it.
            using (Member($"private static class {check.PatternHolder}"))
            {
                // Some patterns take longer than anyone can wait, and the text may come from outside.
                quill.Lines($$"""
                    private static readonly global::System.Text.RegularExpressions.@Regex Whole = new(
                        {{check.Pattern}},
                        global::System.Text.RegularExpressions.@RegexOptions.CultureInvariant,
                        global::System.@TimeSpan.FromSeconds(2));

                    public static bool Matches(string text)
                    {
                        try
                        {
                            return Whole.IsMatch(text);
                        }
                        catch (global::System.Text.RegularExpressions.@RegexMatchTimeoutException)
                        {
                            return false;
                        }
                    }
                    """);
            }
        }
    }

    private void WriteCreate(TypeCheck checks)
    {
        var isOne = checks.Values.Count == 1;
        var plain = string.Join(", ", type.Values.Select(static value => value.JsonType.Replace("global::", "")));
        var names = NamesOf(checks);
        if (IsMissing($"Create({plain})") && IsMissing("Create"))
        {
            var parameters = string.Join(", ", type.Values.Select((value, i) => value.Type + " " + checks.Values[i].Parameter));
            quill.Lines($"""
                /// <summary>Creates it from {(isOne ? "a value" : "its values")}.</summary>
                /// <exception cref="{ArgumentException}">{(isOne ? "The value isn't" : "The values aren't")} valid.</exception>
                public static {Self} Create({parameters}) => new {Self}({names});
                """).Padded();
        }

        var inputs = type.Values.Select((value, i) =>
            (checks.Values[i].IsObject ? NotNull("true") : "") + InputOf(value, checks.Values[i]) + " " + checks.Values[i].Parameter);
        var result = type.HasNullAttributes ? $"[{MaybeNullWhen}(false)] out {Self} result" : $"out {Self} result";
        if (IsMissing($"TryCreate({plain}, {FullName})"))
        {
            using (quill.Block(Signature("public static bool TryCreate", [.. inputs, result]))
                .Summary($"Creates it if {(isOne ? "the value is" : "the values are")} valid."))
            {
                quill.Line($"{Issues}? issues = null;");
                quill.Line($"return TryCreate({names}, out result, ref issues);");
            }
        }

        quill.Comment("Adds what is wrong to the list. Other generated code calls it too.");
        using (quill.Block(Signature("private static bool TryCreate", [.. inputs, result, $"ref {Issues}? issues"])))
        {
            var valid = Local(isOne ? "valid" : "values");
            var found = Local("found");
            WriteIf(
                isOne ? $"{checks.Values[0].MethodName}({names}, out var {valid}, out var {found})" : $"{checks.All}({names}, out var {valid}, ref issues)",
                $"""
                result = {CreateUnchecked(valid)};
                return true;
                """);
            quill.Line("result = default;");
            quill.Line(isOne ? $"return {checks.Report}(ref issues, \"\", {found});" : "return false;");
        }

        if (!isOne)
        {
            WriteCheckOfAll(checks);
        }
    }

    private static string NamesOf(TypeCheck checks) => string.Join(", ", checks.Values.Select(static check => check.Parameter));

    // Every value first, and the whole object only when they are fine.
    private void WriteCheckOfAll(TypeCheck checks)
    {
        var inputs = type.Values.Select((value, i) => InputOf(value, checks.Values[i]) + " " + checks.Values[i].Parameter);
        var values = Local("values");
        var isValid = Local("isValid");
        var candidate = Local("candidate");
        using (Member(Signature($"private static bool {checks.All}", [.. inputs, $"out {TupleOf} {values}", $"ref {Issues}? issues"])))
        {
            quill.Line($"var {isValid} = true;");
            for (var i = 0; i < checks.Values.Count; i++)
            {
                var check = checks.Values[i];
                quill.Line($"{isValid} &= {check.MethodName}({check.Parameter}, out var {Local("valid" + i)}, out var {Local("found" + i)})"
                    + $" || {checks.Report}(ref issues, \"{type.Values[i].Name.TrimStart('@')}\", {Local("found" + i)});");
            }

            quill.Line($"{values} = ({string.Join(", ", checks.Values.Select((check, i) => $"{Local("valid" + i)}{(check.IsObject ? "!" : "")}"))});");
            if (checks.Invariants.Count > 0)
            {
                using (quill.Block($"if ({isValid})"))
                {
                    quill.Line($"var {candidate} = {CreateUnchecked(values)};");
                    for (var i = 0; i < checks.Invariants.Count; i++)
                    {
                        quill.Line($"{isValid} &= {candidate}.{checks.Invariants[i]}() is not {{ }} {Local("issue" + i)} || {checks.Report}(ref issues, \"\", new[] {{ {Local("issue" + i)} }});");
                    }
                }
            }

            quill.Line();
            quill.Line($"return {isValid};");
        }
    }

    // The property's documentation, attributes and first line.
    private Quill.BlockScope Property(ValueMember value, ValueCheck check)
    {
        var block = quill.Block($"public {value.Type} {value.Name}")
            .Summary("The value, which is checked whenever it is set.")
            .Exception(ArgumentException, "The value isn't valid.");
        foreach (var attribute in check.Attributes)
        {
            block = block.Attribute(attribute);
        }

        return block;
    }

    private void WriteProperty(TypeCheck checks, ValueCheck check)
    {
        var stored = StoresEmptyAsNull ? "string?" : _value.Type;
        var store = StoresEmptyAsNull ? "value.Length == 0 ? null : value" : "value";
        quill.Line($"private {(check.CanBeSet ? "" : "readonly ")}{stored} {checks.Backing} = {checks.Throwing}({_value.Name});");
        using (Property(_value, check))
        {
            quill.Line($"get => {checks.Backing}{(StoresEmptyAsNull ? " ?? \"\"" : "")};");
            quill.Line($"{(check.CanBeSet ? "set" : "init")} => {checks.Backing} = {checks.Throwing}(value);");
        }

        quill.Lines($$"""
            private {{_value.Type}} {{checks.Unchecked}} { init => {{checks.Backing}} = {{store}}; }

            private static {{stored}} {{checks.Throwing}}({{InputOf(_value, check)}} input) =>
                {{check.MethodName}}(input, out var value, out var issues)
                    ? {{store}}
                    : throw new {{ArgumentException}}(string.Join(" ", issues), nameof({{_value.Name}}));
            """).Padded();
    }

    private string TupleOf => "(" + string.Join(", ", type.Values.Select(static value => value.Type)) + ")";

    private void WriteProperties(TypeCheck checks)
    {
        var names = string.Join(", ", type.Values.Select(static value => value.Name));
        var isReadOnly = !checks.Values.Any(static check => check.CanBeSet);
        quill.Line($"private {(isReadOnly ? "readonly " : "")}{TupleOf} {checks.Backing} = {checks.Throwing}({names});");

        // Several checks need all values, and 'with' sets one after the other.
        var access = checks.Invariants.Count > 0 ? "private " : "";
        for (var i = 0; i < checks.Values.Count; i++)
        {
            var check = checks.Values[i];
            using (Property(type.Values[i], check))
            {
                quill.Lines($"""
                    get => {checks.Backing}.Item{i + 1};
                    {access}{(check.CanBeSet ? "set" : "init")} => {checks.Backing}.Item{i + 1} = {check.MethodName}(value, out var valid, out var issues)
                        ? valid
                        : throw new {ArgumentException}(string.Join(" ", issues), nameof({type.Values[i].Name}));
                    """);
            }
        }

        quill.Lines($$"""private {{TupleOf}} {{checks.Unchecked}} { init => {{checks.Backing}} = value; }""").Padded();
        var inputs = string.Join(", ", type.Values.Select((value, i) => InputOf(value, checks.Values[i]) + " " + checks.Values[i].Parameter));
        var values = Local("values");
        using (Member($"private static {TupleOf} {checks.Throwing}({inputs})"))
        {
            quill.Lines($"""
                {Issues}? issues = null;
                return {checks.All}({NamesOf(checks)}, out var {values}, ref issues)
                    ? {values}
                    : throw new {ArgumentException}({checks.Explain}(issues!));
                """);
        }
    }

    private void WriteCheckMethod(ValueMember value, ValueCheck check)
    {
        var input = InputOf(value, check);
        using (quill.Block(Signature(
                $"public static bool {check.MethodName}",
                $"{input} input",
                $"{(check.IsObject ? NotNull("true") : "")}out {input} value",
                $"{NotNull("false")}out global::System.Collections.Generic.@IReadOnlyList<string>? issues"))
            .Summary("Cleans a value up and checks it, without an exception.")
            .Param("input", "The value to check.")
            .Param("value", "The value as the type would hold it.")
            .Param("issues", "Everything that is wrong, or <see langword=\"null\"/>."))
        {
            quill.Line("value = default;").Line("issues = null;").Line();
            WriteSteps(value, check);
            quill.Line("value = checking;").Line("return true;");
        }
    }

    // Each step reports all that it finds. The next one can rely on it.
    private void WriteSteps(ValueMember value, ValueCheck check)
    {
        if (check.AllowsNull)
        {
            WriteIf("input is null", "return true;");
        }
        else if (check.IsObject)
        {
            WriteStop("input is null", value.IsText ? "Must not be empty." : "Must be set.");
        }

        quill.Line($"var checking = input{(check.Trims ? ".Trim()" : check.AllowsNull && !value.IsReference ? ".Value" : "")};").Line();

        // Before the user's methods, which can then rely on it, and again after they changed the value.
        WriteMissing(value, check);
        if (check.Normalizers.Count > 0)
        {
            foreach (var name in check.Normalizers)
            {
                quill.Line($"checking = {Self}.{name}(checking);");
                if (check.AllowsNull && value.IsReference)
                {
                    WriteIf("checking is null", "return true;");
                }
                else if (check.IsObject)
                {
                    WriteStop("checking is null", value.IsText ? "Must not be empty." : "Must be set.");
                }
            }

            quill.Line();
            WriteMissing(value, check);
        }

        var hasBuiltIn = check.Conditions.Count > 0 || check.Characters is not null || check.Pattern is not null;
        var hasRules = check.Rules.Count > 0 || type.HasIsValid;
        if (hasBuiltIn || hasRules)
        {
            quill.Line($"{List}<string>? found = null;").Line();
        }

        if (hasBuiltIn)
        {
            foreach (var (condition, message) in check.Conditions.Select(static found => (found.Condition, found.Message)))
            {
                WriteAddIf(condition, message);
            }

            if (check.Characters is { } characters)
            {
                // Some characters, such as emoji, take two chars.
                quill.Lines($$"""
                    for (var i = 0; i < checking.Length; i++)
                    {
                        var c = checking[i];
                        var isPair = char.IsSurrogatePair(checking, i);
                        if (isPair ? {{characters.Pair}} : {{characters.Single}})
                        {
                            (found ??= new()).Add($"Must not contain '{(isPair ? checking.Substring(i, 2) : checking.Substring(i, 1))}'.");
                            break;
                        }

                        if (isPair)
                        {
                            i++;
                        }
                    }
                    """).Padded();
            }

            if (check.Pattern is not null)
            {
                // Matching can be slow, so text that is too long doesn't get there.
                var isFine = check.Conditions.Count > 0 || check.Characters is not null ? "found is null && " : "";
                WriteAddIf($"{isFine}!{check.PatternHolder}.Matches(checking)", "\"Has the wrong format.\"");
            }

            WriteStopIfFound();
        }

        if (hasRules)
        {
            for (var i = 0; i < check.Rules.Count; i++)
            {
                WriteAddIf($"{Self}.{check.Rules[i]}(checking) is {{ }} issue{i}", $"issue{i}");
            }

            if (type.HasIsValid)
            {
                WriteAddIf($"!{Self}.IsValid(checking)", "\"Is not valid.\"");
            }

            WriteStopIfFound();
        }
    }

    private void WriteMissing(ValueMember value, ValueCheck check)
    {
        if (value.IsText)
        {
            if (!check.AllowsEmpty)
            {
                WriteStop("checking.Length == 0", "Must not be empty.");
            }

            if (!check.Trims && !check.AllowsWhiteSpace)
            {
                WriteStop("checking.Length > 0 && string.IsNullOrWhiteSpace(checking)", "Must not be only white space.");
            }
        }
        else if (!value.IsReference && !check.AllowsDefault)
        {
            WriteStop($"global::System.Collections.Generic.@EqualityComparer<{check.UnderlyingType}>.Default.Equals(checking, default)", "Must be set.");
        }
    }

    private void WriteStop(string condition, string message) => WriteIf(condition, $$"""
        issues = new[] { "{{message}}" };
        return false;
        """);

    private void WriteAddIf(string condition, string message) => WriteIf(condition, $"(found ??= new()).Add({message});");

    private void WriteStopIfFound() => WriteIf("found is not null", """
        issues = found;
        return false;
        """);

    // Reads each value by its name, in any order, and creates the object from all of them at once.
    private void WriteJsonOfObject(TypeCheck checks)
    {
        const string tokenType = "global::System.Text.Json.@JsonTokenType";
        using (JsonConverter("Reads and writes an object, and checks the values when they are all there."))
        {
            WriteNumberReaders();
            WriteTextReaders();
            using (JsonReader(Other, "Read"))
            {
                WriteIf($"reader.TokenType != {tokenType}.StartObject", $"throw new {JsonException}(\"The value is not a valid {Self}. Must be an object.\");");
                WriteNames(except: null);
                for (var i = 0; i < type.Values.Count; i++)
                {
                    var value = type.Values[i];
                    var canBeNull = value.IsNullable && !value.Type.EndsWith("?", StringComparison.Ordinal);
                    quill.Line($"{value.Type}{(canBeNull ? "?" : "")} value{i} = {checks.Values[i].JsonDefault ?? "default"};");
                    if (IsRequired(checks.Values[i]))
                    {
                        quill.Line($"var isSent{i} = false;");
                    }
                }

                using (quill.Block($"while (reader.Read() && reader.TokenType != {tokenType}.EndObject)"))
                {
                    for (var i = 0; i < type.Values.Count; i++)
                    {
                        // A value that is never read is still known, so it is no reason to refuse the object.
                        var isRead = checks.Values[i].JsonIgnore is not (IgnoreAlways or IgnoreReading);
                        using (quill.Block($"{(i == 0 ? "" : "else ")}if (IsNamed(ref reader, name{i}, options))"))
                        {
                            quill.Line("reader.Read();").Line(isRead ? $"value{i} = {ReadJson(type.Values[i])};" : "reader.Skip();");
                            if (IsRequired(checks.Values[i]))
                            {
                                quill.Line($"isSent{i} = true;");
                            }
                        }
                    }

                    using (quill.Block("else"))
                    {
                        if (type.CanRefuseUnknownJson)
                        {
                            WriteIf(
                                "options.UnmappedMemberHandling == global::System.Text.Json.Serialization.@JsonUnmappedMemberHandling.Disallow",
                                $"throw new {JsonException}($\"The value is not a valid {Self}. It has no '{{reader.GetString()}}'.\");");
                        }

                        quill.Line("reader.Read();").Line("reader.Skip();");
                    }
                }

                quill.Line();
                quill.Line($"{Issues}? issues = null;");
                WriteMissingJson(checks);
                quill.Lines($"""
                    return TryCreate({string.Join(", ", type.Values.Select(static (_, i) => $"value{i}"))}, out var result, ref issues)
                        ? result
                        : throw new {JsonException}("The value is not a valid {Self}. " + {checks.Explain}(issues!));
                    """);
            }

            using (quill.Block(JsonWriter("Write")).InheritDoc())
            {
                WriteNames(except: IgnoreWriting);
                quill.Line("writer.WriteStartObject();");
                for (var i = 0; i < type.Values.Count; i++)
                {
                    WriteJsonProperty(type.Values[i], checks.Values[i], i);
                }

                quill.Line("writer.WriteEndObject();");
            }

            quill.Lines($"""
                private static bool IsNamed(ref global::System.Text.Json.@Utf8JsonReader reader, string name, {JsonOptions}) =>
                    options.PropertyNameCaseInsensitive
                        ? string.Equals(reader.GetString(), name, global::System.@StringComparison.OrdinalIgnoreCase)
                        : reader.ValueTextEquals(name);
                """).Padded();
        }

        // All of them, or only those that aren't ignored always or in the case of 'except'.
        void WriteNames(int? except)
        {
            for (var i = 0; i < checks.Values.Count; i++)
            {
                if (except is not null && checks.Values[i].JsonIgnore is { } ignored && (ignored == IgnoreAlways || ignored == except))
                {
                    continue;
                }

                var name = type.Values[i].Name.TrimStart('@');
                quill.Line($"var name{i} = {checks.Values[i].JsonName ?? $"options.PropertyNamingPolicy?.ConvertName(\"{name}\") ?? \"{name}\""};");
            }
        }
    }

    // Whether JSON has to have it. Not when [JsonIgnore] says that JSON can be without it, because the type has to be
    // able to read what it wrote.
    private static bool IsRequired(ValueCheck check) =>
        check.IsRequiredInJson && check.JsonIgnore is not (IgnoreAlways or IgnoreReading or IgnoreWriting or IgnoreDefault);

    // Reports what else is wrong too, but doesn't check the whole object, which has a value that nobody sent.
    private void WriteMissingJson(TypeCheck checks)
    {
        var required = Enumerable.Range(0, checks.Values.Count).Where(i => IsRequired(checks.Values[i])).ToArray();
        if (required.Length == 0)
        {
            return;
        }

        // The options can say that JSON leaves out defaults, unless the value's own attribute says otherwise.
        const string leavesOut = "options.DefaultIgnoreCondition == global::System.Text.Json.Serialization.@JsonIgnoreCondition.WhenWritingDefault";
        foreach (var i in required.Where(i => checks.Values[i].JsonIgnore is null))
        {
            quill.Line($"isSent{i} |= {leavesOut};");
        }

        using (quill.Block($"if ({string.Join(" || ", required.Select(static i => $"!isSent{i}"))})"))
        {
            for (var i = 0; i < checks.Values.Count; i++)
            {
                var name = type.Values[i].Name.TrimStart('@');
                var isRequired = required.Contains(i);
                if (isRequired)
                {
                    WriteIf($"!isSent{i}", $"{checks.Report}(ref issues, \"{name}\", new[] {{ \"Must be set.\" }});");
                }

                WriteIf(
                    $"{(isRequired ? $"isSent{i} && " : "")}!{checks.Values[i].MethodName}(value{i}, out _, out var found{i})",
                    $"{checks.Report}(ref issues, \"{name}\", found{i});");
            }

            quill.Line($"throw new {JsonException}(\"The value is not a valid {Self}. \" + {checks.Explain}(issues!));");
        }
    }

    // The numbers of JsonIgnoreCondition, some of which are newer than the version that Scribe supports.
    private const int IgnoreNever = 0;
    private const int IgnoreAlways = 1;
    private const int IgnoreDefault = 2;
    private const int IgnoreNull = 3;
    private const int IgnoreWriting = 4;
    private const int IgnoreReading = 5;

    private void WriteJsonProperty(ValueMember value, ValueCheck check, int i)
    {
        const string condition = "global::System.Text.Json.Serialization.@JsonIgnoreCondition";
        var isDefault = value.IsNullable ? $"value.{value.Name} is null"
            : $"global::System.Collections.Generic.@EqualityComparer<{value.Type}>.Default.Equals(value.{value.Name}, default)";
        var skip = check.JsonIgnore switch
        {
            IgnoreAlways or IgnoreWriting => "true",
            // A missing value is read as the user's own default, so any other has to be there.
            _ when check.JsonDefault is not null => null,
            IgnoreNever or IgnoreReading => null,
            IgnoreNull => value.IsNullable ? isDefault : null,
            IgnoreDefault => isDefault,
            _ when value.IsNullable =>
                $"{isDefault} && options.DefaultIgnoreCondition is {condition}.WhenWritingNull or {condition}.WhenWritingDefault",
            // Any other value was refused when it is the default.
            _ when check.AllowsDefault => $"options.DefaultIgnoreCondition == {condition}.WhenWritingDefault && {isDefault}",
            _ => null,
        };
        if (skip == "true")
        {
            return;
        }

        if (skip is null)
        {
            quill.Line($"writer.WritePropertyName(name{i});").Line(WriteJson(value, value.IsNullable ? "!" : ""));
            return;
        }

        using (quill.Block($"if (!({skip}))"))
        {
            quill.Line($"writer.WritePropertyName(name{i});").Line(WriteJson(value, value.IsNullable ? "!" : ""));
        }
    }
}
