using System.Text;

namespace Scribe;

/// <summary>
///     Minimal template substitution: replaces <c>{{key}}</c> placeholders with values.
///     No control flow, no escaping, no nesting — for structural shells only.
///     Use variant templates + C# branching for conditional sections.
/// </summary>
public static class Template
{
    /// <summary>
    ///     Replace all <c>{{key}}</c> placeholders in <paramref name="template"/> with the corresponding values.
    ///     Placeholders inside a value, and placeholders without a value, are left as they are.
    /// </summary>
    public static string Apply(string template, params (string Key, string Value)[] parameters)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
        {
            values[key] = value;
        }

        return Apply(template, values);
    }

    /// <summary>
    ///     Replace all <c>{{key}}</c> placeholders using a dictionary.
    ///     Placeholders inside a value, and placeholders without a value, are left as they are.
    /// </summary>
    public static string Apply(string template, Dictionary<string, string> parameters)
    {
        var result = new StringBuilder(template.Length);
        var copied = 0;
        var open = template.IndexOf("{{", StringComparison.Ordinal);
        while (open >= 0)
        {
            var close = template.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                break;
            }

            // A brace before the placeholder, as in "{{{key}}}", or an unknown placeholder: try one character on.
            if (!parameters.TryGetValue(template.Substring(open + 2, close - open - 2), out var value))
            {
                open = template.IndexOf("{{", open + 1, StringComparison.Ordinal);
                continue;
            }

            result.Append(template, copied, open - copied).Append(value);
            copied = close + 2;
            open = template.IndexOf("{{", copied, StringComparison.Ordinal);
        }

        return result.Append(template, copied, template.Length - copied).ToString();
    }
}
