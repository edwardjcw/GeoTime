namespace GeoTime.Api;

/// <summary>
/// Decides which web pages may use this API. It can download and run installers and holds API keys,
/// so only pages served from this machine are allowed, plus any listed in <c>GeoTime:AllowedOrigins</c>.
/// </summary>
public sealed class LocalOriginPolicy(IConfiguration configuration)
{
    /// <summary>Host headers accepted unless <c>AllowedHosts</c> is configured (blocks DNS rebinding).</summary>
    public const string DefaultAllowedHosts = "localhost;127.0.0.1;[::1]";

    private readonly HashSet<string> _extraOrigins = new(
        (configuration.GetSection("GeoTime:AllowedOrigins").Get<string[]>() ?? []).Select(o => o.TrimEnd('/')),
        StringComparer.OrdinalIgnoreCase);

    public bool IsAllowed(string origin)
    {
        if (_extraOrigins.Contains(origin)) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && uri.Host is "localhost" or "127.0.0.1" or "[::1]";
    }

    /// <summary>
    /// CORS only hides responses from other sites: simple requests still run, and WebSockets are not
    /// covered at all. So anything that can change state is refused outright. Clients that are not
    /// browsers send no Origin header and are unaffected.
    /// </summary>
    public bool IsForbidden(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0 || IsAllowed(origin)) return false;

        var readOnly = HttpMethods.IsGet(request.Method)
            || HttpMethods.IsHead(request.Method)
            || HttpMethods.IsOptions(request.Method);
        return !readOnly || request.Path.StartsWithSegments("/hubs");
    }
}
