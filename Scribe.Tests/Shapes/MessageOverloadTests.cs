using System.Reflection;
using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Rules take an ID and a message without a <see cref="DiagnosticSpec"/>.</summary>
public class MessageOverloadTests
{
    [Fact]
    public void Every_rule_takes_an_ID_and_a_message()
    {
        var rules = typeof(Stencil).Assembly.GetExportedTypes()
            .SelectMany(static type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .ToLookup(static method => method.DeclaringType!.Name + "." + method.Name + "`" + method.GetGenericArguments().Length + "("
                + string.Join(",", method.GetParameters().Select(static parameter => parameter.ParameterType.ToString())) + ")");
        var spec = rules.Where(static rule => rule.Key.Contains("Scribe.DiagnosticSpec", StringComparison.Ordinal)
            && !rule.Key.StartsWith("DiagnosticSpec.", StringComparison.Ordinal)).Select(static rule => rule.Key).ToArray();

        spec.Length.ShouldBeGreaterThan(300);
        spec.Where(key => !rules.Contains(key
                .Replace("System.Nullable`1[Scribe.DiagnosticSpec]", "System.String,System.String", StringComparison.Ordinal)
                .Replace("Scribe.DiagnosticSpec", "System.String,System.String", StringComparison.Ordinal)))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task The_message_replaces_the_built_in_one()
    {
        var method = Stencil.Methods().Named("^Handle$").CalledA("Handle method");
        var shape = Stencil.Types().Named("^Gear$")
            .MustBeSealed("SHOP001", "'{0}' is a gear, so seal it")
            .ShouldBeNamed("Wheel$", "SHOP002", "'{0}' should end like {1}")
            .MustImplement<IDisposable>("SHOP003", "Dispose of '{0}'")
            .MustHaveExactly(1, method, "SHOP004", "'{0}' can't handle anything");

        var diagnostics = await new TestProject("class Gear;").AnalyzeAsync(shape.ToAnalyzer());

        diagnostics.Select(static diagnostic => $"{diagnostic.Severity} {diagnostic.Id}: {diagnostic.GetMessage(null)}")
            .Order(StringComparer.Ordinal).ShouldBe(
            [
                "Error SHOP001: 'Gear' is a gear, so seal it",
                "Error SHOP003: Dispose of 'Gear'",
                "Error SHOP004: 'Gear' can't handle anything",
                "Warning SHOP002: 'Gear' should end like Wheel$",
            ]);
    }
}
