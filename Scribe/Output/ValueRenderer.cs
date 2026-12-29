using System.Collections.Generic;
using System.Linq;

namespace Scribe;

/// <summary>Writes the features of one <see cref="ValueType"/>.</summary>
internal sealed partial class ValueRenderer(ValueType type, Quill quill)
{
    private const string Invariant = "global::System.Globalization.@CultureInfo.InvariantCulture";
    private const string Provider = "global::System.@IFormatProvider?";
    private const string TimeStyles = "global::System.Globalization.@DateTimeStyles";
    private const string JsonOptions = "global::System.Text.Json.@JsonSerializerOptions options";
    private const string JsonException = "global::System.Text.Json.@JsonException";
    private const string FormatException = "global::System.@FormatException";

    private readonly ValueMember _value = type.Values[0];
    private readonly TypeCheck? _checks = type.Checks;

    // The checks of the value, when there is only one.
    private readonly ValueCheck? _check = type.Checks is { Values.Count: 1 } ? type.Checks.Values[0] : null;
    private readonly HashSet<string> _helpers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _written = new(type.Written, StringComparer.Ordinal);

    private string Self => type.Name;

    private string Other => type.IsStruct ? Self : Self + "?";

    private string Create => _check is not null ? CreateUnchecked("value")
        : type.HasConstructor ? $"new {Self}(value)" : $"new {Self} {{ {_value.Name} = value }}";

    private string AndIsValid => _check is not null ? $" && {_check.MethodName}(value, out value, out _)"
        : type.HasIsValid ? " && IsValid(value)" : "";

    // The same on every computer unless the caller names a culture: this text is meant for files, URLs and databases.
    private const string ProviderOrInvariant = $"provider ?? {Invariant}";

    private string DefaultFormat => _check?.Format ?? (_value.IsTime ? "\"O\"" : "null");

    // The same text as System.Text.Json writes for the value alone.
    private string JsonFormat => _value.Type switch
    {
        "global::System.DateTime" or "global::System.DateTimeOffset" => "\"yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK\"",
        "global::System.TimeOnly" => $"value.{_value.Name}.Ticks % global::System.@TimeSpan.TicksPerSecond == 0 ? \"HH:mm:ss\" : \"O\"",
        "global::System.DateOnly" => "\"O\"",
        _ => "null",
    };

    private bool Has(ValueFeatures feature) => (type.Features & feature) != 0;

    private string Helpers => type.Taken.Contains("ValueText") ? "GeneratedValueText" : "ValueText";

    public string Render()
    {
        quill.InUserCode(type.Taken);
        if (type.Namespace.Length > 0)
        {
            quill.FileNamespace(type.Namespace);
        }

        if (!type.HasNullAttributes && _checks is not null)
        {
            quill.Line("#pragma warning disable CS8601, CS8603, CS8604, CS8625 // the attributes that explain null are missing here");
        }

        var blocks = new Stack<Quill.BlockScope>();
        for (var i = 0; i < type.Types.Count; i++)
        {
            var last = i == type.Types.Count - 1;
            if (last && Has(ValueFeatures.Json))
            {
                quill.Line($"[global::System.Text.Json.Serialization.@JsonConverter(typeof({Self}.ValueJsonConverter))]");
            }

            var interfaces = last ? string.Join(", ", Interfaces()) : "";
            blocks.Push(quill.Block(type.Types[i] + (interfaces.Length > 0 ? " : " + interfaces : "")));
        }

        WriteMembers();
        while (blocks.Count > 0)
        {
            blocks.Pop().Dispose();
        }

        if (_helpers.Count > 0)
        {
            using (Member($"file static class {Helpers}"))
            {
                foreach (var helper in _helpers.OrderBy(static helper => helper, StringComparer.Ordinal))
                {
                    quill.Lines(s_helperCode[helper]).Padded();
                }
            }
        }

        return quill.Inscribe();
    }

    private IEnumerable<string> Interfaces()
    {
        if (Has(ValueFeatures.Equality))
        {
            yield return $"global::System.@IEquatable<{Self}>";
        }

        if (Has(ValueFeatures.Comparison))
        {
            yield return $"global::System.@IComparable<{Self}>";
            yield return "global::System.@IComparable";
        }

        if (Has(ValueFeatures.Parsing))
        {
            yield return ParsesUtf8 ? $"global::System.@ISpanParsable<{Self}>, global::System.@IUtf8SpanParsable<{Self}>"
                : _value.Can(ValueAbilities.SpanParsable) ? $"global::System.@ISpanParsable<{Self}>"
                : $"global::System.@IParsable<{Self}>";
        }

        if (Has(ValueFeatures.Formatting))
        {
            yield return _value.Can(ValueAbilities.SpanFormattable) ? "global::System.@ISpanFormattable" : "global::System.@IFormattable";
            if (_value.Can(ValueAbilities.Utf8SpanFormattable))
            {
                yield return "global::System.@IUtf8SpanFormattable";
            }
        }
    }

