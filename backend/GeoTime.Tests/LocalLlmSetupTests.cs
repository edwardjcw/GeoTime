using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using GeoTime.Api.Llm;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace GeoTime.Tests;

/// <summary>
/// Unit tests for <see cref="LocalLlmSetupService"/>:
/// covers the GGUF validation path, download resume behaviour, and error propagation.
/// No test starts Ollama, runs an installer or uses the network: processes and HTTP are faked.
/// </summary>
public class LocalLlmSetupTests
{
    // ── GGUF validation ───────────────────────────────────────────────────────

    [Fact]
    public async Task LlamaSharpProvider_InvalidMagicBytes_NeedsSetupTrue()
    {
        var path = Path.GetTempFileName();
        try
        {
            // Write an invalid 4-byte magic (not "GGUF")
            await File.WriteAllBytesAsync(path, [0x00, 0x01, 0x02, 0x03]);

            var settings = BuildSettings(llamaSharpModelPath: path);
            var provider = new LlamaSharpProvider(settings);

            var status = await provider.GetStatusAsync();
            Assert.False(status.IsReady);
            Assert.True(status.NeedsSetup);
            Assert.Contains("Invalid GGUF", status.StatusMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LlamaSharpProvider_ValidGgufMagic_InferenceUnavailable()
    {
        var path = Path.GetTempFileName();
        try
        {
            // Write a valid GGUF magic
            await File.WriteAllBytesAsync(path, [(byte)'G', (byte)'G', (byte)'U', (byte)'F', 0x00]);

            var settings = BuildSettings(llamaSharpModelPath: path);
            var provider = new LlamaSharpProvider(settings);

            var status = await provider.GetStatusAsync();
            Assert.False(status.IsReady);
            Assert.False(status.NeedsSetup);
            Assert.False(provider.IsAvailable);
            Assert.Contains("inference is unavailable", status.StatusMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── Setup service — error path ────────────────────────────────────────────

    [Fact]
    public async Task LlamaSharpSetup_DownloadFails_EmitsError()
    {
        using var model = new TempModel();
        var service = new LocalLlmSetupService(model.Settings, new HttpClient(new AlwaysFailHandler()), new FakeProcesses());

        var events = await Drain(service.StartSetup("LlamaSharp"));

        Assert.True(events[^1].IsError);
        Assert.Contains("Connection refused", events[^1].ErrorMessage);
    }

    [Fact]
    public void SetupService_GetProgressReader_ReturnsNullBeforeSetupStarted()
    {
        var service = new LocalLlmSetupService(BuildSettings(), new HttpClient(new AlwaysFailHandler()), new FakeProcesses());

        // Nothing started yet for "Ollama"
        Assert.Null(service.GetProgressReader("Ollama"));
    }

    // ── Ollama setup, with fake processes and HTTP ────────────────────────────

    [Fact]
    public async Task OllamaSetup_GetProgressReader_ReturnsReaderAfterStart()
    {
        var processes = new FakeProcesses { PullLines = ["pulling abc:  40% ▕██", "success"] };
        var service   = new LocalLlmSetupService(
            BuildSettings(), new HttpClient(new StubHttpHandler(_ => Ok("{}"))), processes);

        service.StartSetup("Ollama");
        var reader = service.GetProgressReader("Ollama");
        Assert.NotNull(reader);

        var events = await Drain(reader);
        Assert.True(events[^1].IsComplete);
        Assert.Contains(events, e => e.PercentTotal == 70 && e.Detail.Contains("40%"));
        Assert.Equal(["--version", "pull gemma3"], processes.Commands); // already running: no 'serve'
    }

    [Fact]
    public async Task OllamaSetup_PullFails_ReportsLastErrorLine()
    {
        var processes = new FakeProcesses { PullExitCode = 1, PullError = "\x1b[2Kpulling\nError: no such model\n" };
        var service   = new LocalLlmSetupService(
            BuildSettings(), new HttpClient(new StubHttpHandler(_ => Ok("{}"))), processes);

        var events = await Drain(service.StartSetup("Ollama"));

        Assert.True(events[^1].IsError);
        Assert.Equal("'ollama pull' failed: Error: no such model", events[^1].ErrorMessage);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.OK, false)]
    public async Task OllamaSetup_BadDownloadOrSignature_NeverRunsInstaller(HttpStatusCode status, bool trusted)
    {
        // Elsewhere the installer is a shell script, which has no signature to check.
        if (!trusted && !OperatingSystem.IsWindows()) return;

        var processes = new FakeProcesses { Installed = false };
        var http      = new HttpClient(new StubHttpHandler(_ =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("not an installer") })));
        var service   = new LocalLlmSetupService(BuildSettings(), http, processes, new FakeVerifier(trusted));

        var events = await Drain(service.StartSetup("Ollama"));

        Assert.True(events[^1].IsError);
        Assert.Contains(trusted ? "HTTP 404" : "untrusted", events[^1].ErrorMessage);
        Assert.Equal(["--version"], processes.Commands);
    }

    [Fact]
    public void InstallerVerifier_UnsignedFile_IsRefused()
    {
        if (!OperatingSystem.IsWindows()) return;
        // A real program without an Authenticode signature: this test assembly.
        Assert.Throws<InvalidOperationException>(() =>
            new OllamaInstallerVerifier().EnsureTrusted(typeof(LocalLlmSetupTests).Assembly.Location));
    }

    [Theory]
    [InlineData("CN=Ollama Inc., O=Ollama Inc., L=Toronto, S=Ontario, C=CA", true)]
    [InlineData("CN=Ollama Inc., O=Someone Else Ltd., C=CA", false)]
    [InlineData("CN=Ollama Inc., C=CA", false)]
    [InlineData("O=Ollama Inc. Fan Club, C=CA", false)]
    public void InstallerVerifier_ChecksPublisherOrganization(string subject, bool expected)
    {
        Assert.Equal(expected, OllamaInstallerVerifier.IsOllama(new X500DistinguishedName(subject)));
    }

    [Fact]
    public async Task ProcessRunner_LargeOutputOnBothPipes_DoesNotDeadlock()
    {
        // Far more than a pipe buffer on stderr, and then on stdout.
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/d", "/q", "/c", "(for /l %i in (1,1,3000) do @echo error-line-of-some-length-%i 1>&2) & (for /l %i in (1,1,3000) do @echo output-line-of-some-length-%i) & exit 3" })
            : ("sh", new[] { "-c", "i=0; while [ $i -lt 3000 ]; do echo error-line-of-some-length-$i >&2; i=$((i+1)); done; i=0; while [ $i -lt 3000 ]; do echo output-line-of-some-length-$i; i=$((i+1)); done; exit 3" });

        var lines  = 0;
        var result = await new SetupProcessRunner().RunAsync(exe, args, _ => lines++)
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(6000, lines);
        Assert.Contains("output-line-of-some-length-2999", result.Output);
        Assert.Contains("error-line-of-some-length-2999", result.Error);
    }

    // ── GGUF download ─────────────────────────────────────────────────────────

    private static readonly byte[] Model = [.. "GGUF"u8, .. Enumerable.Range(0, 200).Select(i => (byte)i)];

    /// <summary>Serve <see cref="Model"/>, honouring range requests or ignoring them.</summary>
    private static HttpClient ModelServer(bool supportsRanges, List<long?>? offsets = null) =>
        new(new StubHttpHandler(request =>
        {
            var from = request.Headers.Range?.Ranges.Single().From;
            offsets?.Add(from);
            HttpResponseMessage response;
            if (from is null || !supportsRanges)
            {
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Model) };
            }
            else if (from >= Model.Length)
            {
                response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
                    { Content = new ByteArrayContent([]) };
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(Model.Length);
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    { Content = new ByteArrayContent(Model[(int)from.Value..]) };
                response.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(from.Value, Model.Length - 1, Model.Length);
            }
            return Task.FromResult(response);
        }));

    [Theory]
    [InlineData(0, true)]    // nothing yet
    [InlineData(50, true)]   // 206: append
    [InlineData(50, false)]  // 200: server ignored the range, start again
    [InlineData(204, true)]  // 416: already complete
    [InlineData(300, true)]  // 416 for a longer file than the remote one: start again
    public async Task GgufDownload_PartialFile_EndsWithExactModel(int partBytes, bool supportsRanges)
    {
        using var model = new TempModel();
        if (partBytes > 0)
            File.WriteAllBytes(model.PartPath, [.. Model.Concat(new byte[300]).Take(partBytes)]);
        var service = new LocalLlmSetupService(model.Settings, ModelServer(supportsRanges), new FakeProcesses());

        var events = await Drain(service.StartSetup("LlamaSharp"));

        Assert.True(events[^1].IsComplete, events[^1].ErrorMessage);
        Assert.Equal(Model, File.ReadAllBytes(model.Path));
        Assert.False(File.Exists(model.PartPath));
    }

    [Fact]
    public async Task GgufDownload_CompleteModelPresent_IsNotDownloadedAgain()
    {
        using var model = new TempModel();
        File.WriteAllBytes(model.Path, Model);
        var offsets = new List<long?>();
        var service = new LocalLlmSetupService(model.Settings, ModelServer(true, offsets), new FakeProcesses());

        var events = await Drain(service.StartSetup("LlamaSharp"));

        Assert.True(events[^1].IsComplete, events[^1].ErrorMessage);
        Assert.Equal([Model.Length], offsets);
    }

    [Fact]
    public async Task GgufDownload_NotAModel_LeavesNoFileBehind()
    {
        using var model = new TempModel();
        var http    = new HttpClient(new StubHttpHandler(_ => Ok("<html>sign in</html>")));
        var service = new LocalLlmSetupService(model.Settings, http, new FakeProcesses());

        var events = await Drain(service.StartSetup("LlamaSharp"));

        Assert.True(events[^1].IsError);
        Assert.False(File.Exists(model.Path));
        Assert.False(File.Exists(model.PartPath));
    }

    // ── Progress endpoint ─────────────────────────────────────────────────────

    [Fact]
    public async Task SetupProgressStream_UsesCamelCaseNames()
    {
        using var model   = new TempModel();
        using var factory = new WebApplicationFactory<GeoTime.Api.Program>().WithWebHostBuilder(b =>
            b.ConfigureServices(services => services.AddSingleton(new LocalLlmSetupService(
                model.Settings, new HttpClient(new AlwaysFailHandler()), new FakeProcesses()))));
        using var client = factory.CreateClient();

        (await client.PostAsync("/api/llm/setup/LlamaSharp", null)).EnsureSuccessStatusCode();
        var body = await client.GetStringAsync("/api/llm/setup/LlamaSharp/progress");

        var last = JsonSerializer.Deserialize<JsonElement>(
            body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)[^1]["data: ".Length..]);
        Assert.True(last.GetProperty("isError").GetBoolean());
        Assert.False(last.GetProperty("isComplete").GetBoolean());
        foreach (var name in new[] { "step", "percentTotal", "detail", "errorMessage" })
            Assert.True(last.TryGetProperty(name, out _), name);
    }

