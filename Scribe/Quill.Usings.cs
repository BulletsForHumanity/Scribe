using System.Text;

namespace Scribe;

public sealed partial class Quill
{
    // ── Usings (can be called at any point during building) ──────────────

    /// <summary>Add a using directive. Duplicates are ignored.</summary>
    public Quill Using(string ns)
    {
        _usings.Add(ns);
        return this;
    }

    /// <summary>Add multiple using directives. Duplicates are ignored.</summary>
    public Quill Usings(params string[] namespaces)
    {
        foreach (var ns in namespaces)
            _usings.Add(ns);

        return this;
    }

    // ── Type Aliases ─────────────────────────────────────────────────────

    /// <summary>
    ///     Register a <c>using</c> alias for a type. The alias name is auto-generated
    ///     from the namespace hierarchy (e.g. <c>Foo.Bar.Widget</c> → <c>BarWidget</c>).
    ///     Returns the alias name for use in interpolated strings.
    ///     <para>
    ///         Use this when two namespaces contain the same type name
    ///         and you need both in the same generated file:
    ///         <code>
    ///         var fw = q.Alias("Foo.Bar", "Widget");
    ///         var bw = q.Alias("Baz.Qux", "Widget");
    ///         q.Line($"{fw} a = default;");  // BarWidget a = default;
    ///         q.Line($"{bw} b = default;");  // QuxWidget b = default;
    ///         </code>
    ///     </para>
    ///     Calling with the same namespace + type again returns the previously assigned alias.
    /// </summary>
    /// <param name="ns">The full namespace (e.g. <c>"Foo.Bar"</c>).</param>
    /// <param name="typeName">The short type name (e.g. <c>"Widget"</c>).</param>
    /// <returns>The generated alias name.</returns>
    public string Alias(string ns, string typeName)
    {
        var fqn = ns + "." + typeName;
        if (_aliasLookup.TryGetValue(fqn, out var existing))
            return existing;

        var alias = GenerateAliasName(ns, typeName);
        _aliases[alias] = fqn;
        _aliasLookup[fqn] = alias;
        return alias;
    }

    /// <summary>
    ///     Register a <c>using</c> alias for a type with an explicit alias name.
    ///     Returns the alias name for use in interpolated strings.
    ///     <code>
    ///     var w = q.Alias("Foo.Bar", "Widget", "FooWidget");
    ///     q.Line($"{w} x = default;");  // FooWidget x = default;
    ///     // Inscribe emits: using FooWidget = Foo.Bar.Widget;
    ///     </code>
    /// </summary>
    /// <param name="ns">The full namespace (e.g. <c>"Foo.Bar"</c>).</param>
    /// <param name="typeName">The short type name (e.g. <c>"Widget"</c>).</param>
    /// <param name="aliasName">The explicit alias name to use.</param>
    /// <returns>The alias name (same as <paramref name="aliasName"/>).</returns>
    public string Alias(string ns, string typeName, string aliasName)
    {
        var fqn = ns + "." + typeName;
        _aliases[aliasName] = fqn;
        _aliasLookup[fqn] = aliasName;
        return aliasName;
    }

    /// <summary>Generate a unique alias name by walking up namespace segments.</summary>
    private string GenerateAliasName(string ns, string typeName)
    {
        var parts = ns.Split('.');
        for (var depth = 1; depth <= parts.Length; depth++)
        {
            var startIdx = Math.Max(0, parts.Length - depth);
            var prefix = string.Join("", parts, startIdx, parts.Length - startIdx);
            var candidate = prefix + typeName;
            if (!_aliases.ContainsKey(candidate))
                return candidate;
        }

        // Fallback: full namespace collapsed
        return ns.Replace(".", "") + typeName;
    }

    // ── Global Reference Resolution ─────────────────────────────────────

    private const string GlobalPrefix = "global::";

