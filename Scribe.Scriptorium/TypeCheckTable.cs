namespace Scribe.Scriptorium;

/// <summary>The argument a generated check takes besides its <c>DiagnosticSpec</c>.</summary>
internal enum CheckArgument
{
    None,
    Interface,
    Attribute,
    BaseClass,
    NamePattern,
    NamespacePattern,
    Type,
}

/// <summary>One <c>Must*</c> check, as a row of <see cref="TypeCheckTable"/> or <see cref="MemberCheckTable"/>.</summary>
/// <param name="Name">Method name. <c>Must</c> or <c>MustNot</c> prefix required.</param>
/// <param name="Id">Default diagnostic ID.</param>
/// <param name="Title">Default diagnostic title.</param>
/// <param name="Message">
///     Default message. <c>{0}</c> is the type name; the argument, if any, comes last.
/// </param>
/// <param name="Squiggle">Default <c>SquiggleAt</c> member.</param>
/// <param name="Fix">Default <c>FixKind</c> member.</param>
/// <param name="Predicate">
///     C# expression that is <see langword="true"/> when the type passes. It can use
///     <c>sym</c>, <c>comp</c>, <c>ct</c>, <c>name</c> (metadata name) and <c>regex</c>.
/// </param>
/// <param name="Doc">XML doc of the method.</param>
/// <param name="GenericDoc">XML doc of the type-parameter overload, if the check has one.</param>
/// <param name="Argument">Kind of argument the check takes.</param>
/// <param name="Severity">Default <c>DiagnosticSeverity</c> member.</param>
/// <param name="Visibility">Keyword passed to the <c>SetVisibility</c> fix.</param>
/// <param name="Keyword">Kind of type for the <c>ChangeKind</c> fix. <c>value</c> keeps a record a record.</param>
internal sealed record TypeCheck(
    string Name,
    string Id,
    string Title,
    string Message,
    string Squiggle,
    string Fix,
    string Predicate,
    string Doc,
    string? GenericDoc = null,
    CheckArgument Argument = CheckArgument.None,
    string Severity = "Error",
    string? Visibility = null,
    string? Keyword = null)
{
    /// <summary>The classes that get the check.</summary>
    public string[] On { get; init; } = ["TypeShape"];
}