    // Any value that reads characters can read UTF-8 too, by way of characters.
    private bool ParsesUtf8 => _value.Can(ValueAbilities.SpanParsable) && type.HasUtf8;

    private void WriteMembers()
    {
        if (_checks is not null)
        {
            WriteChecking(_checks);
        }

        if (Has(ValueFeatures.Equality))
        {
            WriteEquality();
        }

        if (Has(ValueFeatures.Comparison))
        {
            WriteComparison();
        }

        if (Has(ValueFeatures.Parsing))
        {
            if (OwnPattern is not null)
            {
                WriteOwnPattern();
            }

            WriteParsing();
        }

        if (Has(ValueFeatures.Formatting))
        {
            WriteFormatting();
        }

        if (Has(ValueFeatures.Json))
        {
            if (_checks is { Values.Count: > 1 })
            {
                WriteJsonOfObject(_checks);
            }
            else
            {
                WriteJsonOfValue();
            }
        }
    }

    // A member that the user wrote is left out.
    private bool IsMissing(string signature) => !_written.Contains(signature);

    // A block of its own, with a blank line before it even when it has no documentation.
    private Quill.BlockScope Member(string header)
    {
        quill.EnsureBlankLineSeparation();
        return quill.Block(header);
    }

    // One parameter per line.
    private static string Signature(string name, params string[] parameters) =>
        $"{name}(\n    {string.Join(",\n    ", parameters)})";

    private void WriteEquality()
    {
        if (IsMissing($"Equals({FullName})"))
        {
            quill.EnsureBlankLineSeparation();
            quill.InheritDoc().Line($"public bool Equals({Other} other) =>");
            using (quill.Indent())
            {
                var same = type.Values.Select(static value =>
                    $"global::System.Collections.Generic.@EqualityComparer<{value.Type}>.Default.Equals({value.Name}, other.{value.Name})");
                quill.Lines(string.Join("\n&& ", type.IsStruct ? same : same.Prepend("other is not null")) + ";");
            }
        }

        if (IsMissing("Equals(object)"))
        {
            quill.Lines($"""
                /// <inheritdoc />
                public override bool Equals(object? obj) => obj is {Self} other && Equals(other);
                """).Padded();
        }

        if (IsMissing("GetHashCode()"))
        {
            WriteGetHashCode();
        }

        if (!_written.Any(static written => written.StartsWith("op_Equality(", StringComparison.Ordinal)))
        {
            quill.Lines($"""
                /// <summary>Whether both have the same value.</summary>
                public static bool operator ==({Other} left, {Other} right) => {(type.IsStruct ? "left.Equals(right)" : "left is null ? right is null : left.Equals(right)")};

                /// <summary>Whether the values differ.</summary>
                public static bool operator !=({Other} left, {Other} right) => !(left == right);
                """).Padded();
        }
    }

    private void WriteGetHashCode()
    {
        if (type.Values.Count == 1)
        {
            quill.Lines($"""
                /// <inheritdoc />
                public override int GetHashCode() => {(_value.IsNullable ? _value.Name + "?.GetHashCode() ?? 0" : _value.Name + ".GetHashCode()")};
                """).Padded();
            return;
        }

        using (quill.Block("public override int GetHashCode()").InheritDoc())
        using (quill.Block("unchecked"))
        {
            quill.Line("var hash = 17;");
            quill.LinesFor(type.Values, static value =>
                $"hash = (hash * 31) + {(value.IsNullable ? $"({value.Name}?.GetHashCode() ?? 0)" : value.Name + ".GetHashCode()")};");
            quill.Line("return hash;");
        }
    }

    private string FullName => (type.Namespace.Length > 0 ? type.Namespace + "." : "") + type.PathInNamespace;

    private void WriteComparison()
    {
        if (IsMissing($"CompareTo({FullName})"))
        {
            WriteCompareTo();
        }

        if (IsMissing("CompareTo(object)"))
        {
            quill.Lines($$"""
                /// <inheritdoc />
                public int CompareTo(object? obj) =>
                    obj is null ? 1
                    : obj is {{Self}} other ? CompareTo(other)
                    : throw new global::System.@ArgumentException("Expected a value of type '{{Self}}'.", nameof(obj));
                """).Padded();
        }

        if (!_written.Any(static written => written.StartsWith("op_LessThan", StringComparison.Ordinal)
            || written.StartsWith("op_GreaterThan", StringComparison.Ordinal)))
        {
            quill.Lines($"""
                /// <summary>Whether <paramref name="left"/> comes first.</summary>
                public static bool operator <({Other} left, {Other} right) => {(type.IsStruct ? "left.CompareTo(right) < 0" : "left is null ? right is not null : left.CompareTo(right) < 0")};

                /// <summary>Whether <paramref name="right"/> comes first.</summary>
                public static bool operator >({Other} left, {Other} right) => right < left;

                /// <summary>Whether <paramref name="left"/> comes first or both are equal.</summary>
                public static bool operator <=({Other} left, {Other} right) => !(right < left);

                /// <summary>Whether <paramref name="right"/> comes first or both are equal.</summary>
                public static bool operator >=({Other} left, {Other} right) => !(left < right);
                """).Padded();
        }
    }

