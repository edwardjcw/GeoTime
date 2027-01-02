using GeoTime.Core.Engines;

namespace GeoTime.Tests;

public class VegetationTests
{
    [Fact]
    public void ComputeNPP_ZeroWithNoPrecip()
    {
        Assert.Equal(0, VegetationEngine.ComputeNPP(20, 0));
    }

    [Fact]
    public void ComputeNPP_PositiveWithGoodConditions()
    {
        var npp = VegetationEngine.ComputeNPP(25, 1500);
        Assert.True(npp > 0);
        Assert.True(npp <= 3000);
    }

    [Theory]
    [InlineData(27, 3000, 35, 40)] // rainforest
    [InlineData(0, 700, 4, 15)]    // boreal forest
    [InlineData(-8, 300, 0.1, 3)]  // tundra
    [InlineData(25, 80, 0, 1.5)]   // desert
    public void StandingBiomass_FollowsClimate(double temp, double precip, double least, double most)
        => Assert.InRange(VegetationEngine.StandingBiomass(VegetationEngine.ComputeNPP(temp, precip), 1, 0.21), least, most);

    [Fact]
    public void PlantsNeedSoilAndOxygen()
    {
        Assert.Equal(0, VegetationEngine.StandingBiomass(2000, 0, 0.21));
        Assert.Equal(0, VegetationEngine.StandingBiomass(2000, 1, 0.01));
        Assert.InRange(VegetationEngine.StandingBiomass(2000, 1, 0.04), 1, 0.6 * VegetationEngine.StandingBiomass(2000, 1, 0.21));

        var state = new GeoTime.Core.Models.SimulationState(8);
        Array.Fill(state.HeightMap, 200f);
        Array.Fill(state.TemperatureMap, 20f);
        Array.Fill(state.PrecipitationMap, 1200f);
        Array.Fill(state.SoilDepthMap, 1f);
        var air = new GeoTime.Core.Models.AtmosphericComposition { O2 = 1e-6 };
        var engine = new VegetationEngine(new GeoTime.Core.Kernel.EventBus(), new GeoTime.Core.Kernel.EventLog(), 1, 8);
        engine.Initialize(state, air);
        engine.Tick(-3000, 1);
        Assert.All(state.BiomassMap, b => Assert.Equal(0f, b));
        air.O2 = 0.1;
        engine.Tick(-2000, 1000);
        Assert.All(state.BiomassMap, b => Assert.Equal(0f, b)); // life has not left the water yet
        var saved = engine.CaptureTickState();
        engine = new VegetationEngine(new GeoTime.Core.Kernel.EventBus(), new GeoTime.Core.Kernel.EventLog(), 1, 8);
        engine.Initialize(state, air);
        engine.RestoreTickState(saved);
        engine.Tick(-1000, 1000);
        Assert.All(state.BiomassMap, b => Assert.True(b > 5));

        engine.Initialize(state, air);
        engine.RestoreTickState(saved[..^1]); // a save from before this was kept
        engine.Tick(-100, 1);
        Assert.All(state.BiomassMap, b => Assert.True(b > 5));
    }

    [Fact]
    public void ComputeFireProbability_ZeroWhenLowBiomass()
    {
        Assert.Equal(0, VegetationEngine.ComputeFireProbability(200, 5));
    }

    [Fact]
    public void ComputeFireProbability_IncreasesWithDryness()
    {
        var wet = VegetationEngine.ComputeFireProbability(800, 20);
        var dry = VegetationEngine.ComputeFireProbability(100, 20);
        Assert.True(dry > wet);
    }

    [Fact]
    public void ComputeFireProbability_CappedAtOne()
    {
        var p = VegetationEngine.ComputeFireProbability(10, 40);
        Assert.True(p <= 1.0);
    }
}
