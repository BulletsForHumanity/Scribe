using System.Collections.Generic;
using System.Linq;

namespace Scribe;

/// <summary>Writes the features of one <see cref="ValueType"/>.</summary>
internal sealed class ValueRenderer(ValueType type)
{
    private const string Invariant = "global::System.Globalization.@CultureInfo.InvariantCulture";
    private const string Provider = "global::System.@IFormatProvider?";

    private readonly ValueMember _value = type.Values[0];
    private readonly HashSet<string> _helpers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _written = new(type.Written, StringComparer.Ordinal);

    private string Self => type.Name;

    private string Other => type.IsStruct ? Self : Self + "?";

    private string Create => type.HasConstructor ? $"new {Self}(value)" : $"new {Self} {{ {_value.Name} = value }}";

    private string AndIsValid => type.HasIsValid ? " && IsValid(value)" : "";

    private string DefaultFormat => _value.IsTime ? "\"O\"" : "null";

    private bool Has(ValueFeatures feature) => (type.Features & feature) != 0;

    public string Render(Quill quill)
    {
        if (type.Namespace.Length > 0)
        {
            quill.FileNamespace(type.Namespace);
        }

        var blocks = new Stack<Quill.BlockScope>();
        for (var i = 0; i < type.Types.Count; i++)
        {
            var last = i == type.Types.Count - 1;
            if (last && Has(ValueFeatures.Json))
            {
                quill.Line(Text($"[global::System.Text.Json.Serialization.@JsonConverter(typeof({Self}.ValueJsonConverter))]"));
            }

            var interfaces = last ? string.Join(", ", Interfaces()) : "";
            blocks.Push(quill.Block(Text(type.Types[i] + (interfaces.Length > 0 ? " : " + interfaces : ""))));
        }

        foreach (var member in Members())
        {
            quill.Lines(Text(member)).Padded();
        }

        while (blocks.Count > 0)
        {
            blocks.Pop().Dispose();
        }

        if (_helpers.Count > 0)
        {
            using (quill.Block("file static class ValueText"))
            {
                foreach (var helper in _helpers.OrderBy(static helper => helper, StringComparer.Ordinal))
                {
                    quill.Lines(Text(s_helperCode[helper])).Padded();
                }
            }
        }

        return quill.Inscribe();
    }

