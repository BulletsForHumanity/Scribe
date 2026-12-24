using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;

namespace Scribe.Fixes;

/// <summary>
///     Edits of a declaration that leave comments where they are. Doc comments and indentation are the
///     leading trivia of a declaration's first token, so inserting or removing that token must hand the
///     trivia over to whichever token comes first afterwards.
/// </summary>
internal static class DeclarationEditing
{
    // The order people write modifiers in.
    private static readonly SyntaxKind[] s_modifierOrder =
    [
        SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword, SyntaxKind.ProtectedKeyword, SyntaxKind.InternalKeyword,
        SyntaxKind.FileKeyword, SyntaxKind.NewKeyword, SyntaxKind.StaticKeyword, SyntaxKind.VirtualKeyword,
        SyntaxKind.SealedKeyword, SyntaxKind.AbstractKeyword, SyntaxKind.OverrideKeyword, SyntaxKind.ReadOnlyKeyword,
        SyntaxKind.UnsafeKeyword, SyntaxKind.RequiredKeyword, SyntaxKind.VolatileKeyword, SyntaxKind.ExternKeyword,
        SyntaxKind.AsyncKeyword, SyntaxKind.RefKeyword, SyntaxKind.PartialKeyword,
    ];

    private static readonly SyntaxKind[] s_visibilities =
    [
        SyntaxKind.PublicKeyword, SyntaxKind.InternalKeyword, SyntaxKind.PrivateKeyword, SyntaxKind.ProtectedKeyword,
    ];

    public static MemberDeclarationSyntax AddModifier(this MemberDeclarationSyntax declaration, SyntaxKind modifier) =>
        declaration.Modifiers.Any(modifier) || !CanHave(declaration, modifier)
            ? declaration
            : declaration.EditModifiers(modifiers =>
            {
                modifiers = SyntaxFactory.TokenList(modifiers.Where(other => !Excludes(modifier, other.Kind())));
                var rank = Array.IndexOf(s_modifierOrder, modifier);
                var insertAt = modifiers.TakeWhile(other => Array.IndexOf(s_modifierOrder, other.Kind()) < rank).Count();
                return modifiers.Insert(insertAt, Token(modifier));
            });

    private static bool Excludes(SyntaxKind added, SyntaxKind present) => added switch
    {
        SyntaxKind.AbstractKeyword or SyntaxKind.StaticKeyword or SyntaxKind.VirtualKeyword => present == SyntaxKind.SealedKeyword,
        _ => false,
    };

    private static bool CanHave(MemberDeclarationSyntax declaration, SyntaxKind modifier) => declaration.Kind() switch
    {
        _ when modifier == SyntaxKind.PublicKeyword => true,
        SyntaxKind.EnumDeclaration or SyntaxKind.DelegateDeclaration => false,
        SyntaxKind.StructDeclaration or SyntaxKind.RecordStructDeclaration =>
            modifier is SyntaxKind.PartialKeyword or SyntaxKind.ReadOnlyKeyword,
        SyntaxKind.InterfaceDeclaration => modifier == SyntaxKind.PartialKeyword,
        SyntaxKind.RecordDeclaration => modifier is not (SyntaxKind.ReadOnlyKeyword or SyntaxKind.StaticKeyword),
        SyntaxKind.ClassDeclaration => modifier != SyntaxKind.ReadOnlyKeyword,
        _ => true,
    };

    public static MemberDeclarationSyntax RemoveModifier(this MemberDeclarationSyntax declaration, SyntaxKind modifier) =>
        declaration.Modifiers.Any(modifier)
            ? declaration.EditModifiers(modifiers =>
                SyntaxFactory.TokenList(modifiers.Where(other => !other.IsKind(modifier))))
            : declaration;

    public static MemberDeclarationSyntax SetVisibility(this MemberDeclarationSyntax declaration, string visibility)
    {
        var kind = SyntaxFacts.GetKeywordKind(visibility);
        return s_visibilities.Contains(kind)
            ? declaration.EditModifiers(modifiers => SyntaxFactory.TokenList(modifiers
                .Where(static modifier => !s_visibilities.Contains(modifier.Kind()) && !modifier.IsKind(SyntaxKind.FileKeyword))
                .Prepend(Token(kind))))
            : declaration;
    }

