namespace Marquee.Core.Resume;

/// <summary>Identity of a playable file for resume: its name (case-insensitive) and byte length.</summary>
public sealed record ResumeKey(string FileName, long Length)
{
    public static ResumeKey? TryCreate(string? fileName, long? length) =>
        string.IsNullOrWhiteSpace(fileName) || length is null or <= 0 ? null : new ResumeKey(fileName, length.Value);

    public bool Equals(ResumeKey? other) =>
        other is not null && Length == other.Length && string.Equals(FileName, other.FileName, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(FileName), Length);
}