    private string Text(string code)
    {
        foreach (var name in type.Taken)
        {
            code = System.Text.RegularExpressions.Regex.Replace(code, @"\.@" + name + @"\b", "." + name);
        }

        return code;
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

    private IEnumerable<string> Members()
    {
        var members = Enumerable.Empty<(string Signature, string Code)>();
        if (Has(ValueFeatures.Equality))
        {
            members = members.Concat(Equality());
        }

        if (Has(ValueFeatures.Comparison))
        {
            members = members.Concat(Comparison());
        }

        if (Has(ValueFeatures.Parsing))
        {
            members = members.Concat(Parsing());
        }

        if (Has(ValueFeatures.Formatting))
        {
            members = members.Concat(Formatting());
        }

        foreach (var (signature, code) in members)
        {
            if (!_written.Contains(signature))
            {
                yield return code;
            }
        }

        if (Has(ValueFeatures.Json))
        {
            yield return Json();
        }
    }

    private IEnumerable<(string, string)> Equality()
    {
        var same = string.Join("\n    && ", type.Values.Select(static value =>
            $"global::System.Collections.Generic.@EqualityComparer<{value.Type}>.Default.Equals({value.Name}, other.{value.Name})"));
        yield return ($"Equals({FullName})", $"""
            /// <inheritdoc/>
            public bool Equals({Other} other) =>
                {(type.IsStruct ? "" : "other is not null\n    && ")}{same};
            """);
        yield return ("Equals(object)", $"""
            /// <inheritdoc/>
            public override bool Equals(object? obj) => obj is {Self} other && Equals(other);
            """);
        yield return ("GetHashCode()", type.Values.Count == 1
            ? $"""
              /// <inheritdoc/>
              public override int GetHashCode() => {(_value.IsNullable ? _value.Name + "?.GetHashCode() ?? 0" : _value.Name + ".GetHashCode()")};
              """
            : $$"""
              /// <inheritdoc/>
              public override int GetHashCode()
              {
                  unchecked
                  {
                      var hash = 17;
              {{string.Join("\n", type.Values.Select(static value =>
                  $"        hash = (hash * 31) + {(value.IsNullable ? $"({value.Name}?.GetHashCode() ?? 0)" : value.Name + ".GetHashCode()")};"))}}
                      return hash;
                  }
              }
              """);
        if (!_written.Any(static written => written.StartsWith("op_Equality(", StringComparison.Ordinal)))
        {
            yield return ("", $"""
                /// <summary>Whether both have the same value.</summary>
                public static bool operator ==({Other} left, {Other} right) => {(type.IsStruct ? "left.Equals(right)" : "left is null ? right is null : left.Equals(right)")};

                /// <summary>Whether the values differ.</summary>
                public static bool operator !=({Other} left, {Other} right) => !(left == right);
                """);
        }
    }

    private string FullName => (type.Namespace.Length > 0 ? type.Namespace + "." : "") + type.PathInNamespace;

    private IEnumerable<(string, string)> Comparison()
    {
        var steps = type.Values.Select(static value => value.IsText
            ? $"string.CompareOrdinal({value.Name}, other.{value.Name})"
            : $"global::System.Collections.Generic.@Comparer<{value.Type}>.Default.Compare({value.Name}, other.{value.Name})").ToArray();
        var body = new List<string>();
        if (!type.IsStruct)
        {
            body.Add("if (other is null)\n    {\n        return 1;\n    }\n");
        }

        for (var i = 0; i < steps.Length; i++)
        {
            body.Add(i == steps.Length - 1
                ? $"return {steps[i]};"
                : $"{(i == 0 ? "var " : "")}order = {steps[i]};\n    if (order != 0)\n    {{\n        return order;\n    }}\n");
        }

        yield return ($"CompareTo({FullName})", $$"""
            /// <inheritdoc/>
            public int CompareTo({{Other}} other)
            {
                {{string.Join("\n    ", body)}}
            }
            """);
        yield return ("CompareTo(object)", $$"""
            /// <inheritdoc/>
            public int CompareTo(object? obj) =>
                obj is null ? 1
                : obj is {{Self}} other ? CompareTo(other)
                : throw new global::System.@ArgumentException("Expected a value of type '{{Self}}'.", nameof(obj));
            """);
        if (!_written.Any(static written => written.StartsWith("op_LessThan", StringComparison.Ordinal)
            || written.StartsWith("op_GreaterThan", StringComparison.Ordinal)))
        {
            yield return ("", $"""
                /// <summary>Whether <paramref name="left"/> comes first.</summary>
                public static bool operator <({Other} left, {Other} right) => {(type.IsStruct ? "left.CompareTo(right) < 0" : "left is null ? right is not null : left.CompareTo(right) < 0")};

                /// <summary>Whether <paramref name="right"/> comes first.</summary>
                public static bool operator >({Other} left, {Other} right) => right < left;

                /// <summary>Whether <paramref name="left"/> comes first or both are equal.</summary>
                public static bool operator <=({Other} left, {Other} right) => !(right < left);

                /// <summary>Whether <paramref name="right"/> comes first or both are equal.</summary>
                public static bool operator >=({Other} left, {Other} right) => !(left < right);
                """);
        }
    }

    private IEnumerable<(string, string)> Parsing()
    {
        yield return ("Parse(string, System.IFormatProvider)", $$"""
            /// <inheritdoc/>
            public static {{Self}} Parse(string s, {{Provider}} provider)
            {
                if (s is null)
                {
                    throw new global::System.@ArgumentNullException(nameof(s));
                }

                return TryParse(s, provider, out var result)
                    ? result
                    : throw new global::System.@FormatException($"'{s}' is not a valid {{Self}}.");
            }
            """);
        yield return ($"TryParse(string, System.IFormatProvider, {FullName})", $$"""
            /// <inheritdoc/>
            public static bool TryParse(
                [global::System.Diagnostics.CodeAnalysis.@NotNullWhen(true)] string? s,
                {{Provider}} provider,
                [global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen(false)] out {{Self}} result)
            {
            {{(_value.IsText ? CreateIf("s is { } value") : CreateIf(TryParseValue("s", "TryParse")))}}
            }
            """);
        if (_value.Can(ValueAbilities.SpanParsable))
        {
            foreach (var found in SpanParsing("char", "s", _value.IsText
                ? "    var value = s.ToString();\n" + (type.HasIsValid ? CreateIf("IsValid(value)", complete: true) : $"    result = {Create};\n    return true;")
                : CreateIf(TryParseValue("s", "TryParseSpan"))))
            {
                yield return found;
            }
        }

        if (ParsesUtf8)
        {
            var direct = _value.Can(ValueAbilities.Utf8SpanParsable) && !_value.IsText;
            foreach (var found in SpanParsing("byte", "utf8Text", direct
                ? CreateIf(Helper("TryParseUtf8", $"{_value.Type}", "utf8Text"))
                : "    return " + Helper("TryParseUtf8AsText", Self, "utf8Text", "result") + ";"))
            {
                yield return found;
            }
        }
    }

    private IEnumerable<(string, string)> SpanParsing(string element, string parameter, string body)
    {
        yield return ($"Parse(System.ReadOnlySpan<{element}>, System.IFormatProvider)", $$"""
            /// <inheritdoc/>
            public static {{Self}} Parse(global::System.@ReadOnlySpan<{{element}}> {{parameter}}, {{Provider}} provider) =>
                TryParse({{parameter}}, provider, out var result)
                    ? result
                    : throw new global::System.@FormatException("The text is not a valid {{Self}}.");
            """);
        yield return ($"TryParse(System.ReadOnlySpan<{element}>, System.IFormatProvider, {FullName})", $$"""
            /// <inheritdoc/>
            public static bool TryParse(
                global::System.@ReadOnlySpan<{{element}}> {{parameter}},
                {{Provider}} provider,
                [global::System.Diagnostics.CodeAnalysis.@MaybeNullWhen(false)] out {{Self}} result)
            {
            {{body}}
            }
            """);
    }

    private string CreateIf(string condition, bool complete = false) => $$"""
            if ({{condition}}{{(complete ? "" : AndIsValid)}})
            {
                result = {{Create}};
                return true;
            }

            result = default;
            return false;
        """;

    // The usual parsing turns a UTC time into a local one.
    private string TryParseValue(string text, string helper, string provider = "provider") =>
        _value.Type == "global::System.@DateTime"
            ? $"{_value.Type}.TryParse({text}, {provider}, global::System.Globalization.@DateTimeStyles.RoundtripKind, out var value)"
            : Helper(helper, _value.Type, text, provider: provider);

    // Going through a type parameter also reaches interfaces that the value implements explicitly.
    private string Helper(string name, string typeName, string text, string result = "var value", string provider = "provider")
    {
        _helpers.Add(name);
        return $"ValueText.{name}{(result == "result" ? "" : $"<{typeName}>")}({text}, {provider}, out {result})";
    }

    private IEnumerable<(string, string)> Formatting()
    {
        yield return ("ToString()", $"""
            /// <summary>The value as text, the same in every culture.</summary>
            public override string ToString() => {(_value.IsText ? $"{_value.Name} ?? \"\"" : $"{_value.Name}{(_value.IsNullable ? "?" : "")}.ToString({DefaultFormat}, {Invariant}){(_value.IsNullable ? " ?? \"\"" : "")}")};
            """);
        yield return ("ToString(string, System.IFormatProvider)", $"""
            /// <inheritdoc/>
            public string ToString(string? format, {Provider} formatProvider) => {(_value.IsText ? "ToString()"
                : $"{_value.Name}{(_value.IsNullable ? "?" : "")}.ToString({(_value.IsTime ? "string.IsNullOrEmpty(format) ? \"O\" : format" : "format")}, formatProvider){(_value.IsNullable ? " ?? \"\"" : "")}")};
            """);
        var format = _value.IsTime ? "format.IsEmpty ? \"O\" : format" : "format";
        if (_value.Can(ValueAbilities.SpanFormattable))
        {
            yield return ("TryFormat(System.Span<char>, int, System.ReadOnlySpan<char>, System.IFormatProvider)",
                TryFormat("char", "destination", "charsWritten", _value.IsText
                    ? $$"""

                      {
                          var text = {{_value.Name}} ?? "";
                          var fits = text.Length <= destination.Length;
                          charsWritten = fits ? text.Length : 0;
                          if (fits)
                          {
                              text.CopyTo(destination);
                          }

                          return fits;
                      }
                      """
                    : FormatWith("TryFormat", "destination", "charsWritten")));
        }

        if (_value.Can(ValueAbilities.Utf8SpanFormattable))
        {
            yield return ("TryFormat(System.Span<byte>, int, System.ReadOnlySpan<char>, System.IFormatProvider)",
                TryFormat("byte", "utf8Destination", "bytesWritten", _value.IsText
                    ? $" =>\n    global::System.Text.@Encoding.UTF8.TryGetBytes({_value.Name} ?? \"\", utf8Destination, out bytesWritten);"
                    : FormatWith("TryFormatUtf8", "utf8Destination", "bytesWritten")));
        }

        string FormatWith(string helper, string destination, string written)
        {
            _helpers.Add(helper);
            return $" =>\n    ValueText.{helper}({_value.Name}, {destination}, out {written}, {format}, provider);";
        }

        static string TryFormat(string element, string destination, string written, string body) => $"""
            /// <inheritdoc/>
            public bool TryFormat(
                global::System.@Span<{element}> {destination},
                out int {written},
                global::System.@ReadOnlySpan<char> format,
                {Provider} provider){body}
            """;
    }

    private string Json()
    {
        const string options = "global::System.Text.Json.@JsonSerializerOptions options";
        const string typeInfo = "(global::System.Text.Json.Serialization.Metadata.@JsonTypeInfo<{0}>)options.GetTypeInfo(typeof({0}))";
        var info = string.Format(System.Globalization.CultureInfo.InvariantCulture, typeInfo, _value.Type.TrimEnd('?'));
        var bare = "value." + _value.Name;
        var read = _value.Json is { } method
            ? $"reader.Get{method}()"
            : $"global::System.Text.Json.@JsonSerializer.Deserialize(ref reader, {info})";
        var write = _value.Json switch
        {
            null => $"global::System.Text.Json.@JsonSerializer.Serialize(writer, {bare}, {info});",
            "Boolean" => $"writer.WriteBooleanValue({bare});",
            "String" or "Guid" or "DateTime" or "DateTimeOffset" => $"writer.WriteStringValue({bare});",
            _ => $"writer.WriteNumberValue({bare});",
        };
        var fail = $"throw new global::System.Text.Json.@JsonException(\"The value is not a valid {Self}.\");";
        var valid = type.HasIsValid
            ? $$"""

                    if (!IsValid(value))
                    {
                        {{fail}}
                    }

              """
            : "";
        // The default of a struct has no text, and has to survive being written and read.
        var nothing = _value.IsNullable
            ? $$"""

                    if (reader.TokenType == global::System.Text.Json.@JsonTokenType.Null)
                    {
                        return {{(type.IsStruct ? "default" : "null")}};
                    }

              """
            : "";
        var name = !_value.CanBeText
            ? ""
            : $$"""


                  /// <inheritdoc/>
                  public override {{Self}} ReadAsPropertyName(
                      ref global::System.Text.Json.@Utf8JsonReader reader, global::System.@Type typeToConvert, {{options}})
                  {
              {{(_value.IsText
                  ? $"        var value = reader.GetString()!;\n{valid.TrimStart('\n')}        return {Create};"
                  : $"        return {TryParseValue("reader.GetString()", "TryParse", Invariant)}{AndIsValid}\n            ? {Create}\n            : {fail}")}}
                  }

                  /// <inheritdoc/>
                  public override void WriteAsPropertyName(
                      global::System.Text.Json.@Utf8JsonWriter writer, {{Self}} value, {{options}}) =>
                      writer.WritePropertyName({{(_value.IsText ? bare : $"{bare}.ToString({DefaultFormat}, {Invariant})")}});
              """;
        return $$"""
            /// <summary>Reads and writes the value alone.</summary>
            public sealed class ValueJsonConverter : global::System.Text.Json.Serialization.@JsonConverter<{{Self}}>
            {
                /// <inheritdoc/>
                public override {{Other}} Read(
                    ref global::System.Text.Json.@Utf8JsonReader reader, global::System.@Type typeToConvert, {{options}})
                {
            {{nothing.TrimStart('\n')}}        var value = {{read}}{{(_value.IsNullable ? "!" : "")}};
            {{valid.TrimStart('\n')}}        return {{Create}};
                }

                /// <inheritdoc/>
                public override void Write(
                    global::System.Text.Json.@Utf8JsonWriter writer, {{Self}} value, {{options}}) =>
                    {{write}}{{name}}
            }
            """;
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
