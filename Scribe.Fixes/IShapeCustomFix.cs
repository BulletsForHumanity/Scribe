using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace Scribe.Fixes;

/// <summary>
///     Your own fix for a rule with a <c>customFixTag</c>. Pass it to
///     <c>ToCodeFixes</c> under that tag.
/// </summary>
public interface IShapeCustomFix
{
    /// <summary>What the editor offers.</summary>
    string Title(Diagnostic diagnostic);

    /// <summary>Apply the fix. It can change several files, so it returns the whole solution.</summary>
    /// <param name="document">The file with the diagnostic.</param>
    /// <param name="diagnosticNode">The smallest node that covers the diagnostic. Walk up from it as needed.</param>
    /// <param name="diagnostic">Its properties carry what the rule passed on.</param>
    /// <param name="ct">Cancels the fix.</param>
    Task<Solution> FixAsync(
        Document document,
        SyntaxNode diagnosticNode,
        Diagnostic diagnostic,
        CancellationToken ct);
}
