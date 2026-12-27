using System.Collections.Generic;
using System.Linq;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.Shared;

namespace Hardened.SourceGenerator.Requests;

/// <summary>
/// The body a replacement converter declares at each status, and the declarations that could not
/// be used.
/// </summary>
internal sealed class ConvertedErrorBodies : IConvertedErrorBodies, IEquatable<ConvertedErrorBodies>
{
    public ConvertedErrorBodies(
        IReadOnlyList<ResponseSchemaModel> bodies,
        IReadOnlyList<string> unread,
        IReadOnlyList<string> conflicts
    )
    {
        Bodies = bodies;
        Unread = unread;
        Conflicts = conflicts;
    }

    /// <summary>One body per status, ordered by status.</summary>
    public IReadOnlyList<ResponseSchemaModel> Bodies { get; }

    /// <summary>For <c>HRDOA006</c>: each declaration the document does not use, and why.</summary>
    public IReadOnlyList<string> Unread { get; }

    /// <summary>For <c>HRDOA007</c>: each status more than one declaration names, with the names.</summary>
    public IReadOnlyList<string> Conflicts { get; }

    public bool IsEmpty => Bodies.Count == 0 && Unread.Count == 0 && Conflicts.Count == 0;

    /// <summary>The body declared at <paramref name="status"/>, or null.</summary>
    public ResponseSchemaModel? At(int status)
    {
        foreach (var body in Bodies)
        {
            if (body.Status == status)
            {
                return body;
            }
        }

        return null;
    }

    public bool Equals(ConvertedErrorBodies? other) =>
        other != null
        && Bodies.SequenceEqual(other.Bodies)
        && Unread.SequenceEqual(other.Unread, StringComparer.Ordinal)
        && Conflicts.SequenceEqual(other.Conflicts, StringComparer.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ConvertedErrorBodies);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;

            foreach (var body in Bodies)
            {
                hash = (hash * 397) ^ body.GetHashCode();
            }

            return (hash * 397) ^ (Unread.Count + 31 * Conflicts.Count);
        }
    }
}
