using System;

namespace Hardened.Generation.Models;

/// <summary>
/// An <c>itemSchema</c> the description declares for an operation and no stream is generated from.
/// </summary>
/// <remarks>
/// Serialized, unlike the other findings the parser records, because the generator reads
/// <see cref="ContentType"/>: <c>HRDR012</c> would report the same media type as one nothing
/// writes, which is a consequence of this and not a second problem.
/// </remarks>
internal sealed class UnstreamedItemModel : IEquatable<UnstreamedItemModel>
{
    public UnstreamedItemModel(string contentType, string reason)
    {
        ContentType = contentType;
        Reason = reason;
    }

    /// <summary>The media type the <c>itemSchema</c> is declared under.</summary>
    public string ContentType { get; }

    /// <summary>Why, as a clause that follows "because".</summary>
    public string Reason { get; }

    public bool Equals(UnstreamedItemModel? other) =>
        other is not null && ContentType == other.ContentType && Reason == other.Reason;

    public override bool Equals(object? obj) => Equals(obj as UnstreamedItemModel);

    public override int GetHashCode()
    {
        unchecked
        {
            return (ContentType.GetHashCode() * 397) ^ Reason.GetHashCode();
        }
    }
}