    private void WriteCompareTo()
    {
        var steps = Enumerable.Range(0, type.Values.Count)
            .OrderBy(i => _checks?.Values[i].Order is null)
            .ThenBy(i => _checks?.Values[i].Order)
            .Select(i =>
            {
                var value = type.Values[i];
                var values = _checks?.Values[i].IsDescending == true
                    ? $"other.{value.Name}, {value.Name}"
                    : $"{value.Name}, other.{value.Name}";
                return value.IsText
                    ? $"string.CompareOrdinal({values})"
                    : $"global::System.Collections.Generic.@Comparer<{value.Type}>.Default.Compare({values})";
            }).ToArray();
        using (quill.Block($"public int CompareTo({Other} other)").InheritDoc())
        {
            if (!type.IsStruct)
            {
                WriteIf("other is null", "return 1;");
            }

            for (var i = 0; i < steps.Length - 1; i++)
            {
                quill.Line($"{(i == 0 ? "var " : "")}order = {steps[i]};");
                WriteIf("order != 0", "return order;");
            }

            quill.Line($"return {steps[steps.Length - 1]};");
        }
    }

    private void WriteIf(string condition, string then)
    {
        using (quill.Block($"if ({condition})"))
        {
            quill.Lines(then);
        }

        quill.Line();
    }

    private void WriteParsing()
    {
        if (IsMissing("Parse(string, System.IFormatProvider)"))
        {
            WriteParse();
        }

        if (IsMissing($"TryParse(string, System.IFormatProvider, {FullName})"))
        {
            using (quill.Block(Signature(
                "public static bool TryParse",
                $"[{NotNullWhen}(true)] string? s",
                $"{Provider} provider",
                $"[{MaybeNullWhen}(false)] out {Self} result")).InheritDoc())
            {
                WriteCreateIf(!_value.IsText ? TryParseValue("s", "TryParse") + AndIsValid
                    : _check is not null ? $"{_check.MethodName}(s, out var value, out _)"
                    : "s is { } value" + AndIsValid);
            }
        }

        if (_value.Can(ValueAbilities.SpanParsable))
        {
            WriteSpanParsing("char", "s", () =>
            {
                if (_value.IsParsedAsText)
                {
                    quill.Line("return TryParse(s.ToString(), provider, out result);");
                    return;
                }

                if (!_value.IsText)
                {
                    WriteCreateIf(TryParseValue("s", "TryParseSpan") + AndIsValid);
                    return;
                }

                quill.Line("var value = s.ToString();");
                if (AndIsValid.Length > 0)
                {
                    WriteCreateIf(AndIsValid.Substring(4));
                }
                else
                {
                    quill.Line($"result = {Create};").Line("return true;");
                }
            });
        }

        if (ParsesUtf8)
        {
            WriteSpanParsing("byte", "utf8Text", () =>
            {
                if (_value.Can(ValueAbilities.Utf8SpanParsable) && !_value.IsText && !HasOwnTimeFormat && !HasOwnNumberFormat)
                {
                    WriteCreateIf(Helper("TryParseUtf8", _value.Type, "utf8Text") + AndIsValid);
                }
                else
                {
                    quill.Line($"return {Helper("TryParseUtf8AsText", Self, "utf8Text", "result")};");
                }
            });
        }
    }

    private void WriteParse()
    {
        using (quill.Block($"public static {Self} Parse(string s, {Provider} provider)").InheritDoc())
        {
            WriteIf("s is null", "throw new global::System.@ArgumentNullException(nameof(s));");
            var invalid = $"'{{s}}' is not a valid {Self}.";
            if (_check is null)
            {
                quill.Lines($"""
                    return TryParse(s, provider, out var result)
                        ? result
                        : throw new {FormatException}($"{invalid}");
                    """);
                return;
            }

            if (!_value.IsText)
            {
                WriteIf($"!{TryParseValue("s", "TryParse")}", $"throw new {FormatException}($\"{invalid}\");");
            }

            quill.Lines($$"""
                return {{_check.MethodName}}({{(_value.IsText ? "s, out var value" : "value, out value")}}, out var issues)
                    ? {{Create}}
                    : throw new {{FormatException}}($"{{invalid}} {string.Join(" ", issues)}");
                """);
        }
    }