    // ── LlmSetupProgress record ───────────────────────────────────────────────

    [Fact]
    public void LlmSetupProgress_Properties_Roundtrip()
    {
        var p = new LlmSetupProgress("Downloading", 42, "detail text", false, false, null);
        Assert.Equal("Downloading", p.Step);
        Assert.Equal(42, p.PercentTotal);
        Assert.Equal("detail text", p.Detail);
        Assert.False(p.IsComplete);
        Assert.False(p.IsError);
        Assert.Null(p.ErrorMessage);
    }

    [Fact]
    public void LlmSetupProgress_ErrorProgress_HasMessage()
    {
        var p = new LlmSetupProgress("Error", 0, "", false, true, "something went wrong");
        Assert.True(p.IsError);
        Assert.Equal("something went wrong", p.ErrorMessage);
    }

    // ── Fakes ─────────────────────────────────────────────────────────────────

    private static Task<HttpResponseMessage> Ok(string body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

    private static async Task<List<LlmSetupProgress>> Drain(ChannelReader<LlmSetupProgress> reader)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var events = new List<LlmSetupProgress>();
        await foreach (var e in reader.ReadAllAsync(cts.Token)) events.Add(e);
        return events;
    }

    /// <summary>Records commands instead of running them.</summary>
    private sealed class FakeProcesses : ISetupProcessRunner
    {
        public bool Installed { get; init; } = true;
        public string[] PullLines { get; init; } = [];
        public int PullExitCode { get; init; }
        public string PullError { get; init; } = "";
        public List<string> Commands { get; } = [];

