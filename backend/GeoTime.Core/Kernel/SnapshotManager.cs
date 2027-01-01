namespace GeoTime.Core.Kernel;

/// <summary>
/// Manages keyframe snapshots of the simulation state for time-scrubbing.
/// Thread-safe. Oldest snapshots are dropped once either limit is reached.
/// </summary>
public sealed class SnapshotManager(double interval = 10, int maxSnapshots = 500, long maxTotalBytes = 1L << 30)
{
    public sealed class Snapshot
    {
        public double TimeMa { get; set; }
        public byte[] BufferData { get; set; } = [];
    }

    private readonly Lock _lock = new();
    private readonly List<Snapshot> _snapshots = [];
    public double Interval { get; } = interval;
    private double _lastSnapshotTime = double.NegativeInfinity;

    public bool MaybeTakeSnapshot(double timeMa, byte[] stateData)
    {
        lock (_lock)
        {
            if (!(timeMa - _lastSnapshotTime >= Interval)) return false;
            TakeSnapshot(timeMa, stateData);
            return true;
        }
    }

    /// <summary>Store a snapshot, replacing any earlier one of the same moment.</summary>
    public void TakeSnapshot(double timeMa, byte[] stateData)
    {
        var copy = (byte[])stateData.Clone();
        lock (_lock)
        {
            _snapshots.RemoveAll(s => s.TimeMa == timeMa);
            var at = _snapshots.FindIndex(s => s.TimeMa > timeMa);
            _snapshots.Insert(at < 0 ? _snapshots.Count : at, new Snapshot { TimeMa = timeMa, BufferData = copy });
            _lastSnapshotTime = timeMa;
            while (_snapshots.Count > 1
                   && (_snapshots.Count > maxSnapshots || _snapshots.Sum(s => (long)s.BufferData.Length) > maxTotalBytes))
            {
                // Never evict the snapshot that was just asked for.
                _snapshots.RemoveAt(_snapshots[0].TimeMa == timeMa ? 1 : 0);
            }
        }
    }

    public Snapshot? FindNearestBefore(double timeMa)
    {
        lock (_lock) return _snapshots.FindLast(s => s.TimeMa <= timeMa);
    }

    public int Count { get { lock (_lock) return _snapshots.Count; } }
    public List<double> GetSnapshotTimes() { lock (_lock) return _snapshots.Select(s => s.TimeMa).ToList(); }
    public void Clear() { lock (_lock) { _snapshots.Clear(); _lastSnapshotTime = double.NegativeInfinity; } }
}