    private void WriteSpanParsing(string element, string parameter, Action writeTryParse)
    {
        var span = $"global::System.@ReadOnlySpan<{element}> {parameter}";
        if (IsMissing($"Parse(System.ReadOnlySpan<{element}>, System.IFormatProvider)"))
        {
            if (_check is null)
            {
                quill.Lines($"""
                    /// <inheritdoc />
                    public static {Self} Parse({span}, {Provider} provider) =>
                        TryParse({parameter}, provider, out var result)
                            ? result
                            : throw new {FormatException}("The text is not a valid {Self}.");
                    """).Padded();
            }
            else
            {
                using (quill.Block($"public static {Self} Parse({span}, {Provider} provider)").InheritDoc())
                {
                    WriteIf($"TryParse({parameter}, provider, out var result)", "return result;");
                    quill.Comment("Fails again, and says what is wrong.");
                    quill.Line($"_ = Parse({(element == "char" ? $"{parameter}.ToString()" : $"global::System.Text.@Encoding.UTF8.GetString({parameter})")}, provider);");
                    quill.Line($"throw new {FormatException}(\"The text is not a valid {Self}.\");");
                }
            }
        }

        if (IsMissing($"TryParse(System.ReadOnlySpan<{element}>, System.IFormatProvider, {FullName})"))
        {
            using (quill.Block(Signature(
                "public static bool TryParse", span, $"{Provider} provider", $"[{MaybeNullWhen}(false)] out {Self} result")).InheritDoc())
            {
                writeTryParse();
            }
        }
    }

    private void WriteCreateIf(string condition)
    {
        WriteIf(condition, $"""
            result = {Create};
            return true;
            """);
        quill.Line("result = default;").Line("return false;");
    }

    // The user's format first. Without the default one, text from somewhere else couldn't be read.
    private string? OwnPattern => _value is { IsParsedAsText: true, Text.PatternType: not null } && _check?.Format is not null
        ? "ValuePattern.Own" : null;

    private void WriteOwnPattern()
    {
        // Not a field of the type: a constant that the user declares there may be created before it.
        using (Member("private static class ValuePattern"))
        {
            quill.Line($"public static readonly {_value.Text!.PatternType} Own = {_value.Text.CreatePattern(_check!.Format!)};");
        }
    }

    // The usual parsing turns a UTC time into a local one.
    private string TryParseUsual(string text, string helper, string provider = ProviderOrInvariant) =>
        IsDateTime
            ? $"{_value.Type}.TryParse({text}, {provider}, global::System.Globalization.@DateTimeStyles.RoundtripKind, out var value)"
            : Helper(helper, _value.Type, text, provider: provider);

    // Going through a type parameter also reaches interfaces that the value implements explicitly.
    private string Helper(string name, string typeName, string text, string result = "var value", string provider = ProviderOrInvariant)
    {
        _helpers.Add(name);
        return $"{Helpers}.{name}{(result == "result" ? "" : $"<{typeName}>")}({text}, {provider}, out {result})";
    }

    // The usual text of a time drops fractions of a second.
    private bool HasIsoDefault => _value.IsTime && _check?.Format is null;

    // With the invariant culture, .NET writes February 1st as 02/01/2026. Whoever passes it wants the text without a culture.
    private static string IsWithoutCulture(string provider) => $"({provider} is null || {provider} == {Invariant})";

    private void WriteFormatting()
    {
        // "" when the value can't be null.
        var orNull = _value.IsNullable ? "?" : "";
        var orEmpty = _value.IsNullable ? " ?? \"\"" : "";
        // The type's own default can depend on the culture, or be impossible to read again.
        var usual = DefaultFormat == "null" && _value.Text is { } text
            ? _value.IsNullable ? $"{_value.Name} is {{ }} known ? {text.Write("known")} : \"\"" : text.Write(_value.Name)
            : null;
        if (IsMissing("ToString()"))
        {
            quill.Lines($"""
                /// <summary>The value as text, the same on every computer.</summary>
                public override string ToString() => {(_value.IsText ? $"{_value.Name} ?? \"\"" : usual ?? $"{_value.Name}{orNull}.ToString({DefaultFormat}, {Invariant}){orEmpty}")};
                """).Padded();
        }

        if (IsMissing("ToString(string, System.IFormatProvider)"))
        {
            var isDefault = HasIsoDefault ? $"string.IsNullOrEmpty(format) && {IsWithoutCulture("formatProvider")}" : "string.IsNullOrEmpty(format)";
            var ownFormat = DefaultFormat != "null" ? $"{isDefault} ? {DefaultFormat} : format" : "format";
            var own = $"{_value.Name}{orNull}.ToString({ownFormat}, formatProvider ?? {Invariant}){orEmpty}";
            quill.Lines($"""
                /// <inheritdoc />
                public string ToString(string? format, {Provider} formatProvider) => {(_value.IsText ? "ToString()" : usual is null ? own : $"string.IsNullOrEmpty(format) ? {usual} : {own}")};
                """).Padded();
        }

        if (_value.Can(ValueAbilities.SpanFormattable)
            && IsMissing("TryFormat(System.Span<char>, int, System.ReadOnlySpan<char>, System.IFormatProvider)"))
        {
            WriteTryFormat("char", "destination", "charsWritten");
        }

        if (_value.Can(ValueAbilities.Utf8SpanFormattable)
            && IsMissing("TryFormat(System.Span<byte>, int, System.ReadOnlySpan<char>, System.IFormatProvider)"))
        {
            WriteTryFormat("byte", "utf8Destination", "bytesWritten");
        }
    }

