using GeoTime.Core.Compute;
using GeoTime.Core.Models;
using GeoTime.Core.Kernel;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Phase 4 orchestrator: climate + weather pipeline.</summary>
public sealed class AtmosphereEngine(EventBus bus, EventLog log, uint seed, int gridSize, double minTick = 1.0, GpuComputeService? gpu = null)
{
    private readonly ClimateEngine _climate = new(gridSize, gpu);
    private readonly WeatherEngine _weather = new(gridSize);
    private readonly Xoshiro256ss _rng = new(seed);

    private SimulationState? _state;
    private AtmosphericComposition? _atmo;
    private double _accumulator;
    private bool _prevIceAge;

    /// <summary>Global mean temperatures (C) that start and end an ice age.</summary>
    private const double ICE_AGE_ONSET_TEMP = 8;
    private const double ICE_AGE_END_TEMP = 9;

    public void Initialize(SimulationState state, AtmosphericComposition atmo)
    {
        _state = state; _atmo = atmo; _accumulator = 0; _prevIceAge = false;
    }

    public AtmosphereTickResult? Tick(double timeMa, double deltaMa)
    {
        if (_state == null || _atmo == null || deltaMa <= 0) return null;
        _accumulator += deltaMa;
        AtmosphereTickResult? last = null;
        while (_accumulator >= minTick - SurfaceEngine.TickEpsilon) { _accumulator = Math.Max(0, _accumulator - minTick); last = Process(timeMa - _accumulator, minTick); }
        return last;
    }

    /// <summary>Cross-tick state: [accumulator, in ice age, RNG (8)].</summary>
    public double[] CaptureTickState()
    {
        var s = new double[2 + Xoshiro256ss.StateDoubles];
        s[0] = _accumulator;
        s[1] = _prevIceAge ? 1 : 0;
        _rng.CopyStateTo(s.AsSpan(2));
        return s;
    }

    /// <summary>Restore <see cref="CaptureTickState"/> output; missing trailing values are left alone.</summary>
    public void RestoreTickState(double[]? s)
    {
        if (s == null) return;
        if (s.Length > 0) _accumulator = s[0];
        if (s.Length > 1) _prevIceAge = s[1] != 0;
        if (s.Length > 2) _rng.RestoreStateFrom(s.AsSpan(2));
    }

    private AtmosphereTickResult Process(double t, double dt)
    {
        var cl = _climate.Tick(t, dt, _state!, _atmo!, _rng);
        var we = _weather.Tick(t, dt, _state!, _rng);

        bus.Emit("CLIMATE_UPDATE", new { meanTemperature = cl.MeanTemperature, co2Ppm = cl.CO2Ppm, iceAlbedoFeedback = cl.IceAlbedoFeedback });

        foreach (var c in we.TropicalCyclones)
        {
            bus.Emit("TROPICAL_CYCLONE_FORMED", new { lat = c.Lat, lon = c.Lon, intensity = c.Intensity });
            log.Record(new GeoLogEntry { TimeMa = t, Type = "TROPICAL_CYCLONE_FORMED", Description = $"Cat {c.Intensity} at {c.Lat:F1}°, {c.Lon:F1}°" });
        }

        if (cl.SnowballTriggered)
        {
            bus.Emit("SNOWBALL_EARTH", new { equatorialTemp = cl.EquatorialTemperature });
            log.Record(new GeoLogEntry { TimeMa = t, Type = "SNOWBALL_EARTH", Description = $"Equatorial temp {cl.EquatorialTemperature:F1}°C" });
        }

        // Hysteresis stops an ice age from flickering on and off around one threshold.
        var iceAge = cl.MeanTemperature < (_prevIceAge ? ICE_AGE_END_TEMP : ICE_AGE_ONSET_TEMP);
        if (iceAge && !_prevIceAge)
        {
            bus.Emit("ICE_AGE_ONSET", new { severity = cl.IceAlbedoFeedback });
            log.Record(new GeoLogEntry { TimeMa = t, Type = "ICE_AGE_ONSET", Description = $"Mean temp {cl.MeanTemperature:F1}°C" });
        }
        else if (!iceAge && _prevIceAge)
        {
            bus.Emit("ICE_AGE_END", new { });
            log.Record(new GeoLogEntry { TimeMa = t, Type = "ICE_AGE_END", Description = $"Mean temp recovered to {cl.MeanTemperature:F1}°C" });
        }
        _prevIceAge = iceAge;

        return new AtmosphereTickResult { Climate = cl, Weather = we };
    }
}

public sealed class AtmosphereTickResult
{
    public ClimateResult Climate { get; set; } = new();
    public WeatherResult Weather { get; set; } = new();
}
