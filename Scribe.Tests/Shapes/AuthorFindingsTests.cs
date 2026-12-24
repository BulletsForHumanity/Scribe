using Microsoft.CodeAnalysis;
using Scribe.Shapes;
using Scribe.Testing;

namespace Scribe.Tests.Shapes;

/// <summary>What authors of rule libraries ran into.</summary>
public sealed class AuthorFindingsTests
{
    [Fact]
    public Task Types_that_cannot_be_sealed_are_not_reported() =>
        new TestProject("""
            public interface IThing;
            public abstract class Base : IThing;
            public static class Helper;
            public struct Value : IThing;
            public delegate void Done();
            public {|SCRIBE005:class|} Thing : Base;
            """).AssertDiagnosticsAsync(Stencil.Types().MustBeSealed().ToAnalyzer());

    [Fact]
    public Task Delegates_are_always_sealed() =>
        new TestProject("public delegate void Done();")
            .AssertDiagnosticsAsync(Stencil.Types().MustNotBeSealed().ToAnalyzer());

    [Fact]
    public async Task A_partial_type_is_reported_where_its_attribute_is()
    {
        var project = new TestProject("public partial class Thing { }")
            .WithFile("Z.cs", "[System.Obsolete] public partial {|SCRIBE005:class|} Thing { }");

        await project.AssertDiagnosticsAsync(
            Stencil.Types().WithAttribute("System.ObsoleteAttribute").MustBeSealed().ToAnalyzer());
    }

    [Fact]
    public async Task A_partial_type_is_reported_where_its_base_list_is()
    {
        var project = new TestProject("public partial class Thing { }")
            .WithFile("Z.cs", "public partial {|SCRIBE005:class|} Thing : System.ICloneable { public object Clone() => this; }");

        await project.AssertDiagnosticsAsync(
            Stencil.Types().Implementing("System.ICloneable").MustBeSealed().ToAnalyzer());
    }
}
