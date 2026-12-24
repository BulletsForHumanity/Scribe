using System;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>What people see of a shape. It never changes what the shape matches.</summary>
/// <param name="Name">What messages call a match, set with <c>CalledA</c>.</param>
/// <param name="Write">Writes a new match for a code fix, set with <c>FixByAdding</c>.</param>
internal readonly record struct ShapeLabel(string? Name, Func<INamedTypeSymbol, string>? Write = null);
