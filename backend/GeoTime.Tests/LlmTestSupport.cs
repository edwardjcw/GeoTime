using GeoTime.Api.Llm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace GeoTime.Tests;

/// <summary>Answers HTTP requests from a delegate instead of the network.</summary>
internal sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        => respond(request);
}

/// <summary>A settings file in its own temporary directory, for tests that check what is stored.</summary>
internal sealed class TempSettings : IDisposable
{
    public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("geotime-llm-").FullName;
    public string Path => System.IO.Path.Combine(Directory, "llm-settings.json");

    public IConfiguration Configuration => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["GeoTime:LlmSettingsPath"] = Path })
        .Build();

    public WebApplicationFactory<GeoTime.Api.Program> CreateFactory() =>
        new WebApplicationFactory<GeoTime.Api.Program>().WithWebHostBuilder(b =>
            b.UseSetting("GeoTime:LlmSettingsPath", Path));

    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
}