    private void WriteTryFormat(string element, string destination, string written)
    {
        var signature = Signature(
            "public bool TryFormat",
            $"global::System.@Span<{element}> {destination}",
            $"out int {written}",
            "global::System.@ReadOnlySpan<char> format",
            $"{Provider} provider");
        if (_value.IsText && element == "char")
        {
            using (quill.Block(signature).InheritDoc())
            {
                quill.Lines($$"""
                    var text = {{_value.Name}} ?? "";
                    var fits = text.Length <= destination.Length;
                    charsWritten = fits ? text.Length : 0;
                    if (fits)
                    {
                        text.CopyTo(destination);
                    }

                    return fits;
                    """);
            }

            return;
        }

        quill.EnsureBlankLineSeparation();
        quill.InheritDoc().Lines(signature + " =>");
        using (quill.Indent())
        {
            if (_value.IsText)
            {
                quill.Line($"global::System.Text.@Encoding.UTF8.TryGetBytes({_value.Name} ?? \"\", {destination}, out {written});");
                return;
            }

            var helper = element == "char" ? "TryFormat" : "TryFormatUtf8";
            _helpers.Add(helper);
            var isDefault = HasIsoDefault ? $"format.IsEmpty && {IsWithoutCulture("provider")}" : "format.IsEmpty";
            var format = DefaultFormat != "null" ? $"{isDefault} ? {DefaultFormat} : format" : "format";
            quill.Line($"{Helpers}.{helper}({_value.Name}, {destination}, out {written}, {format}, {ProviderOrInvariant});");
        }
    }

    private static string TypeInfoOf(ValueMember value) =>
        $"(global::System.Text.Json.Serialization.Metadata.@JsonTypeInfo<{value.JsonType}>)options.GetTypeInfo(typeof({value.JsonType}))";

    private static string ReadJson(ValueMember value) =>
        value.Text is not null ? $"{TextReaderOf(value)}(ref reader, options)"
        : IsJsonNumber(value) || AsksOptions(value) ? $"Read{value.Json}(ref reader, options)"
        : value.Json is { } method ? $"reader.Get{method}()"
        : Deserialize(value);

    private static string Deserialize(ValueMember value) =>
        $"global::System.Text.Json.@JsonSerializer.Deserialize(ref reader, {TypeInfoOf(value)})";

    private static string Serialize(ValueMember value, string text) =>
        $"global::System.Text.Json.@JsonSerializer.Serialize(writer, {text}, {TypeInfoOf(value)});";

    // Whether a converter in the user's options goes first. The others are read and written without a look at the options.
    private static bool AsksOptions(ValueMember value) =>
        value.Text is not null || value.Json is "DateTime" or "DateTimeOffset" or "Decimal"
            or "Byte" or "SByte" or "Int16" or "UInt16" or "UInt32" or "UInt64";

    // A converter is for the type itself, also when the value is a Nullable<T>.
    private static string HasConverter(ValueMember value) => $"HasConverter(options, typeof({value.JsonType.TrimEnd('?')}))";

    // The readers and writers that need more than one call.
    private void WriteJsonHelpers()
    {
        if (type.Values.Any(AsksOptions))
        {
            quill.Lines($$"""
                // Not JsonSerializerOptions.GetTypeInfo alone, because a JsonSerializerContext needn't know the type.
                private static bool HasConverter({{JsonOptions}}, global::System.@Type type)
                {
                    for (var i = 0; i < options.Converters.Count; i++)
                    {
                        if (options.Converters[i].CanConvert(type))
                        {
                            return true;
                        }
                    }

                    return false;
                }
                """).Padded();
        }

        WriteValueReaders();
        WriteTextReaders();
        WriteValueWriters();
    }

    private static string TextReaderOf(ValueMember value) => $"Read{value.Text!.Name}{(value.IsNullable ? "OrNull" : "")}";

