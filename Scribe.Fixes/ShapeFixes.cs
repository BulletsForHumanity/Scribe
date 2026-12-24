using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Fixes;

/// <summary>Finds the fix for a diagnostic of one set of rules.</summary>
internal sealed class ShapeFixes
{
    /// <summary>The compiler's error for a name that doesn't exist.</summary>
    public const string MissingType = "CS0246";

    private static readonly Dictionary<FixKind, IShapeFix> s_fixes = new()
    {
        [FixKind.AddPartialModifier] = Add(SyntaxKind.PartialKeyword),
        [FixKind.AddSealedModifier] = Add(SyntaxKind.SealedKeyword),
        [FixKind.AddAbstractModifier] = Add(SyntaxKind.AbstractKeyword),
        [FixKind.AddStaticModifier] = Add(SyntaxKind.StaticKeyword),
        [FixKind.AddReadOnlyModifier] = Add(SyntaxKind.ReadOnlyKeyword),
        [FixKind.AddRequiredModifier] = Add(SyntaxKind.RequiredKeyword),
        [FixKind.AddVirtualModifier] = Add(SyntaxKind.VirtualKeyword),
        [FixKind.RemovePartialModifier] = Remove(SyntaxKind.PartialKeyword),
        [FixKind.RemoveSealedModifier] = Remove(SyntaxKind.SealedKeyword),
        [FixKind.RemoveAbstractModifier] = Remove(SyntaxKind.AbstractKeyword),
        [FixKind.RemoveStaticModifier] = Remove(SyntaxKind.StaticKeyword),
        [FixKind.RemoveReadOnlyModifier] = Remove(SyntaxKind.ReadOnlyKeyword),
        [FixKind.RemoveRequiredModifier] = Remove(SyntaxKind.RequiredKeyword),
        [FixKind.RemoveVirtualModifier] = Remove(SyntaxKind.VirtualKeyword),
        [FixKind.SetVisibility] = With("visibility", static name => $"Make '{name}'",
            static (declaration, name) => declaration.SetVisibility(name)),
        [FixKind.ChangeKind] = With("keyword", static name => name == "value" ? "Change to a value type" : $"Change to '{name}'",
            static (declaration, name) => declaration.ChangeKind(name)),
        [FixKind.AddAttribute] = With("attribute", static name => $"Add '[{DeclarationEditing.Written(name)}]'",
            static (declaration, name) => name.Contains('`') ? declaration : declaration.AddAttribute(DeclarationEditing.Written(name))),
        [FixKind.RemoveAttribute] = With("attribute", static name => $"Remove '[{DeclarationEditing.Written(name)}]'",
            static (declaration, name) => declaration.RemoveAttribute(name)),
        [FixKind.AddInterfaceToBaseList] = With("interface", static name => $"Implement '{name}'",
            static (declaration, name) => name.Contains('`') ? declaration : declaration.AddBase(name.Replace('+', '.'), first: false)),
        [FixKind.AddBaseClass] = With("baseClass", static name => $"Extend '{name}'",
            static (declaration, name) => name.Contains('`') ? declaration : declaration.AddBase(name.Replace('+', '.'), first: true)),
        [FixKind.RemoveFromBaseList] = new DeclarationFix(
            static diagnostic => Value(diagnostic, "interface", "baseClass") is { } name ? $"Remove '{name}'" : null,
            static (declaration, diagnostic) => declaration.RemoveBase(Value(diagnostic, "interface", "baseClass")!)),
        [FixKind.AddParameterlessConstructor] = new DeclarationFix(
            static _ => "Add public parameterless constructor", static (declaration, _) => declaration.AddConstructor()),
        [FixKind.AddMissing] = new AddMissingFix(),
        [FixKind.NestInside] = new NestInsideFix(),
        [FixKind.RenameTo] = new RenameFix(),
        [FixKind.RemoveRepeated] = new RemoveRepeatedFix(first: false),
    };

