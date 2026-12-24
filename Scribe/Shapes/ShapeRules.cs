using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>
///     The immutable rules of one shape: which kind of type it looks at and what it checks.
///     Generators and analyzers both evaluate these through <see cref="Evaluate"/>, so they
///     can't disagree about what is a violation.
/// </summary>
internal sealed record ShapeRules(
    TypeKindFilter Kind,
    ImmutableArray<ShapeCheck> Checks,
    ImmutableArray<MemberCheck> MemberChecks,
    ImmutableArray<ILensBranch<TypeFocus>> LensBranches)
{
    public static ShapeRules For(TypeKindFilter kind) => new(
        kind,
        ImmutableArray<ShapeCheck>.Empty,
        ImmutableArray<MemberCheck>.Empty,
        ImmutableArray<ILensBranch<TypeFocus>>.Empty);

    public bool MatchesNode(SyntaxNode node) =>
        Kind switch
        {
            TypeKindFilter.Class => node is ClassDeclarationSyntax,
            TypeKindFilter.Record => node.IsKind(SyntaxKind.RecordDeclaration),
            TypeKindFilter.RecordStruct => node.IsKind(SyntaxKind.RecordStructDeclaration),
            TypeKindFilter.Struct => node is StructDeclarationSyntax,
            TypeKindFilter.Interface => node is InterfaceDeclarationSyntax,
            TypeKindFilter.Any => node is TypeDeclarationSyntax,
            _ => false,
        };

    public bool MatchesSymbol(INamedTypeSymbol symbol) =>
        Kind switch
        {
            TypeKindFilter.Class => symbol.TypeKind == TypeKind.Class && !symbol.IsRecord,
            TypeKindFilter.Record => symbol.TypeKind == TypeKind.Class && symbol.IsRecord,
            TypeKindFilter.RecordStruct => symbol.TypeKind == TypeKind.Struct && symbol.IsRecord,
            TypeKindFilter.Struct => symbol.TypeKind == TypeKind.Struct && !symbol.IsRecord,
            TypeKindFilter.Interface => symbol.TypeKind == TypeKind.Interface,
            TypeKindFilter.Any => symbol.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface,
            _ => false,
        };

    /// <summary>Run every check against <paramref name="type"/> and return the violations.</summary>
    public List<ShapeViolation> Evaluate(TypeFocus type, Compilation compilation, CancellationToken ct)
    {
        var violations = new List<ShapeViolation>();
        foreach (var check in Checks)
        {
            ct.ThrowIfCancellationRequested();
            if (!check.Predicate(type, compilation, ct))
            {
                violations.Add(new ShapeViolation(
                    check.Descriptor, check.MessageArgs(type), type.Origin, Check: check));
            }
        }

        if (!MemberChecks.IsEmpty)
        {
            foreach (var member in EnumerateDeclaredMembers(type.Symbol))
            {
                foreach (var check in MemberChecks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (check.Match(member))
                    {
                        violations.Add(new ShapeViolation(
                            check.Descriptor,
                            check.MessageArgs(type.Symbol, member),
                            LocationInfo.From(DeterministicLocations.PrimaryLocation(member)),
                            MemberCheck: check,
                            Member: member));
                    }
                }
            }
        }

        foreach (var branch in LensBranches)
        {
            branch.Evaluate(type, compilation, ct, violations);
        }

        return violations;
    }

    /// <summary>Descriptors of everything <see cref="Evaluate"/> can report.</summary>
    public IEnumerable<DiagnosticDescriptor> CollectDescriptors()
    {
        foreach (var check in Checks)
        {
            yield return check.Descriptor;
        }

        foreach (var check in MemberChecks)
        {
            yield return check.Descriptor;
        }

        foreach (var branch in LensBranches)
        {
            foreach (var descriptor in branch.CollectDescriptors())
            {
                yield return descriptor;
            }
        }
    }

    /// <summary>Hand-written members in stable source order.</summary>
    private static List<ISymbol> EnumerateDeclaredMembers(INamedTypeSymbol type)
    {
        var members = new List<ISymbol>();
        foreach (var member in type.GetMembers())
        {
            if (!member.IsImplicitlyDeclared && member.DeclaringSyntaxReferences.Length > 0)
            {
                members.Add(member);
            }
        }

        members.Sort(CompareByPosition);
        return members;
    }

    private static int CompareByPosition(ISymbol x, ISymbol y)
    {
        // Both have a declaring reference: EnumerateDeclaredMembers skips members without one.
        var xRef = DeterministicLocations.PrimaryReference(x)!;
        var yRef = DeterministicLocations.PrimaryReference(y)!;
        var byFile = string.CompareOrdinal(xRef.SyntaxTree.FilePath, yRef.SyntaxTree.FilePath);
        return byFile != 0 ? byFile : xRef.Span.Start.CompareTo(yRef.Span.Start);
    }
}
