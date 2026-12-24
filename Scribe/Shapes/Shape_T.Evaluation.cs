using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

// The part both consumers share: ToProvider and ToAnalyzer decide which types a shape looks
// at, and what is wrong with them, only through AppliesTo and Evaluate.
public sealed partial class Shape<TModel>
{
    private static TypeFocus FocusOn(INamedTypeSymbol type) =>
        new(
            symbol: type,
            fqn: type.ToDisplayString(),
            origin: LocationInfo.From(DeterministicLocations.PrimaryLocation(type)));

    private bool AppliesTo(INamedTypeSymbol type, Compilation compilation) =>
        _alternatives.Any(rules => rules.MatchesSymbol(type))
        && (_attributeFilter is not { } attribute || CarriesAttribute(type, attribute))
        && (_interfaceFilter is not { } iface || ImplementsInterface(type, compilation, iface));

    // Exact, unlike MetadataName.HasAttribute: Roslyn's attribute index, which ToProvider
    // uses, only knows metadata names, and the analyzer has to skip the same types.
    private static bool CarriesAttribute(INamedTypeSymbol type, string metadataName) =>
        type.GetAttributes().Any(attribute =>
            attribute.AttributeClass is { } attributeClass
            && string.Equals(MetadataName.Of(attributeClass), metadataName, StringComparison.Ordinal));

    private static bool ImplementsInterface(
        INamedTypeSymbol type, Compilation compilation, string metadataName)
    {
        var targets = MetadataName.Resolve(compilation, metadataName);
        return !targets.IsEmpty
            && type.AllInterfaces.Any(iface =>
                targets.Contains(iface.OriginalDefinition, SymbolEqualityComparer.Default));
    }

    private List<ShapeViolation> Evaluate(TypeFocus type, Compilation compilation, CancellationToken ct)
    {
        if (_fusionSpec is null)
        {
            return _alternatives[0].Evaluate(type, compilation, ct);
        }

        var failures = new List<string>(_alternatives.Length);
        foreach (var rules in _alternatives)
        {
            ct.ThrowIfCancellationRequested();
            if (!rules.MatchesSymbol(type.Symbol))
            {
                failures.Add(ShapeDescriptors.KindMismatch.Id);
                continue;
            }

            var violations = rules.Evaluate(type, compilation, ct);
            if (violations.Count == 0)
            {
                return violations;
            }

            failures.Add(string.Join(", ", violations.Select(static v => v.Descriptor.Id)));
        }

        var summary = string.Join(
            "  —OR—  ",
            failures.Select(static (ids, i) =>
                "[branch" + (i + 1).ToString(CultureInfo.InvariantCulture) + ": " + ids + "]"));
        return
        [
            new ShapeViolation(
                _fusionSpec.Descriptor,
                EquatableArray.Create(
                    _alternatives.Length.ToString(CultureInfo.InvariantCulture),
                    summary),
                type.Origin),
        ];
    }
}