    private static readonly RemoveRepeatedFix s_removeFirst = new(first: true);

    private readonly Dictionary<string, IShapeCustomFix> _customFixes = new(StringComparer.Ordinal);
    private readonly CreateTypeFix _createType;

    public ShapeFixes(RuleSource rules, (string Tag, IShapeCustomFix Fix)[] customFixes)
    {
        foreach (var (tag, fix) in customFixes)
        {
            if (string.IsNullOrEmpty(tag) || fix is null)
            {
                throw new ArgumentException("A custom fix needs a tag and must not be null.", nameof(customFixes));
            }

            _customFixes.Add(tag, fix);
        }

        _createType = new CreateTypeFix(rules, this);
        var ids = rules.Definitions.SelectMany(static shape => shape.CheckIds)
            .Concat(rules.Usages.SelectMany(static usage => usage.Checks).Select(static check => check.Descriptor.Id));
        Ids = (rules.Expects.Any() ? ids.Append(MissingType) : ids).Distinct().ToImmutableArray();
    }

    /// <summary>IDs of every diagnostic that may have a fix.</summary>
    public ImmutableArray<string> Ids { get; }

    /// <summary>The fix for <paramref name="diagnostic"/>, and a key that groups it with others for Fix All.</summary>
    public (IShapeFix Fix, string Key)? For(Diagnostic diagnostic)
    {
        if (diagnostic.Id == MissingType)
        {
            return (_createType, nameof(FixKind.CreateType));
        }

        if (!Enum.TryParse<FixKind>(Value(diagnostic, "fixKind"), out var kind))
        {
            return null;
        }

        return kind switch
        {
            FixKind.Custom => Value(diagnostic, "customFixTag") is { } tag && _customFixes.TryGetValue(tag, out var custom)
                ? (new CustomFix(custom), "Custom:" + tag)
                : null,
            FixKind.CreateType => (_createType, kind.ToString()),
            _ => s_fixes.TryGetValue(kind, out var fix) ? (fix, kind.ToString()) : null,
        };
    }

    /// <summary>Every fix to choose from. The one that <see cref="For"/> returns comes first.</summary>
    public IEnumerable<(IShapeFix Fix, string Key)> AllFor(Diagnostic diagnostic)
    {
        if (For(diagnostic) is not { } usual)
        {
            yield break;
        }

        yield return usual;
        if (usual.Fix is RemoveRepeatedFix)
        {
            yield return (s_removeFirst, "RemoveFirst");
        }
    }

    public static string? Value(Diagnostic diagnostic, params string[] keys) =>
        keys.Select(key => diagnostic.Properties.TryGetValue(key, out var value) ? value : null)
            .FirstOrDefault(static value => !string.IsNullOrEmpty(value));

    private static DeclarationFix Add(SyntaxKind modifier) =>
        new(_ => $"Add '{SyntaxFacts.GetText(modifier)}' modifier", (declaration, _) => declaration.AddModifier(modifier));

    private static DeclarationFix Remove(SyntaxKind modifier) =>
        new(_ => $"Remove '{SyntaxFacts.GetText(modifier)}' modifier", (declaration, _) => declaration.RemoveModifier(modifier));

    private static DeclarationFix With(
        string key,
        Func<string, string> title,
        Func<MemberDeclarationSyntax, string, MemberDeclarationSyntax> edit) =>
        new(
            diagnostic => Value(diagnostic, key) is { } value ? title(value) : null,
            (declaration, diagnostic) => edit(declaration, Value(diagnostic, key)!));

    private sealed class CustomFix(IShapeCustomFix fix) : IShapeFix
    {
        public string Title(Diagnostic diagnostic, SyntaxNode node) => fix.Title(diagnostic);

        public Task<Solution> FixAsync(Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct) =>
            fix.FixAsync(document, node, diagnostic, ct);
    }
}
