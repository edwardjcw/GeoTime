namespace GeoTime.Api;

/// <summary>Validation shared by the REST endpoints and the SignalR hub.</summary>
public static class RequestLimits
{
    /// <summary>
    /// Longest time step simulated in one tick (Ma): one second at the UI's fastest rate of 100 Ma/s.
    /// Longer steps are shortened to this, so that one slow tick cannot make the next one slower still.
    /// </summary>
    public const double MaxDeltaMa = 100;

    /// <summary>Most steps one hub call may run.</summary>
    public const int MaxSteps = 1000;

    /// <summary>Most waypoints accepted for a cross-section path.</summary>
    public const int MaxPathPoints = 1000;

    /// <summary>False when the step is NaN, infinite, zero or negative; otherwise caps it.</summary>
    public static bool TryGetStep(double requestedMa, out double deltaMa)
    {
        deltaMa = Math.Min(requestedMa, MaxDeltaMa);
        return double.IsFinite(requestedMa) && requestedMa > 0;
    }
}
