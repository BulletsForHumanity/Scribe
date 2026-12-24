using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe.Testing;

/// <summary>Hands MSBuild properties to analyzers and generators the way the compiler does.</summary>
internal sealed class BuildProperties(ImmutableDictionary<string, string> properties)
    : AnalyzerConfigOptionsProvider
{
    public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(properties);

    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Options.Empty;

    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Options.Empty;

    private sealed class Options(ImmutableDictionary<string, string> properties) : AnalyzerConfigOptions
    {
        private const string Prefix = "build_property.";

        private readonly ImmutableDictionary<string, string> _values =
            properties.ToImmutableDictionary(
                static property => Prefix + property.Key,
                static property => property.Value,
                KeyComparer);

        public static Options Empty { get; } = new(ImmutableDictionary<string, string>.Empty);

        public override IEnumerable<string> Keys => _values.Keys;

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            _values.TryGetValue(key, out value);
    }
}
