using System.Globalization;
using System.Text.RegularExpressions;

namespace Marquee.Core.Update;

/// <summary>
/// A release's numeric <c>(Major, Minor, Patch)</c>, compared component by component as integers. Pre-release suffixes are not
/// versions here: <c>v1.2.3-rc.1</c> does not parse.
/// </summary>
public readonly partial record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    // ASCII digits only (never \d, which matches other scripts' digits), and \z, because $ also matches before a final newline.
    [GeneratedRegex(@"^v?([0-9]+)\.([0-9]+)\.([0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary><c>0.10.1</c> or <c>v0.10.1</c>.</summary>
    public static bool TryParse(string? text, out ReleaseVersion v)
    {
        v = default;
        if (string.IsNullOrEmpty(text)) return false;
        var m = Pattern().Match(text);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(m.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(m.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
            return false;
        v = new ReleaseVersion(major, minor, patch);
        return true;
    }

    /// <summary>A release tag: the leading <c>v</c> is required (the Release workflow's rule).</summary>
    public static bool TryParseTag(string? tag, out ReleaseVersion v)
    {
        if (tag is { Length: > 0 } && tag[0] == 'v') return TryParse(tag, out v);
        v = default;
        return false;
    }

    /// <summary>The running build: <c>(Major, Minor, Build)</c>; an unset (negative) part reads 0.</summary>
    public static ReleaseVersion FromAssembly(Version v)
        => new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    public int CompareTo(ReleaseVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}