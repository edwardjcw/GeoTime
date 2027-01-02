using GeoTime.Core;
using GeoTime.Core.Engines;

namespace GeoTime.Api;

/// <summary>
/// Everything the globe draws, in one response. Three float32 maps (height, temperature,
/// precipitation), five byte maps (plants, land ice, rock type, soil, cloud cover), then the oxygen share of the
/// air as a float32.
/// </summary>
public static class StateBundle
{
    /// <summary>Ice (m) and soil (m) that fill a byte; more looks the same.</summary>
    private const float FullIceM = 50, FullSoilM = 2;

    public static int ByteLength(int cells) => cells * (3 * sizeof(float) + 5) + sizeof(float);

    public static byte[] Build(SimulationOrchestrator sim)
    {
        var s = sim.State;
        var cells = s.CellCount;
        var bundle = new byte[ByteLength(cells)];
        var at = 0;
        foreach (var map in new[] { s.HeightMap, s.TemperatureMap, s.PrecipitationMap })
        {
            Buffer.BlockCopy(map, 0, bundle, at, cells * sizeof(float));
            at += cells * sizeof(float);
        }
        AddScaled(s.BiomassMap, (float)VegetationEngine.MAX_BIOMASS);
        AddScaled(sim.GetIceThickness(), FullIceM);
        s.RockTypeMap.CopyTo(bundle, at);
        at += cells;
        AddScaled(s.SoilDepthMap, FullSoilM);
        AddScaled(s.CloudCoverMap, 1);
        BitConverter.TryWriteBytes(bundle.AsSpan(at), (float)(sim.GetAtmosphere()?.O2 ?? 0));
        return bundle;

        void AddScaled(float[]? map, float full)
        {
            if (map != null)
                for (var i = 0; i < cells; i++) bundle[at + i] = (byte)(Math.Clamp(map[i] / full, 0, 1) * 255 + 0.5f);
            at += cells;
        }
    }
}