    private static MemberDeclarationSyntax EditModifiers(
        this MemberDeclarationSyntax declaration, Func<SyntaxTokenList, SyntaxTokenList> edit)
    {
        var leading = AfterAttributes(declaration).LeadingTrivia;
        var edited = WithLeading(declaration, SyntaxFactory.TriviaList());
        edited = edited.WithModifiers(edit(edited.Modifiers));
        return WithLeading(edited, leading);

        static MemberDeclarationSyntax WithLeading(MemberDeclarationSyntax node, SyntaxTriviaList trivia)
        {
            var first = AfterAttributes(node);
            return node.ReplaceToken(first, first.WithLeadingTrivia(trivia));
        }
    }

    private static SyntaxToken AfterAttributes(MemberDeclarationSyntax declaration) =>
        declaration.AttributeLists.Count == 0
            ? declaration.GetFirstToken()
            : declaration.AttributeLists.Last().GetLastToken().GetNextToken();

    private static SyntaxToken Token(SyntaxKind modifier) =>
        SyntaxFactory.Token(modifier).WithTrailingTrivia(SyntaxFactory.Space);

    /// <summary>Add an attribute list with <paramref name="text"/> in the brackets.</summary>
    public static MemberDeclarationSyntax AddAttribute(this MemberDeclarationSyntax declaration, string text)
    {
        // Parsed as part of a type, which is the only public way to parse an attribute.
        var list = SyntaxFactory.ParseMemberDeclaration("[" + text + "] class C;")!.AttributeLists[0]
            .WithoutTrivia()
            .ToShorten();
        var token = AfterAttributes(declaration);
        var indentation = token.LeadingTrivia.LastOrDefault() is var last && last.IsKind(SyntaxKind.WhitespaceTrivia)
            ? SyntaxFactory.TriviaList(last)
            : SyntaxFactory.TriviaList();
        list = list.WithTrailingTrivia(declaration.EndOfLine());
        if (declaration.AttributeLists.Count > 0)
        {
            return declaration.WithAttributeLists(declaration.AttributeLists.Add(list.WithLeadingTrivia(indentation)));
        }

        // The new list becomes the first token, so it takes over the doc comment.
        return declaration.ReplaceToken(token, token.WithLeadingTrivia(indentation))
            .WithAttributeLists(SyntaxFactory.SingletonList(list.WithLeadingTrivia(token.LeadingTrivia)));
    }

    public static MemberDeclarationSyntax RemoveAttribute(this MemberDeclarationSyntax declaration, string metadataName)
    {
        var name = Written(metadataName);
        return declaration.RemoveAttributes(attribute => Is(attribute.Name, name) || Is(attribute.Name, name + "Attribute"));
    }

    /// <summary>Remove exactly this attribute.</summary>
    public static MemberDeclarationSyntax RemoveAttribute(this MemberDeclarationSyntax declaration, AttributeSyntax attribute) =>
        declaration.RemoveAttributes(candidate => candidate == attribute);

    private static MemberDeclarationSyntax RemoveAttributes(
        this MemberDeclarationSyntax declaration, Func<AttributeSyntax, bool> remove)
    {
        var lists = declaration.AttributeLists
            .Select(list => list.WithAttributes(SyntaxFactory.SeparatedList(
                list.Attributes.Where(attribute => !remove(attribute)))))
            .ToList();
        return lists.Sum(static list => list.Attributes.Count) == declaration.AttributeLists.Sum(static list => list.Attributes.Count)
            ? declaration
            // Removing the first list would take the doc comment with it.
            : declaration
                .WithAttributeLists(SyntaxFactory.List(lists.Where(static list => list.Attributes.Count > 0)))
                .WithLeadingTrivia(declaration.GetLeadingTrivia());
    }

    /// <summary>Add a base type, to the front of the list for a base class.</summary>
    public static MemberDeclarationSyntax AddBase(this MemberDeclarationSyntax declaration, string text, bool first)
    {
        if (declaration is not TypeDeclarationSyntax type)
        {
            return declaration;
        }

        var added = SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName(text).ToShorten());
        if (type.BaseList is { } bases)
        {
            var separated = first
                ? bases.Types.Insert(0, added)
                : bases.Types.Replace(bases.Types.Last(), bases.Types.Last().WithoutTrailingTrivia())
                    .Add(added.WithTrailingTrivia(bases.Types.Last().GetTrailingTrivia()));
            return type.WithBaseList(bases.WithTypes(separated));
        }

