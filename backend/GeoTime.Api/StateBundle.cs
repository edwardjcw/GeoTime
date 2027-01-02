using GeoTime.Core;
using GeoTime.Core.Engines;

namespace GeoTime.Api;

/// <summary>
/// Everything the globe draws, in one response. Three float32 maps (height, temperature,
/// precipitation), eleven byte maps (plants, land ice, outcropping rock, soil, cloud cover, river discharge,
/// river direction, lake depth, eastward and northward wind, kind of cloud), then five float32: the shares of
/// oxygen, carbon dioxide and methane in the air, the time (Ma) and a number drawn from the seed.
/// </summary>
public static class StateBundle
{
    /// <summary>Ice (m) and soil (m) that fill a byte; more looks the same.</summary>
    private const float FullIceM = 50, FullSoilM = 2;
    /// <summary>River discharge (m³/s) is stored as this many steps per factor of ten.</summary>
    private const float StepsPerDecade = 40;
    public const byte NoRiver = 255;

    /// <summary>Wind (m/s) is stored in quarters, with calm at 128.</summary>
    private const float WindSteps = 4;
    private const int Calm = 128;

    public static int ByteLength(int cells) => cells * (3 * sizeof(float) + 11) + 5 * sizeof(float);

    public static byte[] Build(SimulationOrchestrator sim)
    {
        var s = sim.State;
        var cells = s.CellCount;
        var bundle = new byte[ByteLength(cells)];
        var at = 0;
        // What one sees on an ice sheet is its top, high above the rock that it weighs down, and as cold as that.
        float[] height = s.HeightMap, temperature = s.TemperatureMap;
        // The maps of the simulation hold the average of its short ice ages; the picture shows the moment.
        if (sim.GetIce() is { } glaciers)
        {
            var ice = glaciers.IceThickness;
            var warming = glaciers.RowWarming(sim.GetCurrentTime(), s);
            var seaFall = (float)glaciers.SeaFallM;
            height = (float[])height.Clone();
            temperature = (float[])temperature.Clone();
            for (var i = 0; i < cells; i++)
            {
                height[i] += seaFall;
                temperature[i] += (float)warming[i / s.GridSize];
                if (ice[i] <= 0) continue;
                var top = (float)GlacialEngine.IceSurface(ice[i]);
                height[i] += top;
                temperature[i] -= GlacialEngine.LAPSE_RATE * top / 1000;
            }
        }
        foreach (var map in new[] { height, temperature, s.PrecipitationMap })
        {
            Buffer.BlockCopy(map, 0, bundle, at, cells * sizeof(float));
            at += cells * sizeof(float);
        }
        AddScaled(s.BiomassMap, (float)VegetationEngine.MAX_BIOMASS);
        AddScaled(sim.GetIceThickness(), FullIceM);
        sim.GetOutcrops().CopyTo(bundle, at);
        at += cells;
        AddScaled(s.SoilDepthMap, FullSoilM);
        AddScaled(s.CloudCoverMap, 1);
        var water = sim.FindWater();
        for (var i = 0; i < cells; i++)
        {
            bundle[at + i] = (byte)Math.Clamp(StepsPerDecade * MathF.Log10(Math.Max(water.Discharge[i], 1)), 0, 255);
            bundle[at + cells + i] = water.Downstream[i] < 0 ? NoRiver : (byte)water.Downstream[i];
            bundle[at + 2 * cells + i] = (byte)Math.Clamp(MathF.Ceiling(water.LakeDepth[i]), 0, 255);
            bundle[at + 3 * cells + i] = (byte)Math.Clamp(Calm + WindSteps * s.WindUMap[i], 0, 255);
            bundle[at + 4 * cells + i] = (byte)Math.Clamp(Calm + WindSteps * s.WindVMap[i], 0, 255);
        }
        at += 5 * cells;
        s.CloudTypeMap.CopyTo(bundle, at);
        at += cells;
        var air = sim.GetAtmosphere();
        foreach (var value in new[] { air?.O2 ?? 0, air?.CO2 ?? 0, air?.CH4 ?? 0, sim.GetCurrentTime(), sim.GetCurrentSeed() % 9973 })
        {
            BitConverter.TryWriteBytes(bundle.AsSpan(at), (float)value);
            at += sizeof(float);
        }
        return bundle;

        void AddScaled(float[]? map, float full)
        {
            if (map != null)
                for (var i = 0; i < cells; i++) bundle[at + i] = (byte)(Math.Clamp(map[i] / full, 0, 1) * 255 + 0.5f);
            at += cells;
        }
    }
}
