namespace Marquee.Core.Stats;

/// <summary>A fixed-size window of the most recent samples, oldest first.</summary>
public sealed class SampleRing(int capacity)
{
    private readonly List<double> _values = new(capacity);

    public void Add(double value)
    {
        if (_values.Count == capacity) _values.RemoveAt(0);
        _values.Add(value);
    }

    public IReadOnlyList<double> Values => _values;

    public int Count => _values.Count;

    public void Clear() => _values.Clear();
}