/// <summary>
///     Every <c>Must*</c> check on <c>TypeShape</c>. Add a row here to add a check: its
///     <c>Should*</c> and <c>Could*</c> variants come with it.
/// </summary>
internal static class TypeCheckTable
{
    public static readonly TypeCheck[] Rows =
    [
        new("MustBePartial", "SCRIBE001", "Type must be partial",
            "Type '{0}' must be declared 'partial'",
            Squiggle: "TypeKeyword", Fix: "AddPartialModifier",
            Predicate: "IsPartial(sym, ct)",
            Doc: "<summary>Require the type to be declared <c>partial</c>.</summary>"),
        new("MustNotBePartial", "SCRIBE002", "Type must not be partial",
            "Type '{0}' must not be declared 'partial'",
            Squiggle: "ModifierList", Fix: "RemovePartialModifier",
            Predicate: "!IsPartial(sym, ct)",
            Doc: "<summary>Forbid the <c>partial</c> modifier on the type.</summary>"),
        new("MustHaveAttribute", "SCRIBE003", "Type must have required attribute",
            "Type '{0}' must be annotated with '[{1}]'",
            Squiggle: "Identifier", Fix: "AddAttribute",
            Predicate: "MetadataName.HasAttribute(sym, name)",
            Argument: CheckArgument.Attribute,
            Doc: """
            <summary>
                Require the type to carry the attribute named by <paramref name="metadataName"/>.
                To look only at types that already carry an attribute, use
                <see cref="WithAttribute(string)"/>.
            </summary>
            """,
            GenericDoc: """
            <summary>
                Require the type to carry attribute <typeparamref name="T"/>. To look only at
                types that already carry an attribute, use <see cref="WithAttribute{T}"/>.
            </summary>
            """),
        new("MustNotHaveAttribute", "SCRIBE004", "Type must not carry forbidden attribute",
            "Type '{0}' must not be annotated with '[{1}]'",
            Squiggle: "AttributeList", Fix: "RemoveAttribute",
            Predicate: "!MetadataName.HasAttribute(sym, name)",
            Argument: CheckArgument.Attribute,
            Doc: "<summary>Forbid the attribute named by <paramref name=\"metadataName\"/>.</summary>",
            GenericDoc: "<summary>Forbid attribute <typeparamref name=\"T\"/> on the type.</summary>"),
        new("MustBeSealed", "SCRIBE005", "Type must be sealed",
            "Type '{0}' must be declared 'sealed'",
            Squiggle: "TypeKeyword", Fix: "AddSealedModifier",
            Predicate: "sym.IsSealed || sym.IsAbstract || sym.IsValueType || sym.IsStatic",
            Doc: "<summary>Require the type to be declared <c>sealed</c>. Interfaces, abstract classes, static classes and structs pass, because they can't be.</summary>"),
        new("MustNotBeSealed", "SCRIBE006", "Type must not be sealed",
            "Type '{0}' must not be declared 'sealed'",
            Squiggle: "ModifierList", Fix: "RemoveSealedModifier",
            Predicate: "!sym.IsSealed || sym.IsValueType || sym.IsStatic || sym.TypeKind == TypeKind.Delegate",
            Doc: "<summary>Forbid the <c>sealed</c> modifier on the type.</summary>"),
        new("MustImplement", "SCRIBE007", "Type must implement required interface",
            "Type '{0}' must implement '{1}'",
            Squiggle: "BaseList", Fix: "AddInterfaceToBaseList",
            Predicate: "Implements(sym, comp, name) != false",
            Argument: CheckArgument.Interface,
            Doc: "<summary>Require the type to implement the interface named by <paramref name=\"metadataName\"/>.</summary>",
            GenericDoc: """
            <summary>
                Require the type to implement <typeparamref name="T"/>. For a generic interface,
                any construction of it satisfies the check.
            </summary>
            """),
        new("MustNotImplement", "SCRIBE008", "Type must not implement forbidden interface",
            "Type '{0}' must not implement '{1}'",
            Squiggle: "BaseList", Fix: "RemoveFromBaseList",
            Predicate: "Implements(sym, comp, name) != true",
            Argument: CheckArgument.Interface,
            Doc: """
            <summary>
                Forbid implementation of the interface named by <paramref name="metadataName"/>.
            </summary>
            """,
            GenericDoc: "<summary>Forbid implementation of interface <typeparamref name=\"T\"/>.</summary>"),
        new("MustDeriveFrom", "SCRIBE009", "Type must derive from required base class",
            "Type '{0}' must derive from '{1}'",
            Squiggle: "BaseList", Fix: "AddBaseClass",
            Predicate: "Extends(sym, comp, name) != false",
            Argument: CheckArgument.BaseClass,
            Doc: """
            <summary>
                Require the type to derive from the base class named by <paramref name="metadataName"/>.
            </summary>
            """,
            GenericDoc: """
            <summary>
                Require the type to derive from the base class <typeparamref name="T"/>.
                Interfaces use <see cref="MustImplement{T}(DiagnosticSpec?)"/> instead.
            </summary>
            """),
        new("MustNotDeriveFrom", "SCRIBE010", "Type must not derive from forbidden base class",
            "Type '{0}' must not derive from '{1}'",
            Squiggle: "BaseList", Fix: "RemoveFromBaseList",
            Predicate: "Extends(sym, comp, name) != true",
            Argument: CheckArgument.BaseClass,
            Doc: "<summary>Forbid the type from deriving from the base class named by <paramref name=\"metadataName\"/>.</summary>",
            GenericDoc: "<summary>Forbid the type from deriving from <typeparamref name=\"T\"/>.</summary>"),
        new("MustBePublic", "SCRIBE011", "Type must be public",
            "Type '{0}' must be declared 'public'",
            Squiggle: "ModifierList", Fix: "SetVisibility",
            Predicate: "sym.DeclaredAccessibility == Accessibility.Public",
            Visibility: "public",
            Doc: "<summary>Require the type to be declared <c>public</c>.</summary>"),
        new("MustNotBePublic", "SCRIBE012", "Type must not be public",
            "Type '{0}' must not be declared 'public'",
            Squiggle: "ModifierList", Fix: "None",
            Predicate: "sym.DeclaredAccessibility != Accessibility.Public",
            Doc: "<summary>Forbid the <c>public</c> visibility modifier on the type.</summary>"),
        new("MustBeInternal", "SCRIBE013", "Type must be internal",
            "Type '{0}' must be declared 'internal'",
            Squiggle: "ModifierList", Fix: "SetVisibility",
            Predicate: "sym.DeclaredAccessibility == Accessibility.Internal",
            Visibility: "internal",
            Doc: "<summary>Require the type to be declared <c>internal</c>.</summary>"),
        new("MustNotBeInternal", "SCRIBE014", "Type must not be internal",
            "Type '{0}' must not be declared 'internal'",
            Squiggle: "ModifierList", Fix: "None",
            Predicate: "sym.DeclaredAccessibility != Accessibility.Internal",
            Doc: "<summary>Forbid the <c>internal</c> visibility modifier on the type.</summary>"),
        new("MustBeAbstract", "SCRIBE015", "Type must be abstract",
            "Type '{0}' must be declared 'abstract'",
            Squiggle: "TypeKeyword", Fix: "AddAbstractModifier",
            Predicate: "sym.IsAbstract",
            Doc: "<summary>Require the type to be declared <c>abstract</c>.</summary>"),
        new("MustNotBeAbstract", "SCRIBE016", "Type must not be abstract",
            "Type '{0}' must not be declared 'abstract'",
            Squiggle: "ModifierList", Fix: "RemoveAbstractModifier",
            Predicate: "!sym.IsAbstract",
            Doc: "<summary>Forbid the <c>abstract</c> modifier on the type.</summary>"),
        new("MustBeStatic", "SCRIBE017", "Type must be static",
            "Type '{0}' must be declared 'static'",
            Squiggle: "TypeKeyword", Fix: "AddStaticModifier",
            Predicate: "sym.IsStatic",
            Doc: "<summary>Require the type to be declared <c>static</c>.</summary>"),
        new("MustNotBeStatic", "SCRIBE018", "Type must not be static",
            "Type '{0}' must not be declared 'static'",
            Squiggle: "ModifierList", Fix: "RemoveStaticModifier",
            Predicate: "!sym.IsStatic",
            Doc: "<summary>Forbid the <c>static</c> modifier on the type.</summary>"),
        new("MustBeRecord", "SCRIBE019", "Type must be a record",
            "Type '{0}' must be declared as a 'record'",
            Squiggle: "TypeKeyword", Fix: "ChangeKind", Keyword: "record",
            Predicate: "sym.IsRecord",
            Doc: "<summary>Require the type to be a <c>record</c> (class-record or record-struct).</summary>"),
        new("MustNotBeRecord", "SCRIBE020", "Type must not be a record",
            "Type '{0}' must not be declared as a 'record'",
            Squiggle: "TypeKeyword", Fix: "None",
            Predicate: "!sym.IsRecord",
            Doc: "<summary>Forbid the <c>record</c> keyword on the type.</summary>"),
        new("MustBeValueType", "SCRIBE021", "Type must be a value type",
            "Type '{0}' must be a value type",
            Squiggle: "TypeKeyword", Fix: "ChangeKind", Keyword: "value",
            Predicate: "sym.IsValueType",
            Doc: "<summary>Require the type to be a value type (<c>struct</c> or <c>record struct</c>).</summary>"),
        new("MustNotBeValueType", "SCRIBE022", "Type must not be a value type",
            "Type '{0}' must not be a value type",
            Squiggle: "TypeKeyword", Fix: "None",
            Predicate: "!sym.IsValueType",
            Doc: "<summary>Forbid the type from being a value type.</summary>"),
        new("MustBeGeneric", "SCRIBE023", "Type must be generic",
            "Type '{0}' must declare at least one generic type parameter",
            Squiggle: "Identifier", Fix: "None",
            Predicate: "sym.IsGenericType",
            Doc: "<summary>Require the type to declare at least one generic type parameter.</summary>"),
        new("MustNotBeGeneric", "SCRIBE024", "Type must not be generic",
            "Type '{0}' must not declare generic type parameters",
            Squiggle: "Identifier", Fix: "None",
            Predicate: "!sym.IsGenericType",
            Doc: "<summary>Forbid generic type parameters on the type.</summary>"),
        new("MustBePrivate", "SCRIBE025", "Type must be private",
            "Type '{0}' must be declared 'private'",
            Squiggle: "ModifierList", Fix: "SetVisibility",
            Predicate: "sym.DeclaredAccessibility == Accessibility.Private",
            Visibility: "private",
            Doc: """
            <summary>
                Require a nested type to be declared <c>private</c>. Top-level types cannot be
                <c>private</c> — use <c>MustBeInternal</c> for that case.
            </summary>
            """),
        new("MustNotBePrivate", "SCRIBE026", "Type must not be private",
            "Type '{0}' must not be declared 'private'",
            Squiggle: "ModifierList", Fix: "None",
            Predicate: "sym.DeclaredAccessibility != Accessibility.Private",
            Doc: "<summary>Forbid the <c>private</c> visibility modifier on the type.</summary>"),
        new("MustBeInNamespace", "SCRIBE027", "Type's namespace must match required pattern",
            "Type '{0}' is in namespace '{1}' which does not match pattern '{2}'",
            Squiggle: "ContainingNamespace", Fix: "None",
            Predicate: "regex.IsMatch(sym.ContainingNamespace?.ToDisplayString() ?? string.Empty)",
            Argument: CheckArgument.NamespacePattern,
            Doc: """
            <summary>
                Require the type's containing namespace to match <paramref name="pattern"/>
                as a regular expression. No auto-fix is offered — moving a file is outside
                Scribe's automation surface.
            </summary>
            """),
        new("MustNotBeInNamespace", "SCRIBE028", "Type must not be in forbidden namespace",
            "Type '{0}' is in namespace '{1}' which matches forbidden pattern '{2}'",
            Squiggle: "ContainingNamespace", Fix: "None",
            Predicate: "!regex.IsMatch(sym.ContainingNamespace?.ToDisplayString() ?? string.Empty)",
            Argument: CheckArgument.NamespacePattern,
            Doc: """
            <summary>
                Forbid the type's containing namespace from matching <paramref name="pattern"/>.
                No auto-fix — moving a file is outside Scribe's automation surface.
            </summary>
            """),
        new("MustBeNamed", "SCRIBE029", "Type name must match required pattern",
            "Type '{0}' name does not match pattern '{1}'",
            Squiggle: "Identifier", Fix: "None",
            Predicate: "regex.IsMatch(sym.Name)",
            Argument: CheckArgument.NamePattern,
            Doc: """
            <summary>
                Require the type's <see cref="ISymbol.Name"/> to match <paramref name="pattern"/>
                as a regular expression. No auto-fix is offered by default — a regex pattern
                does not uniquely identify a target name; override via
                <see cref="DiagnosticSpec"/> with a concrete <see cref="FixSpec"/> to supply one.
            </summary>
            """),
        new("MustNotBeNamed", "SCRIBE030", "Type name must not match forbidden pattern",
            "Type '{0}' name matches forbidden pattern '{1}'",
            Squiggle: "Identifier", Fix: "None",
            Predicate: "!regex.IsMatch(sym.Name)",
            Argument: CheckArgument.NamePattern,
            Doc: """
            <summary>
                Forbid the type's <see cref="ISymbol.Name"/> from matching <paramref name="pattern"/>.
                No auto-fix — renaming is a cross-file operation outside Scribe's automation surface.
            </summary>
            """),
        new("MustHaveParameterlessConstructor", "SCRIBE031", "Type must have a public parameterless constructor",
            "Type '{0}' must declare a public parameterless constructor",
            Squiggle: "Identifier", Fix: "AddParameterlessConstructor",
            Predicate: "HasPublicParameterlessCtor(sym)",
            Doc: """
            <summary>
                Require a public parameterless constructor. Satisfied by the implicit
                default constructor on classes with no other instance constructors; for
                value types the default ctor is always present. Primary constructors on
                records and structs are not considered parameterless.
            </summary>
            """),
        new("MustBeRecordStruct", "SCRIBE032", "Type must be a record struct",
            "Type '{0}' must be declared as 'record struct'",
            Squiggle: "TypeKeyword", Fix: "ChangeKind", Keyword: "record struct",
            Predicate: "sym.IsRecord && sym.IsValueType",
            Doc: """
            <summary>
                Require the type to be a <c>record struct</c>. Fires a single diagnostic
                when the declaration is any other kind (class, record class, plain struct).
            </summary>
            """),
        new("MustBeReadOnly", "SCRIBE033", "Type must be readonly",
            "Type '{0}' must be declared 'readonly'",
            Squiggle: "Identifier", Fix: "AddReadOnlyModifier",
            Predicate: "!sym.IsValueType || sym.IsReadOnly",
            Severity: "Warning",
            Doc: """
            <summary>
                Require the type to be declared <c>readonly</c>. Vacuously satisfied for
                reference types — the <c>readonly</c> modifier is a value-type concept, so
                non-value-types pass this check. Pair with <c>MustBeValueType</c>
                or a kind filter if you want a non-struct to also be rejected.
            </summary>
            """),
        new("MustNotBeNested", "SCRIBE034", "Type must not be nested",
            "Type '{0}' must be declared at the top level, not nested inside another type",
            Squiggle: "Identifier", Fix: "None",
            Predicate: "sym.ContainingType is null",
            Doc: """
            <summary>
                Forbid the type from being nested inside another type. No auto-fix —
                moving a declaration out of its containing type has too many user-level
                consequences (accessibility, references, file layout) for Scribe to
                automate.
            </summary>
            """),
        new("MustBeClass", "SCRIBE035", "Type must be a class",
            "Type '{0}' must be a class",
            Squiggle: "TypeKeyword", Fix: "ChangeKind", Keyword: "class",
            Predicate: "TypeKindFacts.KindOf(sym) == TypeKinds.Class",
            Doc: "<summary>Require the type to be a <c>class</c>. A record is reported.</summary>"),
        new("MustBeStruct", "SCRIBE036", "Type must be a struct",
            "Type '{0}' must be a struct",
            Squiggle: "TypeKeyword", Fix: "ChangeKind", Keyword: "struct",
            Predicate: "TypeKindFacts.KindOf(sym) == TypeKinds.Struct",
            Doc: "<summary>Require the type to be a <c>struct</c>. A record struct is reported.</summary>"),
        new("MustBeInterface", "SCRIBE037", "Type must be an interface",
            "Type '{0}' must be an interface",
            Squiggle: "TypeKeyword", Fix: "ChangeKind", Keyword: "interface",
            Predicate: "TypeKindFacts.KindOf(sym) == TypeKinds.Interface",
            Doc: "<summary>Require the type to be an <c>interface</c>.</summary>"),
        new("MustBeRefStruct", "SCRIBE041", "Type must be a ref struct",
            "Type '{0}' must be a 'ref struct'",
            Squiggle: "TypeKeyword", Fix: "None",
            Predicate: "sym.IsRefLikeType",
            Doc: "<summary>Require a <c>ref struct</c>, which can only live on the stack.</summary>"),
        new("MustNotBeRefStruct", "SCRIBE042", "Type must not be a ref struct",
            "Type '{0}' must not be a 'ref struct'",
            Squiggle: "TypeKeyword", Fix: "None",
            Predicate: "!sym.IsRefLikeType",
            Doc: "<summary>Forbid <c>ref struct</c>.</summary>"),
        new("MustBeFileLocal", "SCRIBE043", "Type must be file-local",
            "Type '{0}' must be declared 'file'",
            Squiggle: "Identifier", Fix: "None",
            Predicate: "sym.IsFileLocal",
            Doc: "<summary>Require the <c>file</c> modifier, which hides the type from other files.</summary>"),
        new("MustNotBeFileLocal", "SCRIBE044", "Type must not be file-local",
            "Type '{0}' must not be declared 'file'",
            Squiggle: "ModifierList", Fix: "None",
            Predicate: "!sym.IsFileLocal",
            Doc: "<summary>Forbid the <c>file</c> modifier.</summary>"),
        new("MustBeProtected", "SCRIBE045", "Type must be protected",
            "Type '{0}' must be declared 'protected'",
            Squiggle: "ModifierList", Fix: "SetVisibility", Visibility: "protected",
            Predicate: "sym.DeclaredAccessibility == Accessibility.Protected || sym.ContainingType is null",
            Doc: "<summary>Require a nested type to be <c>protected</c>. Types that aren't nested can't be, so they pass.</summary>"),
    ];
}