    private void WriteTextReaders()
    {
        foreach (var value in type.Values.Where(static value => value.Text is not null).GroupBy(TextReaderOf).Select(static values => values.First()))
        {
            using (Member($"private static {value.JsonType}{(value.IsReference ? "?" : "")} {TextReaderOf(value)}(ref global::System.Text.Json.@Utf8JsonReader reader, {JsonOptions})"))
            {
                WriteIf(HasConverter(value), $"return {Deserialize(value)};");
                if (value.IsNullable)
                {
                    WriteIf("reader.TokenType == global::System.Text.Json.@JsonTokenType.Null", "return null;");
                }

                quill.Lines($"""
                    var text = reader.GetString();
                    return {value.Text!.TryRead("text", "value")}
                        ? value
                        : throw new {JsonException}("The value is not a valid {Self}.");
                    """);
            }
        }
    }

    private static bool IsJsonNumber(ValueMember value) =>
        value.Json is not (null or "String" or "Boolean" or "Guid" or "DateTime" or "DateTimeOffset");

    private IEnumerable<ValueMember> ValuesWithOptions() => type.Values
        .Where(static value => value.Text is null && (IsJsonNumber(value) || AsksOptions(value)))
        .GroupBy(static value => value.Json).Select(static values => values.First());

    // The options can allow "5" for 5, which web applications do by default.
    private void WriteValueReaders()
    {
        foreach (var value in ValuesWithOptions())
        {
            const string styles = "global::System.Globalization.@NumberStyles";
            var style = value.Json is "Single" or "Double" or "Decimal"
                ? $"{styles}.AllowLeadingSign | {styles}.AllowDecimalPoint | {styles}.AllowExponent"
                : $"{styles}.AllowLeadingSign";
            // An ordinary double refuses "nan" and "1e999", which TryParse accepts.
            var isInRange = value.Json is not ("Single" or "Double") ? ""
                : $" && ((!{value.Type}.IsNaN(number) && !{value.Type}.IsInfinity(number)) || text is \"NaN\" or \"Infinity\" or \"-Infinity\")";
            using (Member($"private static {value.Type} Read{value.Json}(ref global::System.Text.Json.@Utf8JsonReader reader, {JsonOptions})"))
            {
                if (AsksOptions(value))
                {
                    WriteIf(HasConverter(value), $"return {Deserialize(value)};");
                }

                if (!IsJsonNumber(value))
                {
                    quill.Line($"return reader.Get{value.Json}();");
                    continue;
                }

                quill.Lines($$"""
                    if (reader.TokenType != global::System.Text.Json.@JsonTokenType.String
                        || (options.NumberHandling & global::System.Text.Json.Serialization.@JsonNumberHandling.AllowReadingFromString) == 0)
                    {
                        return reader.Get{{value.Json}}();
                    }

                    var text = reader.GetString();
                    return {{value.Type}}.TryParse(text, {{style}}, {{Invariant}}, out var number){{isInRange}}
                        ? number
                        : throw new {{JsonException}}("The value is not a valid {{Self}}.");
                    """);
            }
        }
    }

    // The options can ask for "5" instead of 5.
    private void WriteValueWriters()
    {
        foreach (var value in ValuesWithOptions())
        {
            using (Member($"private static void Write{value.Json}(global::System.Text.Json.@Utf8JsonWriter writer, {value.Type} value, {JsonOptions})"))
            {
                if (AsksOptions(value))
                {
                    WriteIf(HasConverter(value), $"{Serialize(value, "value")}\nreturn;");
                }

                if (!IsJsonNumber(value))
                {
                    quill.Line("writer.WriteStringValue(value);");
                    continue;
                }

                // WriteStringValue would escape the plus sign of 1E+20.
                WriteIf(
                    "(options.NumberHandling & global::System.Text.Json.Serialization.@JsonNumberHandling.WriteAsString) != 0",
                    $"writer.WriteRawValue(\"\\\"\" + value.ToString({Invariant}) + \"\\\"\", skipInputValidation: true);\nreturn;");
                quill.Line("writer.WriteNumberValue(value);");
            }
        }

        foreach (var value in type.Values.Where(static value => value.Text is not null).GroupBy(TextWriterOf).Select(static values => values.First()))
        {
            using (Member($"private static void {TextWriterOf(value)}(global::System.Text.Json.@Utf8JsonWriter writer, {value.JsonType}{(value.IsReference ? "?" : "")} value, {JsonOptions})"))
            {
                WriteIf(HasConverter(value), $"{Serialize(value, value.IsReference ? "value!" : "value")}\nreturn;");
                quill.Line(value.IsNullable
                    ? $"writer.WriteStringValue(value is {{ }} known ? {value.Text!.Write("known")} : null);"
                    : $"writer.WriteStringValue({value.Text!.Write("value")});");
            }
        }
    }

