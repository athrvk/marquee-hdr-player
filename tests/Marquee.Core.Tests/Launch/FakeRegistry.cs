using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

/// <summary>In-memory case-insensitive HKCU stand-in that records every write and delete, in order.</summary>
internal sealed class FakeRegistry : IRegistryWriter
{
    private readonly Dictionary<(string, string), string> _values = new(new KeyComparer());

    public List<string> Log { get; } = [];
    public List<string> Paths { get; } = [];
    public int WriteCount => Log.Count;

    public string? GetString(string subKey, string? name)
        => _values.TryGetValue((subKey, name ?? ""), out var v) ? v : null;

    public void SetString(string subKey, string? name, string value)
    {
        Log.Add($"set {subKey}|{name}");
        Paths.Add(subKey);
        _values[(subKey, name ?? "")] = value;
    }

    public void DeleteTree(string subKey)
    {
        Log.Add($"deltree {subKey}");
        Paths.Add(subKey);
        var prefix = subKey + "\\";
        foreach (var k in _values.Keys.ToList())
            if (k.Item1.Equals(subKey, StringComparison.OrdinalIgnoreCase)
                || k.Item1.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                _values.Remove(k);
    }

    public void DeleteValue(string subKey, string name)
    {
        Log.Add($"delval {subKey}|{name}");
        Paths.Add(subKey);
        _values.Remove((subKey, name));
    }

    /// <summary>Seed without recording a write.</summary>
    public void Seed(string subKey, string? name, string value) => _values[(subKey, name ?? "")] = value;

    public void SeedAll(string exe)
    {
        foreach (var r in RegistrationEntries.For(exe)) Seed(r.SubKey, r.Name, r.Value);
    }

    public void ClearLog() { Log.Clear(); Paths.Clear(); }

    public bool HasAnyUnder(string prefix)
        => _values.Keys.Any(k => k.Item1.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private sealed class KeyComparer : IEqualityComparer<(string, string)>
    {
        public bool Equals((string, string) x, (string, string) y)
            => string.Equals(x.Item1, y.Item1, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Item2, y.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string, string) o)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(o.Item1), StringComparer.OrdinalIgnoreCase.GetHashCode(o.Item2));
    }
}
