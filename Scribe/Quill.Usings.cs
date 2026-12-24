using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;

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

    // ── Type References ──────────────────────────────────────────────────

    private const string GlobalPrefix = "global::";

    /// <summary>
    ///     The code joins a namespace of the user, where a short name can mean something else than it does here.
    ///     Usings then go below the namespace, because there they win over the user's global usings. Without a
    ///     namespace nothing wins over those, so every name stays complete.
    /// </summary>
    /// <param name="names">Names that mean something of the user's where the code goes.</param>
    internal Quill InUserCode(EquatableArray<string> names)
    {
        _namesOfUser = names;
        return this;
    }

    /// <summary>
    ///     Shortens each marked type reference and adds the using it needs. The marker is an
    ///     <c>@</c> before the type name: <c>global::System.Net.Http.@HttpClient</c> becomes
    ///     <c>HttpClient</c>, with <c>using System.Net.Http;</c>.
    /// </summary>
    /// <remarks>
    ///     A reference keeps its full name, without the marker, when the short name could mean
    ///     something else in this file: see <see cref="FindShortenedNamespaces"/>. The same goes for
    ///     one inside a string literal. References without a marker are never changed. Before a C#
    ///     keyword the <c>@</c> is an ordinary escape, not a marker.
    /// </remarks>
    private void ResolveTypeReferences()
    {
        var body = _body.ToString();
        var references = FindMarkedReferences(body);
        if (references.Count == 0)
            return;

        var shortened = FindShortenedNamespaces(body, references);

        _body.Clear();
        var copied = 0;
        foreach (var reference in references)
        {
            var isShortened = !reference.InLiteral
                && shortened.TryGetValue(reference.Name, out var ns)
                && ns == reference.Namespace;

            // Both forms drop the marker. The short one drops the qualifier before it as well.
            _body.Append(body, copied, (isShortened ? reference.Start : reference.Marker) - copied);
            copied = reference.Marker + 1;

            if (isShortened)
                _usings.Add(reference.Namespace);
        }

        _body.Append(body, copied, body.Length - copied);
    }

    /// <summary>
    ///     Maps each short name that is safe to use to the namespace it comes from. Left out are
    ///     names marked in two namespaces, and names that are also an alias, a type declared in this
    ///     file, a segment of the file's namespace, or a name of the user's.
    /// </summary>
    private Dictionary<string, string> FindShortenedNamespaces(string body, List<TypeReference> references)
    {
        var namespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(_aliases.Keys, StringComparer.Ordinal);
        if (_namespace is not null)
            taken.UnionWith(_namespace.Split('.'));

        if (_namesOfUser is { } names)
        {
            if (string.IsNullOrEmpty(_namespace))
                return namespaces;

            taken.UnionWith(names);
        }

        foreach (Match declaration in TypeDeclaration.Matches(body))
            taken.Add(declaration.Groups[1].Value);

        foreach (var reference in references)
        {
            if (reference.InLiteral)
                continue;

            if (!namespaces.TryGetValue(reference.Name, out var ns))
                namespaces.Add(reference.Name, reference.Namespace);
            else if (ns != reference.Namespace)
                taken.Add(reference.Name);
        }

        foreach (var name in taken)
            namespaces.Remove(name);

        return namespaces;
    }

    // May also match prose in a comment, which only means that a name stays qualified.
    private static readonly Regex TypeDeclaration = new(
        @"\b(?:record\s+class|record\s+struct|record|class|struct|interface|enum)\s+@?(\w+)", RegexOptions.CultureInvariant);

    /// <summary>Finds each <c>global::</c> reference that has a marked type name.</summary>
    private static List<TypeReference> FindMarkedReferences(string body)
    {
        var references = new List<TypeReference>();
        var at = body.IndexOf(GlobalPrefix, StringComparison.Ordinal);
        if (at < 0)
            return references;

        var literals = CSharpLiterals.Find(body);
        var literal = 0;
        while (at >= 0)
        {
            while (literal < literals.Count && literals[literal].End <= at)
                literal++;

            var inLiteral = literal < literals.Count && literals[literal].Start <= at;
            if (ReadMarkedReference(body, at, inLiteral) is { } reference)
                references.Add(reference);

            at = body.IndexOf(GlobalPrefix, at + GlobalPrefix.Length, StringComparison.Ordinal);
        }

        return references;
    }

    /// <summary>Reads the reference at <paramref name="start"/>, or <see langword="null"/> when no name in it is marked.</summary>
    private static TypeReference? ReadMarkedReference(string body, int start, bool inLiteral)
    {
        var path = start + GlobalPrefix.Length;
        var segment = path;
        while (segment < body.Length)
        {
            var isEscaped = body[segment] == '@';
            var nameStart = isEscaped ? segment + 1 : segment;
            var end = nameStart;
            while (end < body.Length && SyntaxFacts.IsIdentifierPartCharacter(body[end]))
                end++;

            if (end == nameStart)
                return null;

            // A type in the global namespace has no using to add, so a marker there means nothing.
            var name = body.Substring(nameStart, end - nameStart);
            if (isEscaped && segment > path && !IsKeyword(name))
                return new TypeReference(start, segment, body.Substring(path, segment - 1 - path), name, inLiteral);

            if (end >= body.Length || body[end] != '.')
                return null;

            segment = end + 1;
        }

        return null;
    }

    private static bool IsKeyword(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
        || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None;

    /// <summary>A marked reference in the body.</summary>
    /// <param name="Start">Where <c>global::</c> starts.</param>
    /// <param name="Marker">Where the <c>@</c> is.</param>
    /// <param name="Namespace">The namespace, as in <c>System.Net.Http</c>.</param>
    /// <param name="Name">The type name, without the marker.</param>
    /// <param name="InLiteral">Whether the reference is the text of a string literal.</param>
    private readonly record struct TypeReference(
        int Start, int Marker, string Namespace, string Name, bool InLiteral);
}
