using GeoTime.Core.Compute;
using GeoTime.Core.Models;
using GeoTime.Core.Kernel;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Orchestrator for surface processes: erosion, glacial, weathering, pedogenesis.</summary>
public sealed class SurfaceEngine(EventBus bus, EventLog log, uint seed, int gridSize, double minTick = 0.5, GpuComputeService? gpu = null)
{
    private readonly ErosionEngine _erosion = new(gridSize);
    private readonly GlacialEngine _glacial = new(gridSize, gpu);
    private readonly WeatheringEngine _weathering = new(gridSize);
    private readonly PedogenesisEngine _pedogenesis = new(gridSize);
    private readonly Xoshiro256ss _rng = new(seed);

    /// <summary>Tolerance so sums such as 5 x 0.1 still count as a full 0.5 tick.</summary>
    internal const double TickEpsilon = 1e-9;

    /// <summary>Longest single step (Ma).</summary>
    private const double MaxStepMa = 1.0;

    private SimulationState? _state;
    private StratigraphyStack? _strat;
    private double _accumulator;
    private int _prevGlaciated;

    public void Initialize(SimulationState state, StratigraphyStack strat)
    {
        _state = state; _strat = strat; _glacial.Clear(); _prevGlaciated = 0; _accumulator = 0;
    }

    public SurfaceTickResult? Tick(double timeMa, double deltaMa)
    {
        if (_state == null || _strat == null || deltaMa <= 0) return null;
        _accumulator += deltaMa;
        SurfaceTickResult? last = null;
        while (_accumulator >= minTick - TickEpsilon)
        {
            // Long ticks take longer steps: nothing here changes much faster than that.
            var whole = Math.Floor((_accumulator + TickEpsilon) / minTick) * minTick;
            var step = Math.Min(whole, Math.Max(minTick, MaxStepMa));
            _accumulator = Math.Max(0, _accumulator - step);
            last = Process(timeMa - _accumulator, step);
        }
        return last;
    }

    private SurfaceTickResult Process(double t, double dt)
    {
        var gl = _glacial.Tick(t, dt, _state!, _strat!, _rng);
        var er = _erosion.Tick(t, dt, _state!, _strat!, _rng, _glacial.MeltwaterLoad);
        var we = _weathering.Tick(t, dt, _state!, _strat!, _rng, _erosion.Swept);
        var pe = _pedogenesis.Tick(t, dt, _state!, _strat!);

        if (er.CellsAffected > 0)
            bus.Emit("EROSION_CYCLE", new { totalEroded = er.TotalEroded, totalDeposited = er.TotalDeposited, cellsAffected = er.CellsAffected });

        if (gl.GlaciatedCells > _prevGlaciated * 1.2 && gl.GlaciatedCells > 10)
        {
            bus.Emit("GLACIATION_ADVANCE", new { glaciatedCells = gl.GlaciatedCells, equilibriumLineAltitude = gl.EquilibriumLineAltitude });
            log.Record(new GeoLogEntry { TimeMa = t, Type = "GLACIATION_ADVANCE", Description = $"Glaciation advancing: {gl.GlaciatedCells} cells" });
        }
        _prevGlaciated = gl.GlaciatedCells;

        return new SurfaceTickResult { Erosion = er, Glacial = gl, Weathering = we, Pedogenesis = pe };
    }

    public GlacialEngine GetGlacialEngine() => _glacial;

    /// <summary>
    /// State carried between ticks that is not in <see cref="SimulationState"/>:
    /// [accumulator, glaciated cells, RNG (8), ice thickness per cell].
    /// </summary>
    public double[] CaptureTickState()
    {
        var ice = _glacial.IceThickness;
        var s = new double[2 + Xoshiro256ss.StateDoubles + ice.Length];
        s[0] = _accumulator;
        s[1] = _prevGlaciated;
        _rng.CopyStateTo(s.AsSpan(2));
        for (var i = 0; i < ice.Length; i++) s[2 + Xoshiro256ss.StateDoubles + i] = ice[i];
        return s;
    }

    /// <summary>Restore <see cref="CaptureTickState"/> output; missing trailing values are left alone.</summary>
    public void RestoreTickState(double[]? s)
    {
        const int iceStart = 2 + Xoshiro256ss.StateDoubles;
        if (s == null) return;
        if (s.Length > 0) _accumulator = s[0];
        if (s.Length > 1) _prevGlaciated = (int)s[1];
        if (s.Length >= iceStart) _rng.RestoreStateFrom(s.AsSpan(2));
        var ice = _glacial.IceThickness;
        if (s.Length < iceStart + ice.Length) return;
        for (var i = 0; i < ice.Length; i++) ice[i] = (float)s[iceStart + i];
    }
}

public sealed class SurfaceTickResult
{
    public ErosionResult Erosion { get; set; } = new();
    public GlacialResult Glacial { get; set; } = new();
    public WeatheringResult Weathering { get; set; } = new();
    public PedogenesisResult Pedogenesis { get; set; } = new();
}
