using GeoTime.Core.Models;

namespace GeoTime.Core.Kernel;

/// <summary>
/// Records significant geological events with timestamps.
/// Thread-safe: engines append in parallel while API threads read, so every
/// read returns a copy rather than the live list.
/// </summary>
public sealed class EventLog(int maxEntries = 10_000)
{
    private readonly Lock _lock = new();
    private readonly Queue<GeoLogEntry> _entries = new();
    private long _nextSequence;

    public void Record(GeoLogEntry entry)
    {
        lock (_lock)
        {
            _entries.Enqueue(entry);
            _nextSequence++;
            if (_entries.Count > maxEntries) _entries.Dequeue();
        }
    }

    /// <summary>
    /// Number of entries ever recorded. Unlike <see cref="Length"/> it keeps rising once old
    /// entries are evicted, so it can mark a position for <see cref="GetSince"/>.
    /// </summary>
    public long Sequence { get { lock (_lock) return _nextSequence; } }

    /// <summary>Entries recorded at or after <paramref name="sequence"/> that are still retained.</summary>
    public List<GeoLogEntry> GetSince(long sequence)
    {
        lock (_lock)
        {
            var added = (int)Math.Clamp(_nextSequence - sequence, 0, _entries.Count);
            return _entries.Skip(_entries.Count - added).ToList();
        }
    }

    public IReadOnlyList<GeoLogEntry> GetAll() { lock (_lock) return _entries.ToArray(); }

    public List<GeoLogEntry> GetRange(double startMa, double endMa)
    {
        lock (_lock) return _entries.Where(e => e.TimeMa >= startMa && e.TimeMa <= endMa).ToList();
    }

    public List<GeoLogEntry> GetByType(string type)
    {
        lock (_lock) return _entries.Where(e => e.Type == type).ToList();
    }

    public List<GeoLogEntry> GetRecent(int count)
    {
        lock (_lock) return _entries.Skip(Math.Max(0, _entries.Count - count)).ToList();
    }

    public int Length { get { lock (_lock) return _entries.Count; } }

    /// <summary>Replace the contents, e.g. when a snapshot is restored.</summary>
    public void ReplaceAll(IEnumerable<GeoLogEntry> entries)
    {
        lock (_lock)
        {
            _entries.Clear();
            foreach (var e in entries) _entries.Enqueue(e);
            while (_entries.Count > maxEntries) _entries.Dequeue();
        }
    }

    public void Clear() { lock (_lock) _entries.Clear(); }
}