    private static string TextWriterOf(ValueMember value) => $"Write{value.Text!.Name}{(value.IsNullable ? "OrNull" : "")}";

    private static string WriteJson(ValueMember value, string mayBeNull = "") => value.Json switch
    {
        _ when value.Text is not null => $"{TextWriterOf(value)}(writer, value.{value.Name}, options);",
        null => Serialize(value, $"value.{value.Name}{mayBeNull}"),
        "Boolean" => $"writer.WriteBooleanValue(value.{value.Name});",
        "String" or "Guid" => $"writer.WriteStringValue(value.{value.Name});",
        _ => $"Write{value.Json}(writer, value.{value.Name}, options);",
    };

    private Quill.BlockScope JsonConverter(string summary) =>
        quill.Block($"public sealed class ValueJsonConverter : global::System.Text.Json.Serialization.@JsonConverter<{Self}>").Summary(summary);

    // Both a value and a property name are read like this.
    private Quill.BlockScope JsonReader(string returns, string name) =>
        quill.Block(Signature(
            $"public override {returns} {name}",
            $"ref global::System.Text.Json.@Utf8JsonReader reader, global::System.@Type typeToConvert, {JsonOptions}")).InheritDoc();

    private string JsonWriter(string name) => Signature(
        $"public override void {name}", $"global::System.Text.Json.@Utf8JsonWriter writer, {Self} value, {JsonOptions}");

