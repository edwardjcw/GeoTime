using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>
/// Per-cell stratigraphic layer stack management (64-layer budget per cell).
/// Thread-safe for parallel engine access using striped locks (256 stripes)
/// to allow concurrent access to non-colliding cells.
/// </summary>
public sealed class StratigraphyStack
{
    public const int MAX_LAYERS_PER_CELL = 64;
    private const int STRIPE_COUNT = 256;

    /// <summary>Columns indexed by cell; null where nothing was ever deposited.</summary>
    private List<StratigraphicLayer>?[] _stacks = [];
    private readonly Lock[] _stripeLocks = Enumerable.Range(0, STRIPE_COUNT)
        .Select(_ => new Lock()).ToArray();
    private readonly Lock _resizeLock = new();

    private Lock GetStripeLock(int cellIndex) => _stripeLocks[cellIndex & (STRIPE_COUNT - 1)];

    /// <summary>
    /// Make room for <paramref name="cellCount"/> columns up front so engine writes never resize.
    /// </summary>
    public void EnsureCapacity(int cellCount)
    {
        if (Volatile.Read(ref _stacks).Length >= cellCount) return;
        lock (_resizeLock)
        {
            if (_stacks.Length >= cellCount) return;
            // Hold every stripe while copying so no concurrent writer can touch the old array.
            foreach (var l in _stripeLocks) l.Enter();
            try
            {
                var grown = new List<StratigraphicLayer>?[Math.Max(cellCount, _stacks.Length * 2)];
                Array.Copy(_stacks, grown, _stacks.Length);
                Volatile.Write(ref _stacks, grown);
            }
            finally
            {
                foreach (var l in _stripeLocks) l.Exit();
            }
        }
    }

    /// <summary>Column at a cell. Only call while holding the cell's stripe lock.</summary>
    private List<StratigraphicLayer>? Column(int cellIndex)
        => cellIndex < _stacks.Length ? _stacks[cellIndex] : null;

    /// <summary>A copy of the layer list at a cell (oldest first), safe to enumerate during a tick.</summary>
    public IReadOnlyList<StratigraphicLayer> GetLayers(int cellIndex)
    {
        lock (GetStripeLock(cellIndex))
            return Column(cellIndex)?.ToArray() ?? [];
    }

    /// <summary>
    /// Run <paramref name="action"/> on the live column without copying it, for per-cell work in
    /// engine loops. The list is empty where nothing was deposited; do not keep a reference to it.
    /// </summary>
    internal TResult Access<TArg, TResult>(
        int cellIndex, TArg arg, Func<List<StratigraphicLayer>, TArg, TResult> action)
    {
        lock (GetStripeLock(cellIndex))
            return action(Column(cellIndex) ?? [], arg);
    }

    public StratigraphicLayer? GetTopLayer(int cellIndex)
    {
        lock (GetStripeLock(cellIndex))
            return Column(cellIndex) is { Count: > 0 } s ? s[^1] : null;
    }

    public double GetTotalThickness(int cellIndex)
    {
        lock (GetStripeLock(cellIndex))
        {
            var total = 0.0;
            if (Column(cellIndex) is { } s)
                foreach (var l in s) total += l.Thickness;
            return total;
        }
    }

    /// <summary>Total thickness of the layers of one event type at a cell, without copying the column.</summary>
    public double GetEventThickness(int cellIndex, LayerEventType eventType)
    {
        lock (GetStripeLock(cellIndex))
        {
            var total = 0.0;
            if (Column(cellIndex) is { } s)
                foreach (var l in s)
                    if (l.EventType == eventType) total += l.Thickness;
            return total;
        }
    }

    public void PushLayer(int cellIndex, StratigraphicLayer layer)
    {
        EnsureCapacity(cellIndex + 1);
        lock (GetStripeLock(cellIndex))
        {
            var stack = _stacks[cellIndex] ??= [];
            stack.Add(layer.Clone());
            EnforceBudget(stack);
        }
    }

    /// <summary>
    /// Add a layer, or thicken the top layer when it is the same material laid down within
    /// <paramref name="mergeWindowMa"/>. Keeps steady deposition from using up the layer budget.
    /// </summary>
    public void PushOrMerge(int cellIndex, StratigraphicLayer layer, double mergeWindowMa)
    {
        EnsureCapacity(cellIndex + 1);
        lock (GetStripeLock(cellIndex))
        {
            var stack = _stacks[cellIndex] ??= [];
            if (stack.Count > 0)
            {
                var top = stack[^1];
                if (top.RockType == layer.RockType && top.EventType == layer.EventType
                    && top.IsGlobal == layer.IsGlobal
                    && Math.Abs(layer.AgeDeposited - top.AgeDeposited) <= mergeWindowMa)
                {
                    top.Thickness += layer.Thickness;
                    return;
                }
            }
            stack.Add(layer.Clone());
            EnforceBudget(stack);
        }
    }