        // The line break after the name moves behind the new list.
        var before = (type.ParameterList ?? (SyntaxNode?)type.TypeParameterList)?.GetLastToken() ?? type.Identifier;
        var trailing = before.TrailingTrivia;
        return ((TypeDeclarationSyntax)type.ReplaceToken(before, before.WithTrailingTrivia(SyntaxFactory.Space)))
            .WithBaseList(SyntaxFactory.BaseList(
                SyntaxFactory.Token(SyntaxKind.ColonToken).WithTrailingTrivia(SyntaxFactory.Space),
                SyntaxFactory.SingletonSeparatedList<BaseTypeSyntax>(added)).WithTrailingTrivia(trailing));
    }

    public static MemberDeclarationSyntax RemoveBase(this MemberDeclarationSyntax declaration, string metadataName)
    {
        if (declaration is not TypeDeclarationSyntax { BaseList: { } bases } type
            || bases.Types.FirstOrDefault(entry => Is(entry.Type, Written(metadataName))) is not { } match)
        {
            return declaration;
        }

        var remaining = bases.Types.Remove(match);
        return type.WithBaseList(remaining.Count == 0 ? null : bases.WithTypes(remaining));
    }

    /// <summary>Add a member to the end of a type, on a line of its own.</summary>
    public static MemberDeclarationSyntax AddMember(this MemberDeclarationSyntax declaration, MemberDeclarationSyntax member)
    {
        if (declaration is not TypeDeclarationSyntax type)
        {
            return declaration;
        }

        var line = declaration.EndOfLine();
        type = type.WithBraces(line);
        var leading = type.Members.Count == 0
            ? type.OpenBraceToken.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia) ? SyntaxFactory.TriviaList() : SyntaxFactory.TriviaList(line)
            : type.Members.Last().GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia)
                ? SyntaxFactory.TriviaList(line)
                : SyntaxFactory.TriviaList(line, line);
        return type
            .AddMembers(member
                .WithLeadingTrivia(leading.AddRange(member.GetLeadingTrivia().SkipWhile(static trivia =>
                    trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia))))
                .WithTrailingTrivia(line)
                .ToShorten())
            .WithAdditionalAnnotations(Formatter.Annotation);
    }

    // class C;
    private static TypeDeclarationSyntax WithBraces(this TypeDeclarationSyntax type, SyntaxTrivia line) =>
        !type.OpenBraceToken.IsMissing && !type.OpenBraceToken.IsKind(SyntaxKind.None)
            ? type
            : type
                .WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken).WithLeadingTrivia(line).WithTrailingTrivia(line))
                .WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken).WithTrailingTrivia(type.SemicolonToken.TrailingTrivia))
                .WithSemicolonToken(default);

    /// <summary>Add a public constructor without parameters, after the fields, or make the existing one public.</summary>
    public static MemberDeclarationSyntax AddConstructor(this MemberDeclarationSyntax declaration)
    {
        if (declaration is not TypeDeclarationSyntax type)
        {
            return declaration;
        }

        if (type.Members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(static made =>
            made.ParameterList.Parameters.Count == 0 && !made.Modifiers.Any(SyntaxKind.StaticKeyword)) is { } existing)
        {
            return type.ReplaceNode(existing, existing.SetVisibility("public"));
        }

        type = type.WithBraces(declaration.EndOfLine());
        var constructor = SyntaxFactory.ConstructorDeclaration(type.Identifier.WithoutTrivia())
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword))
            .WithBody(SyntaxFactory.Block());
        return type.WithMembers(type.Members.Insert(
            type.Members.TakeWhile(static member => member is FieldDeclarationSyntax).Count(),
            constructor.WithAdditionalAnnotations(Formatter.Annotation)));
    }

    /// <summary>Turn a class, struct or record into another kind of type, and drop the modifiers it can't have.</summary>
    /// <param name="declaration">The type.</param>
    /// <param name="keyword">The new kind. <c>record</c> and <c>value</c> keep a struct a struct and a record a record.</param>
    public static MemberDeclarationSyntax ChangeKind(this MemberDeclarationSyntax declaration, string keyword)
    {
        if (declaration is not TypeDeclarationSyntax type)
        {
            return declaration;
        }

        var isValue = type.IsKind(SyntaxKind.StructDeclaration) || type.IsKind(SyntaxKind.RecordStructDeclaration);
        var kind = keyword switch
        {
            "record" => isValue ? SyntaxKind.RecordStructDeclaration : SyntaxKind.RecordDeclaration,
            "value" => type is RecordDeclarationSyntax ? SyntaxKind.RecordStructDeclaration : SyntaxKind.StructDeclaration,
            "record struct" => SyntaxKind.RecordStructDeclaration,
            "class" => SyntaxKind.ClassDeclaration,
            "struct" => SyntaxKind.StructDeclaration,
            "interface" => SyntaxKind.InterfaceDeclaration,
            _ => SyntaxKind.None,
        };
        if (kind == SyntaxKind.None || type.IsKind(kind)
            || (kind == SyntaxKind.InterfaceDeclaration && type.ParameterList is not null))
        {
            return declaration;
        }

        foreach (var modifier in kind is SyntaxKind.StructDeclaration or SyntaxKind.RecordStructDeclaration
            ? [SyntaxKind.SealedKeyword, SyntaxKind.AbstractKeyword, SyntaxKind.StaticKeyword]
            : kind == SyntaxKind.InterfaceDeclaration
                ? [SyntaxKind.SealedKeyword, SyntaxKind.AbstractKeyword, SyntaxKind.StaticKeyword, SyntaxKind.ReadOnlyKeyword, SyntaxKind.RefKeyword]
                : new[] { SyntaxKind.ReadOnlyKeyword, SyntaxKind.RefKeyword })
        {
            type = (TypeDeclarationSyntax)type.RemoveModifier(modifier);
        }

        TypeDeclarationSyntax changed = kind switch
        {
            SyntaxKind.ClassDeclaration => SyntaxFactory.ClassDeclaration(type.Identifier),
            SyntaxKind.StructDeclaration => SyntaxFactory.StructDeclaration(type.Identifier),
            SyntaxKind.InterfaceDeclaration => SyntaxFactory.InterfaceDeclaration(type.Identifier),
            SyntaxKind.RecordDeclaration => SyntaxFactory.RecordDeclaration(kind, SyntaxFactory.Token(SyntaxKind.RecordKeyword), type.Identifier),
            _ => SyntaxFactory.RecordDeclaration(kind, SyntaxFactory.Token(SyntaxKind.RecordKeyword), type.Identifier)
                .WithClassOrStructKeyword(Token(SyntaxKind.StructKeyword)),
        };
        return type.CopyAnnotationsTo(changed
            .WithAttributeLists(type.AttributeLists)
            .WithModifiers(type.Modifiers)
            .WithKeyword(changed.Keyword.WithLeadingTrivia(type.Keyword.LeadingTrivia).WithTrailingTrivia(SyntaxFactory.Space))
            .WithTypeParameterList(type.TypeParameterList)
            .WithParameterList(type.ParameterList)
            .WithBaseList(type.BaseList)
            .WithConstraintClauses(type.ConstraintClauses)
            .WithOpenBraceToken(type.OpenBraceToken)
            .WithMembers(type.Members)
            .WithCloseBraceToken(type.CloseBraceToken)
            .WithSemicolonToken(type.SemicolonToken))!;
    }

    /// <summary>Parse one member, or return <see langword="null"/> when it isn't valid C#.</summary>
    public static MemberDeclarationSyntax? ParseMember(string text) =>
        SyntaxFactory.ParseMemberDeclaration(text) is { ContainsDiagnostics: false } member ? member : null;

    /// <summary>Let the editor shorten names and fix the layout.</summary>
    public static TNode ToShorten<TNode>(this TNode node)
        where TNode : SyntaxNode =>
        node.WithAdditionalAnnotations(Formatter.Annotation, Simplifier.Annotation);

    /// <summary>The line break that the file uses.</summary>
    public static SyntaxTrivia EndOfLine(this SyntaxNode node) =>
        node.SyntaxTree.GetRoot().DescendantTrivia().FirstOrDefault(static trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            is var line && line.IsKind(SyntaxKind.EndOfLineTrivia)
                ? line
                : SyntaxFactory.LineFeed;

    /// <summary>How code writes a metadata name.</summary>
    public static string Written(string metadataName)
    {
        const string suffix = "Attribute";
        var name = metadataName.Replace('+', '.');
        var arity = name.IndexOf('`');
        name = arity < 0 ? name : name.Substring(0, arity);
        return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)
            ? name.Substring(0, name.Length - suffix.Length)
            : name;
    }

    private static bool Is(TypeSyntax type, string name)
    {
        var written = type.WithoutTrivia().ToString();
        var arity = written.IndexOf('<');
        written = "." + (arity < 0 ? written : written.Substring(0, arity)).Replace("::", ".");
        return ("." + name).EndsWith(written, StringComparison.Ordinal)
            || written.EndsWith("." + name, StringComparison.Ordinal);
    }
}