        public Task<SetupProcessResult> RunAsync(string exe, IReadOnlyList<string> args, Action<string>? onLine = null)
        {
            Commands.Add(string.Join(' ', args));
            if (args[0] == "pull")
            {
                foreach (var line in PullLines) onLine?.Invoke(line);
                return Task.FromResult(new SetupProcessResult(PullExitCode, "", PullError));
            }
            return Installed
                ? Task.FromResult(new SetupProcessResult(0, "ollama version is 0.0-test", ""))
                : throw new InvalidOperationException("not installed");
        }

        public void StartDetached(string exe, IReadOnlyList<string> args) => Commands.Add(string.Join(' ', args));
    }

    private sealed class FakeVerifier(bool trusted) : IInstallerVerifier
    {
        public void EnsureTrusted(string path)
        {
            if (!trusted) throw new InvalidOperationException("untrusted");
        }
    }

    /// <summary>A temporary model location with settings that point to it.</summary>
    private sealed class TempModel : IDisposable
    {
        private const string Url = "https://models.example/model.gguf";
        private readonly TempSettings _temp = new();

        public string Path { get; }
        public string PartPath { get; }
        public LlmSettingsService Settings { get; }

        public TempModel()
        {
            Path = System.IO.Path.Combine(_temp.Directory, "model.gguf");
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Url)))[..8].ToLowerInvariant();
            PartPath = $"{Path}.{hash}.part";
            Settings = new LlmSettingsService(_temp.Configuration);
            Settings.UpdateProviderConfig("LlamaSharp", new ProviderSettings { ModelPath = Path, ModelUrl = Url });
        }

        public void Dispose() => _temp.Dispose();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static LlmSettingsService BuildSettings(
        string? llamaSharpModelPath = null,
        string? ollamaBaseUrl       = null)
    {
        var settings = new LlmSettingsService(new EmptyConfiguration());
        if (llamaSharpModelPath != null)
            settings.UpdateProviderConfig("LlamaSharp", new ProviderSettings(
                ApiKey: null, Model: null, BaseUrl: null, ModelPath: llamaSharpModelPath,
                ModelUrl: null, ContextSize: null, GpuLayers: null));
        if (ollamaBaseUrl != null)
            settings.UpdateProviderConfig("Ollama", new ProviderSettings(
                ApiKey: null, Model: "gemma3", BaseUrl: ollamaBaseUrl,
                ModelPath: null, ModelUrl: null, ContextSize: null, GpuLayers: null));
        return settings;
    }

    /// <summary>Empty IConfiguration implementation for test use.</summary>
    private sealed class EmptyConfiguration : Microsoft.Extensions.Configuration.IConfiguration
    {
        public string? this[string key] { get => null; set { } }
        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => new NullChangeToken();
        public IEnumerable<Microsoft.Extensions.Configuration.IConfigurationSection> GetChildren() => [];
        public Microsoft.Extensions.Configuration.IConfigurationSection GetSection(string key) => new EmptySection(key);

        private sealed class EmptySection(string key)
            : Microsoft.Extensions.Configuration.IConfigurationSection
        {
            public string? this[string k] { get => null; set { } }
            public string Key => key;
            public string Path => key;
            public string? Value { get => null; set { } }
            public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => new NullChangeToken();
            public IEnumerable<Microsoft.Extensions.Configuration.IConfigurationSection> GetChildren() => [];
            public Microsoft.Extensions.Configuration.IConfigurationSection GetSection(string k) => new EmptySection(k);
        }

        private sealed class NullChangeToken : Microsoft.Extensions.Primitives.IChangeToken
        {
            public bool HasChanged => false;
            public bool ActiveChangeCallbacks => false;
            public IDisposable RegisterChangeCallback(Action<object?> callback, object? state) => NullDisposable.Instance;
        }

        private sealed class NullDisposable : IDisposable
        {
            public static readonly NullDisposable Instance = new();
            public void Dispose() { }
        }
    }

    /// <summary>HttpMessageHandler that always throws a connection-refused exception.</summary>
    private sealed class AlwaysFailHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
            => Task.FromException<HttpResponseMessage>(
                new HttpRequestException("Connection refused", null, HttpStatusCode.ServiceUnavailable));
    }
}