    /// <summary>
    /// Over budget, fold the thinnest buried layer into the one beneath it. The basement and the
    /// newest layer survive, so a column keeps its long history at lower resolution.
    /// </summary>
    private static void EnforceBudget(List<StratigraphicLayer> stack)
    {
        while (stack.Count > MAX_LAYERS_PER_CELL)
        {
            var thinnest = 1;
            for (var i = 2; i < stack.Count - 1; i++)
                if (stack[i].Thickness < stack[thinnest].Thickness) thinnest = i;
            stack[thinnest - 1].Thickness += stack[thinnest].Thickness;
            stack.RemoveAt(thinnest);
        }
    }

    private static List<StratigraphicLayer> CreateBasement(bool isOceanic, double ageDeposited) => isOceanic
        ?
        [
            new StratigraphicLayer
            {
                RockType = RockType.IGN_GABBRO, AgeDeposited = ageDeposited,
                Thickness = 4000, Deformation = DeformationType.UNDEFORMED,
            },
            new StratigraphicLayer
            {
                RockType = RockType.IGN_PILLOW_BASALT, AgeDeposited = ageDeposited,
                Thickness = 3000, Deformation = DeformationType.UNDEFORMED,
            },
        ]
        :
        [
            new StratigraphicLayer
            {
                RockType = RockType.MET_GNEISS, AgeDeposited = ageDeposited,
                Thickness = 15000, Deformation = DeformationType.METAMORPHOSED,
            },
            new StratigraphicLayer
            {
                RockType = RockType.IGN_GRANITE, AgeDeposited = ageDeposited,
                Thickness = 20000, Deformation = DeformationType.UNDEFORMED,
            },
        ];

    public void InitializeBasement(int cellIndex, bool isOceanic, double ageDeposited)
    {
        EnsureCapacity(cellIndex + 1);
        lock (GetStripeLock(cellIndex))
            _stacks[cellIndex] = CreateBasement(isOceanic, ageDeposited);
    }

    public void ApplyDeformation(int cellIndex, double dipDelta, double direction, DeformationType type)
    {
        lock (GetStripeLock(cellIndex))
        {
            if (Column(cellIndex) is not { } stack) return;
            foreach (var layer in stack)
            {
                layer.DipAngle = Math.Clamp(layer.DipAngle + dipDelta, 0, 90);
                layer.DipDirection = direction % 360;
                if (type > layer.Deformation) layer.Deformation = type;
            }
        }
    }

    public double ErodeTop(int cellIndex, double thickness)
    {
        lock (GetStripeLock(cellIndex))
        {
            if (Column(cellIndex) is not { Count: > 0 } stack) return 0;
            double remaining = thickness, eroded = 0;
            while (remaining > 0 && stack.Count > 0)
            {
                var top = stack[^1];
                if (top.Thickness <= remaining)
                {
                    remaining -= top.Thickness;
                    eroded += top.Thickness;
                    stack.RemoveAt(stack.Count - 1);
                }
                else
                {
                    top.Thickness -= remaining;
                    eroded += remaining;
                    remaining = 0;
                }
            }
            return eroded;
        }
    }

    /// <summary>
    /// Rebuild all columns after plate advection. <paramref name="sourceOf"/> gives, for each
    /// destination cell, the cell its rock came from, or −1 for a rift gap that receives fresh
    /// oceanic basement. Columns are moved, not copied, unless two cells share a source.
    /// </summary>
    public void RemapFromSources(int[] sourceOf, double timeMa)
    {
        EnsureCapacity(sourceOf.Length);
        var old = _stacks;
        var next = new List<StratigraphicLayer>?[old.Length];
        var taken = new bool[old.Length];
        for (var dest = 0; dest < sourceOf.Length; dest++)
        {
            var src = sourceOf[dest];
            if (src < 0)
            {
                next[dest] = CreateBasement(isOceanic: true, timeMa);
                continue;
            }
            var column = old[src];
            if (column == null) continue;
            if (taken[src])
            {
                var copy = new List<StratigraphicLayer>(column.Count);
                foreach (var l in column) copy.Add(l.Clone());
                column = copy;
            }
            taken[src] = true;
            next[dest] = column;
        }
        Volatile.Write(ref _stacks, next);
    }

    /// <summary>Replace every column, e.g. when a snapshot is restored.</summary>
    public void ReplaceAll(List<StratigraphicLayer>?[] columns) => Volatile.Write(ref _stacks, columns);

    /// <summary>Number of cells that have a column.</summary>
    public int Size => _stacks.Count(s => s != null);

    public void Clear() => Volatile.Write(ref _stacks, new List<StratigraphicLayer>?[_stacks.Length]);
}
