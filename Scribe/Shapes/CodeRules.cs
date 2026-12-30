using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe;

/// <summary>
///     Runs the checks that read the code of a type, such as <c>MustNotUse</c>. It goes file by file instead of type
///     by type, because the compiler shares what it knows about a file between analyzers. And it reads each file once
///     for all checks.
/// </summary>
internal sealed class CodeRules
{
    private readonly Rule[] _rules;

    private CodeRules(Rule[] rules) => _rules = rules;

    /// <summary>Adds the code checks of <paramref name="shapes"/> to an analyzer. The other checks aren't looked at.</summary>
    public static void Register(IEnumerable<ShapeDefinition> shapes, AnalysisContext context)
    {
        var rules = shapes
            .Select(static shape => new Rule(shape, shape.Checks
                .Where(static check => check.Forbidden is not null)
                .Select(static check => new CodeCheck(check, new RememberedMatches(check.Forbidden!)))
                .ToArray()))
            .Where(static rule => rule.Checks.Length > 0)
            .ToArray();
        if (rules.Length > 0)
        {
            context.RegisterSemanticModelAction(new CodeRules(rules).Read);
        }
    }

    private void Read(SemanticModelAnalysisContext context)
    {
        var root = context.SemanticModel.SyntaxTree.GetRoot(context.CancellationToken);
        var none = new INamedTypeSymbol?[_rules.Length];
        foreach (var type in root.DescendantNodes(static node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax))
        {
            if (IsType(type))
            {
                Read(type, none, context);
            }
        }

        if (root is CompilationUnitSyntax file && file.Members.Any(static member => member is GlobalStatementSyntax)
            && context.SemanticModel.GetDeclaredSymbol(file, context.CancellationToken)?.ContainingType is { } program
            && OwnersOf(program, none, context.SemanticModel.Compilation) is { } owners)
        {
            foreach (var statement in file.Members.OfType<GlobalStatementSyntax>())
            {
                ReadCode(statement, owners, context);
            }
        }
    }

    // The owners say for each rule which type it reports the code for: the innermost one that it matches.
    private void Read(SyntaxNode declaration, INamedTypeSymbol?[] outerOwners, SemanticModelAnalysisContext context)
    {
        var owners = context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken) is INamedTypeSymbol type
            ? OwnersOf(type, outerOwners, context.SemanticModel.Compilation) ?? outerOwners
            : outerOwners;
        if (owners.Any(static owner => owner is not null))
        {
            ReadCode(declaration, owners, context);
        }
        else if (declaration is TypeDeclarationSyntax { Members: var members })
        {
            foreach (var nested in members.Where(IsType))
            {
                Read(nested, owners, context);
            }
        }
    }

    // Null when no rule matches the type.
    private INamedTypeSymbol?[]? OwnersOf(INamedTypeSymbol type, INamedTypeSymbol?[] outerOwners, Compilation compilation)
    {
        INamedTypeSymbol?[]? owners = null;
        for (var i = 0; i < _rules.Length; i++)
        {
            if (_rules[i].Shape.AppliesTo(type, compilation))
            {
                owners ??= [.. outerOwners];
                owners[i] = type;
            }
        }

        return owners;
    }

    private void ReadCode(SyntaxNode code, INamedTypeSymbol?[] owners, SemanticModelAnalysisContext context)
    {
        var (model, compilation, ct) = (context.SemanticModel, context.SemanticModel.Compilation, context.CancellationToken);
        var checks = owners.SelectMany(OwnedBy).ToArray();
        var outermost = UsedTypes.Outermost(owners.First(static owner => owner is not null)!);
        foreach (var node in code.DescendantNodes(node => node == code || !IsType(node)))
        {
            ct.ThrowIfCancellationRequested();
            if (IsType(node))
            {
                Read(node, owners, context);
            }
            else if (checks.Length > 0 && UsedTypes.CanUse(node) && UsedTypes.Find(node, model, IsForbiddenByAny, ct) is not null)
            {
                Report(node);
            }
        }

        IEnumerable<(CodeCheck Rule, INamedTypeSymbol Owner)> OwnedBy(INamedTypeSymbol? owner, int index) =>
            owner is null
                ? []
                : _rules[index].Checks.Where(code => code.Check.Condition?.Invoke(owner, compilation) != false).Select(code => (code, owner));

        bool IsForbiddenByAny(INamedTypeSymbol used)
        {
            foreach (var (rule, _) in checks)
            {
                if (IsForbidden(rule, used))
                {
                    return true;
                }
            }

            return false;
        }

        // A type's own parts are no dependency.
        bool IsForbidden(CodeCheck rule, INamedTypeSymbol used) =>
            rule.Forbidden.Contain(used.OriginalDefinition, compilation)
            && !SymbolEqualityComparer.Default.Equals(UsedTypes.Outermost(used), outermost);

        void Report(SyntaxNode node)
        {
            foreach (var (rule, owner) in checks)
            {
                if (UsedTypes.Find(node, model, used => IsForbidden(rule, used), ct) is { } found)
                {
                    context.ReportDiagnostic(ShapeAnalyzer.ToDiagnostic(ShapeViolation.Of(rule.Check, owner, UsedTypes.FindingFor(owner, found)), owner, ct));
                }
            }
        }
    }

    private static bool IsType(SyntaxNode node) => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax;

    private readonly record struct Rule(ShapeDefinition Shape, CodeCheck[] Checks);

    private readonly record struct CodeCheck(ShapeCheck Check, RememberedMatches Forbidden);
}