    /// <summary>
    ///     Replaces <c>global::Ns.Type</c> references in the body with short names
    ///     when <c>Ns</c> matches a namespace already registered via <see cref="Using"/>
    ///     or <see cref="Usings"/>. Unmatched <c>global::</c> references are left as-is.
    ///     Registered namespaces are tried longest-first (by segment count) so that
    ///     <c>System.Text.Json</c> is preferred over <c>System.Text</c>.
    /// </summary>
    /// <remarks>
    ///     A using directive does not import child namespaces, so a reference is shortened only
    ///     when the segment after <c>Ns</c> is a type. With just <c>System</c> registered,
    ///     <c>global::System.Text.Json.JsonSerializer</c> stays qualified. See
    ///     <see cref="IsTypeSegment"/> for how the two are told apart.
    /// </remarks>
    private void ResolveGlobalReferences()
    {
        if (_usings.Count == 0)
            return;

        var body = _body.ToString();
        if (body.IndexOf(GlobalPrefix, StringComparison.Ordinal) < 0)
            return;

        // Sort registered namespaces longest-first by segment count, then by length,
        // so "System.Text.Json.Serialization" is tried before "System.Text.Json".
        var orderedNamespaces = new List<string>(_usings.Count);
        foreach (var ns in _usings)
        {
            // Skip alias entries ("AliasName = Ns.Type") — they are not plain namespaces.
            if (ns.IndexOf('=') >= 0)
                continue;
            orderedNamespaces.Add(ns);
        }

        orderedNamespaces.Sort((a, b) =>
        {
            var aSeg = CountDots(a) + 1;
            var bSeg = CountDots(b) + 1;
            if (bSeg != aSeg)
                return bSeg.CompareTo(aSeg);
            return b.Length.CompareTo(a.Length);
        });

        // Every path referenced in full, e.g. "Ns.Type" from "global::Ns.Type x".
        var referencedPaths = new HashSet<string>(StringComparer.Ordinal);
        for (var at = NextReference(body, 0); at >= 0; at = NextReference(body, at + GlobalPrefix.Length))
            referencedPaths.Add(ReadPath(body, at + GlobalPrefix.Length));

        _body.Clear();
        var copied = 0;
        for (var at = NextReference(body, 0); at >= 0; at = NextReference(body, copied))
        {
            _body.Append(body, copied, at - copied);

            var pathStart = at + GlobalPrefix.Length;
            var path = ReadPath(body, pathStart);
            var covering = FindCoveringNamespace(path, orderedNamespaces, referencedPaths);
            if (covering is null)
                _body.Append(GlobalPrefix).Append(path);
            else
                _body.Append(path, covering.Length + 1, path.Length - covering.Length - 1);

            copied = pathStart + path.Length;
        }

        _body.Append(body, copied, body.Length - copied);
    }

    private static int NextReference(string body, int from) =>
        body.IndexOf(GlobalPrefix, from, StringComparison.Ordinal);

    /// <summary>Reads the dotted identifier path at <paramref name="start"/>, without a trailing dot.</summary>
    private static string ReadPath(string body, int start)
    {
        var end = start;
        while (end < body.Length)
        {
            if (IsIdentifierChar(body[end]))
                end++;
            else if (body[end] == '.' && end > start && end + 1 < body.Length && IsIdentifierChar(body[end + 1]))
                end += 2;
            else
                break;
        }

        return body.Substring(start, end - start);
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@';

    private string? FindCoveringNamespace(
        string path, List<string> orderedNamespaces, HashSet<string> referencedPaths)
    {
        foreach (var ns in orderedNamespaces)
        {
            if (path.Length <= ns.Length + 1
                || path[ns.Length] != '.'
                || !path.StartsWith(ns, StringComparison.Ordinal))
            {
                continue;
            }

            // "Ns.Type" with nothing after it: the last segment is the type.
            var segmentEnd = path.IndexOf('.', ns.Length + 1);
            if (segmentEnd < 0 || IsTypeSegment(ns, path.Substring(0, segmentEnd), referencedPaths))
                return ns;
        }

        return null;
    }

    /// <summary>
    ///     Decides whether <paramref name="candidate"/> (<paramref name="ns"/> plus one segment) is a
    ///     type, as in <c>global::System.Guid.Empty</c>, or a child namespace, as in
    ///     <c>global::System.Text.StringBuilder</c>. When neither can be shown, the answer is
    ///     <see langword="false"/>: a qualified reference always compiles.
    /// </summary>
    private bool IsTypeSegment(string ns, string candidate, HashSet<string> referencedPaths)
    {
        if (SystemNamespaces.Contains(candidate))
            return false;

        foreach (var registered in _usings)
        {
            if (registered.StartsWith(candidate, StringComparison.Ordinal)
                && (registered.Length == candidate.Length || registered[candidate.Length] == '.'))
            {
                return false;
            }
        }

        return ns == "System"
            || ns.StartsWith("System.", StringComparison.Ordinal)
            || referencedPaths.Contains(candidate);
    }

    private static int CountDots(string s)
    {
        var count = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '.')
                count++;
        }

        return count;
    }
}