    private void WriteJsonOfValue()
    {
        var fail = $"throw new {JsonException}(\"The value is not a valid {Self}.\");";
        using (JsonConverter("Reads and writes the value alone."))
        {
            WriteJsonHelpers();
            using (JsonReader(Other, "Read"))
            {
                // The default of a struct has no text, and has to survive being written and read.
                if (_value.IsNullable && (_check is null || _check.AllowsDefault || _check.AllowsNull || _check.AllowsEmpty || !type.IsStruct))
                {
                    WriteIf("reader.TokenType == global::System.Text.Json.@JsonTokenType.Null", $"return {(type.IsStruct ? "default" : "null")};");
                }

                quill.Line($"var value = {ReadJson(_value)}{(_value.IsNullable ? "!" : "")};");
                WriteCheck();
                quill.Line($"return {Create};");
            }

            quill.Lines($"""
                /// <inheritdoc />
                {JsonWriter("Write")} =>
                    {WriteJson(_value)}
                """).Padded();
            WriteJsonPropertyName();
        }

        void WriteJsonPropertyName()
        {
            using (JsonReader(Self, "ReadAsPropertyName"))
            {
                if (!_value.CanBeText)
                {
                    quill.Line($"var value = {KeyConverter()}.ReadAsPropertyName(ref reader, typeof({_value.JsonType}), options){(_value.IsNullable ? "!" : "")};");
                    WriteCheck();
                    quill.Line($"return {Create};");
                }
                else if (_value.IsText)
                {
                    quill.Line("var value = reader.GetString()!;");
                    WriteCheck();
                    quill.Line($"return {Create};");
                }
                else if (_value.Text is { } form)
                {
                    quill.Line("var text = reader.GetString();");
                    WriteIf($"!{form.TryRead("text", "value")}", fail);
                    WriteCheck();
                    quill.Line($"return {Create};");
                }
                else if (_check is not null)
                {
                    WriteIf($"!{TryParseUsual("reader.GetString()", "TryParse", provider: Invariant)}", fail);
                    WriteCheck();
                    quill.Line($"return {Create};");
                }
                else
                {
                    quill.Lines($"""
                        return {TryParseUsual("reader.GetString()", "TryParse", provider: Invariant)}{AndIsValid}
                            ? {Create}
                            : {fail}
                        """);
                }
            }

            if (!_value.CanBeText)
            {
                quill.Lines($"""
                    /// <inheritdoc />
                    {JsonWriter("WriteAsPropertyName")} =>
                        {KeyConverter()}.WriteAsPropertyName(writer, value.{_value.Name}{(_value.IsNullable ? "!" : "")}, options);
                    """).Padded();
                return;
            }

            // Not in the user's format, which may leave something out.
            var name = _value.Text is { } written ? written.Write($"value.{_value.Name}{(_value.IsNullable ? "!" : "")}")
                : _value.IsText ? $"value.{_value.Name}{(_value.Type.EndsWith("?", StringComparison.Ordinal) ? "!" : type.IsStruct ? " ?? \"\"" : "")}"
                : _value.Type == "bool" ? $"value.{_value.Name}.ToString()"
                : $"value.{_value.Name}.ToString({JsonFormat}, {Invariant})";
            quill.Lines($"""
                /// <inheritdoc />
                {JsonWriter("WriteAsPropertyName")} =>
                    writer.WritePropertyName({name});
                """).Padded();
        }

        // It knows whether the value can be a key, as an enum or a Uri can.
        string KeyConverter() =>
            $"((global::System.Text.Json.Serialization.@JsonConverter<{_value.JsonType}>)options.GetTypeInfo(typeof({_value.JsonType})).Converter)";

        void WriteCheck()
        {
            if (_check is not null)
            {
                quill.Line();
                WriteIf(
                    $"!{_check.MethodName}(value, out value, out var issues)",
                    $"throw new {JsonException}(\"The value is not a valid {Self}. \" + string.Join(\" \", issues));");
            }
            else if (type.HasIsValid)
            {
                quill.Line();
                WriteIf("!IsValid(value)", fail);
            }
        }
    }

    private static readonly Dictionary<string, string> s_helperCode = new(StringComparer.Ordinal)
    {
        ["TryParse"] = """
            public static bool TryParse<T>(
                string? text, global::System.@IFormatProvider? provider, [global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen(false)] out T value)
                where T : global::System.@IParsable<T> => T.TryParse(text, provider, out value);
            """,
        ["TryParseSpan"] = """
            public static bool TryParseSpan<T>(
                global::System.@ReadOnlySpan<char> text, global::System.@IFormatProvider? provider, [global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen(false)] out T value)
                where T : global::System.@ISpanParsable<T> => T.TryParse(text, provider, out value);
            """,
        ["TryParsePercent"] = """
            public static bool TryParsePercent<T>(
                string? text, global::System.@IFormatProvider? provider, [global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen(false)] out T value)
                where T : global::System.Numerics.@INumberBase<T>
            {
                var symbols = global::System.Globalization.@NumberFormatInfo.GetInstance(provider);
                if (text is not null && text.Contains(symbols.PercentSymbol, global::System.@StringComparison.Ordinal))
                {
                    text = text.Replace(symbols.PercentSymbol, "").Trim();
                    // Such as "-% 7" and "7-%", which some cultures write.
                    if (text.StartsWith(symbols.NegativeSign, global::System.@StringComparison.Ordinal))
                    {
                        text = symbols.NegativeSign + text[symbols.NegativeSign.Length..].TrimStart();
                    }
                    else if (text.EndsWith(symbols.NegativeSign, global::System.@StringComparison.Ordinal))
                    {
                        text = symbols.NegativeSign + text[..^symbols.NegativeSign.Length].TrimEnd();
                    }

                    // Dividing by 100 would round a second time. Some cultures have their own minus sign.
                    text += "E" + symbols.NegativeSign + "2";
                }

                return T.TryParse(
                    text, global::System.Globalization.@NumberStyles.Number | global::System.Globalization.@NumberStyles.AllowExponent, provider, out value);
            }
            """,
        ["TryParseUtf8"] = """
            public static bool TryParseUtf8<T>(
                global::System.@ReadOnlySpan<byte> text, global::System.@IFormatProvider? provider, [global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen(false)] out T value)
                where T : global::System.@IUtf8SpanParsable<T> => T.TryParse(text, provider, out value);
            """,
        ["TryParseUtf8AsText"] = """
            public static bool TryParseUtf8AsText<T>(
                global::System.@ReadOnlySpan<byte> text, global::System.@IFormatProvider? provider, [global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen(false)] out T value)
                where T : global::System.@ISpanParsable<T>
            {
                // UTF-8 never needs more characters than bytes.
                char[]? rented = null;
                global::System.@Span<char> buffer = text.Length <= 256
                    ? stackalloc char[256]
                    : rented = global::System.Buffers.@ArrayPool<char>.Shared.Rent(text.Length);
                try
                {
                    if (global::System.Text.Unicode.@Utf8.ToUtf16(text, buffer, out _, out var length, replaceInvalidSequences: false)
                        == global::System.Buffers.@OperationStatus.Done)
                    {
                        return T.TryParse(buffer[..length], provider, out value);
                    }

                    value = default;
                    return false;
                }
                finally
                {
                    if (rented is not null)
                    {
                        global::System.Buffers.@ArrayPool<char>.Shared.Return(rented);
                    }
                }
            }
            """,
        ["TryFormat"] = """
            public static bool TryFormat<T>(
                T value, global::System.@Span<char> destination, out int written, global::System.@ReadOnlySpan<char> format, global::System.@IFormatProvider? provider)
                where T : global::System.@ISpanFormattable => value.TryFormat(destination, out written, format, provider);
            """,
        ["TryFormatUtf8"] = """
            public static bool TryFormatUtf8<T>(
                T value, global::System.@Span<byte> destination, out int written, global::System.@ReadOnlySpan<char> format, global::System.@IFormatProvider? provider)
                where T : global::System.@IUtf8SpanFormattable => value.TryFormat(destination, out written, format, provider);
            """,
    };
}
