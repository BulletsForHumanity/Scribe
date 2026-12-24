using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

public class SymbolNamesTests
{
    private const string Source = """
        namespace App
        {
            public interface IWidget { }
            public class Gear : IWidget { }
            public class Gear<T> : IWidget { public class Tooth : IWidget { } }
            public class @class : IWidget { }
        }
        namespace Other.App { }
        """;

    [Fact]
    public void Fqn_works_in_any_namespace_and_FileName_as_a_file()
    {
        var files = new TestProject(Source).Generate(new NamesGenerator()).AssertCompiles().Files;

        files.Keys.ShouldBe(
            ["App.Gear.g.cs", "App.Gear{T}.g.cs", "App.Gear{T}.Tooth.g.cs", "App.class.g.cs"], ignoreOrder: true);
        files["App.Gear.g.cs"].ShouldContain("typeof(global::App.Gear)");
        files["App.class.g.cs"].ShouldContain("typeof(global::App.@class)");
    }

    [Fact]
    public void Names_that_differ_only_in_case_get_different_files() =>
        new TestProject("namespace App { interface IWidget; class Id<T> : IWidget; class ID<T> : IWidget; class Third : IWidget; } namespace app { class X : App.IWidget; }")
            .Generate(new NamesGenerator()).AssertCompiles().Files.Keys
            .Select(static name => name.ToUpperInvariant()).Distinct().Count().ShouldBe(4);

#pragma warning disable RS1036, RS1038, RS1041 // Only used in this test
    [Generator(LanguageNames.CSharp)]
    private sealed class NamesGenerator : IIncrementalGenerator
#pragma warning restore RS1036, RS1038, RS1041
    {
        private static readonly Shape<Model> s_widgets =
            Stencil.Types().Implementing("App.IWidget").Select<Model>(static found =>
                new Model(found.Fqn, found.FileName, found.Symbol.IsGenericType || found.Symbol.ContainingType is not null));

        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(s_widgets.ToProvider(context), static (output, model) =>
                output.AddSource(model.FileName + ".g.cs", model.IsGeneric
                    ? "// " + model.Fqn
                    : $"namespace Other.App {{ partial class Names {{ object _{model.Fqn.Length} = typeof({model.Fqn}); }} }}"));
    }

    private sealed record Model(string Fqn, string FileName, bool IsGeneric);
}
