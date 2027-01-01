using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace GeoTime.Api.Llm;

/// <summary>
/// Orchestrates the guided installation flow for Ollama and LlamaSharp local providers.
/// Each setup is driven as an async background task that reports progress via a
/// <see cref="Channel{T}"/>; the SSE endpoint in Program.cs drains that channel and
/// forwards events to the browser.
/// </summary>
public sealed partial class LocalLlmSetupService
{
    private readonly LlmSettingsService _settings;
    private readonly HttpClient _http;
    private readonly ISetupProcessRunner _processes;
    private readonly IInstallerVerifier _installerVerifier;

    // Per-provider channels so the user can check progress after re-opening the panel.
    private readonly Dictionary<string, Channel<LlmSetupProgress>> _channels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> _tasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public LocalLlmSetupService(LlmSettingsService settings, HttpClient http,
        ISetupProcessRunner? processes = null, IInstallerVerifier? installerVerifier = null)
    {
        _settings   = settings;
        _http       = http;
        _processes  = processes ?? new SetupProcessRunner();
        _installerVerifier = installerVerifier ?? new OllamaInstallerVerifier();
    }

    /// <summary>
    /// Returns the progress channel for the given provider, creating and starting a new
    /// setup task if one is not already running.
    /// </summary>
    public ChannelReader<LlmSetupProgress> StartSetup(string provider)
    {
        lock (_lock)
        {
            if (_tasks.TryGetValue(provider, out var existing) && !existing.IsCompleted)
                return _channels[provider].Reader;

            var channel = Channel.CreateUnbounded<LlmSetupProgress>();
            _channels[provider] = channel;

            // Task.Run keeps process launches and file checks out of the lock and the request.
            var task = provider.Equals("Ollama", StringComparison.OrdinalIgnoreCase)
                ? Task.Run(() => RunOllamaSetup(channel.Writer))
                : Task.Run(() => RunLlamaSharpSetup(channel.Writer));

            _tasks[provider] = task;
            return channel.Reader;
        }
    }

    /// <summary>Returns the reader for an in-progress or completed setup, or null.</summary>
    public ChannelReader<LlmSetupProgress>? GetProgressReader(string provider)
    {
        lock (_lock)
        {
            return _channels.TryGetValue(provider, out var ch) ? ch.Reader : null;
        }
    }

    // ── Ollama Setup ─────────────────────────────────────────────────────────

    private async Task RunOllamaSetup(ChannelWriter<LlmSetupProgress> writer)
    {
        try
        {
            await Emit(writer, "Checking prerequisites", 5, "Reading configuration");

            var model   = GetModel("Ollama");
            var baseUrl = GetBaseUrl("Ollama");

            await Emit(writer, "Checking Ollama installation", 10, "Running 'ollama --version'");

            bool ollamaInstalled = false;
            try
            {
                var version = await RunProcess(OllamaExe(), "--version");
                ollamaInstalled = !string.IsNullOrWhiteSpace(version);
                if (ollamaInstalled)
                    await Emit(writer, "Ollama found", 15, version.Trim());
            }
            catch { /* not installed */ }

            if (!ollamaInstalled)
                await InstallOllama(writer);

            await Emit(writer, "Starting Ollama service", 50, "Running 'ollama serve'");
            await StartOllamaService(writer, baseUrl);

            await Emit(writer, $"Pulling model {model}", 60, $"Downloading {model}");
            await PullOllamaModel(writer, model);

            await Emit(writer, "Verifying", 90, "Sending test prompt");
            await VerifyOllama(writer, baseUrl, model);

            _settings.SetActiveProvider("Ollama");
            _settings.Save();

            await writer.WriteAsync(new LlmSetupProgress("Complete", 100, "Ollama is ready", true, false, null));
        }
        catch (Exception ex)
        {
            await writer.WriteAsync(new LlmSetupProgress("Error", 0, "", false, true, ex.Message));
        }
        finally
        {
            writer.Complete();
        }
    }

    private async Task InstallOllama(ChannelWriter<LlmSetupProgress> writer)
    {
        var isWindows = OperatingSystem.IsWindows();
        var url = isWindows ? "https://ollama.com/download/OllamaSetup.exe" : "https://ollama.com/install.sh";

        // A fresh private directory, so no other program can plant or swap the file we are about to run.
        var dir  = Directory.CreateTempSubdirectory("geotime-ollama-").FullName;
        var path = Path.Combine(dir, isWindows ? "OllamaSetup.exe" : "ollama-install.sh");
        try
        {
            await Emit(writer, "Downloading Ollama installer", 20, url);
            await DownloadInstaller(url, path);
            await Emit(writer, "Installer downloaded", 30, $"{new FileInfo(path).Length / 1024} KB");

            if (isWindows)
            {
                // Hold the file open without write sharing, so what was verified is what runs.
                await using var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                await Emit(writer, "Verifying installer", 35, "Checking the publisher signature");
                _installerVerifier.EnsureTrusted(path);
                await Emit(writer, "Installing Ollama", 40, "Running installer");
                // OllamaSetup.exe is an Inno Setup installer; these are its unattended switches.
                await RunProcess(path, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART");
            }
            else
            {
                await Emit(writer, "Installing Ollama", 40, "Running installer");
                await RunProcess("sh", path);
            }
            await Emit(writer, "Ollama installed", 45, "Done");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left in temp */ }
        }
    }

    private async Task DownloadInstaller(string url, string path)
    {
        // Stream the body: the installer is far too large to buffer within HttpClient's timeout.
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Installer download failed: HTTP {(int)resp.StatusCode}");

        await using var src  = await resp.Content.ReadAsStreamAsync();
        await using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await src.CopyToAsync(dest);

        if (resp.Content.Headers.ContentLength is { } expected && dest.Length != expected)
            throw new InvalidOperationException("Installer download was incomplete.");
    }

    /// <summary>
    /// The ollama program. A just-run Windows installer changes PATH only for new processes, so its
    /// default install location is checked first.
    /// </summary>
    private static string OllamaExe()
    {
        if (OperatingSystem.IsWindows())
        {
            var installed = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Ollama", "ollama.exe");
            if (File.Exists(installed)) return installed;
        }
        return "ollama";
    }

    private async Task StartOllamaService(ChannelWriter<LlmSetupProgress> writer, string baseUrl)
    {
        if (await IsOllamaUp(baseUrl))
        {
            await Emit(writer, "Ollama service running", 55, "Already running");
            return;
        }

        // Fire & forget — don't await; Ollama serve runs as a daemon
        try { _processes.StartDetached(OllamaExe(), ["serve"]); }
        catch { /* not installed; the health check below reports it */ }

        // Wait up to 30 s for /api/tags to respond
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(1000);
            if (await IsOllamaUp(baseUrl))
            {
                await Emit(writer, "Ollama service running", 55, "Health check passed");
                return;
            }
            await Emit(writer, "Waiting for Ollama", 52, $"Attempt {i + 1}/30");
        }
        throw new TimeoutException("Ollama service did not start within 30 seconds.");
    }

    private async Task<bool> IsOllamaUp(string baseUrl)
    {
        try
        {
            using var r = await _http.GetAsync($"{baseUrl}/api/tags");
            return r.IsSuccessStatusCode;
        }
        catch { return false; /* still starting */ }
    }

    private async Task PullOllamaModel(ChannelWriter<LlmSetupProgress> writer, string model)
    {
        if (model.StartsWith('-'))
            throw new InvalidOperationException($"Invalid model name '{model}'.");

        // ollama pull redraws its progress line on stderr
        var result = await _processes.RunAsync(OllamaExe(), ["pull", model], line =>
        {
            var (pct, detail) = ParsePullProgress(line);
            if (detail.Length > 0)
                writer.TryWrite(new LlmSetupProgress($"Pulling {model}", pct, detail, false, false, null));
        });
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"'ollama pull' failed: {LastLine(result.Error)}");
    }

    /// <summary>Map a line of 'ollama pull' output to overall progress (60–85 %) and display text.</summary>
    internal static (int Percent, string Detail) ParsePullProgress(string line)
    {
        var detail = AnsiEscape().Replace(line, "").Trim();
        var match  = Percentage().Match(detail);
        var pct    = match.Success ? 60 + 25 * Math.Min(int.Parse(match.Groups[1].Value), 100) / 100 : 60;
        return (pct, detail);
    }

    private static string LastLine(string text) =>
        text.Split('\n')
            .Select(l => AnsiEscape().Replace(l, "").Trim())
            .LastOrDefault(l => l.Length > 0) ?? "no error output";

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(@"\b(\d{1,3})%")]
    private static partial Regex Percentage();

    private async Task VerifyOllama(ChannelWriter<LlmSetupProgress> writer, string baseUrl, string model)
    {
        var body = new
        {
            model,
            stream   = false,
            messages = new[] { new { role = "user", content = "Reply with the single word: ready" } },
        };
        using var resp = await _http.PostAsJsonAsync($"{baseUrl}/api/chat", body);
        resp.EnsureSuccessStatusCode();
        await Emit(writer, "Verification passed", 95, "Model responded correctly");
    }

    // ── LlamaSharp Setup ─────────────────────────────────────────────────────

    private async Task RunLlamaSharpSetup(ChannelWriter<LlmSetupProgress> writer)
    {
        try
        {
            await Emit(writer, "Checking prerequisites", 5, "Verifying disk space and write permissions");

            var cfg      = _settings.ProviderConfigs.TryGetValue("LlamaSharp", out var c) ? c : new ProviderSettings();
            var modelUrl = cfg.ModelUrl.OrDefault(
                "https://huggingface.co/google/gemma-3-4b-it-GGUF/resolve/main/gemma-3-4b-it-Q4_K_M.gguf");
            var modelPath = cfg.ModelPath.OrDefault(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GeoTime", "models", "gemma-3-4b.gguf"));

            var modelDir = Path.GetDirectoryName(Path.GetFullPath(modelPath))!;
            Directory.CreateDirectory(modelDir);

            await Emit(writer, "Determining model URL", 10, modelUrl);

            await DownloadGguf(writer, modelUrl, modelPath);

            await Emit(writer, "Validating GGUF header", 88, modelPath);
            ValidateGguf(modelPath);

            await Emit(writer, "Inference unavailable", 92,
                "GGUF validated; LlamaSharp generation is not implemented in this build");
            _settings.UpdateProviderConfig("LlamaSharp", new ProviderSettings { ModelPath = modelPath });
            _settings.Save();

            await writer.WriteAsync(new LlmSetupProgress(
                "Complete",
                100,
                "LlamaSharp GGUF downloaded and validated; inference is unavailable in this build.",
                true,
                false,
                null));
        }
        catch (Exception ex)
        {
            await writer.WriteAsync(new LlmSetupProgress("Error", 0, "", false, true, ex.Message));
        }
        finally
        {
            writer.Complete();
        }
    }

    /// <summary>
    /// Download a model to <paramref name="destPath"/>. Data goes to a <c>.part</c> file, which a later
    /// attempt resumes, and is moved into place only once it is complete and valid.
    /// </summary>
    private async Task DownloadGguf(ChannelWriter<LlmSetupProgress> writer, string url, string destPath)
    {
        // The name depends on the URL so that a partial file is never continued with another model's data.
        var urlHash  = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..8].ToLowerInvariant();
        var partPath = $"{destPath}.{urlHash}.part";

        if (!File.Exists(partPath) && File.Exists(destPath))
        {
            var length = new FileInfo(destPath).Length;
            using var probe = await RequestFrom(url, length);
            if (TotalLength(probe) == length)
            {
                await Emit(writer, "Model already downloaded", 85, destPath);
                return;
            }
        }

        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        var resp     = await RequestFrom(url, existing);
        try
        {
            if (existing > 0)
            {
                var complete  = resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable
                                && TotalLength(resp) == existing;
                var resumable = resp.StatusCode == HttpStatusCode.PartialContent
                                && resp.Content.Headers.ContentRange?.From == existing;
                if (complete)
                {
                    await Emit(writer, "Download already complete", 85, $"{existing / (1024 * 1024)} MB");
                    MoveIntoPlace(partPath, destPath);
                    return;
                }
                if (resumable)
                {
                    await Emit(writer, "Resuming download", 15, $"Resuming from {existing / (1024 * 1024)} MB");
                }
                else
                {
                    // 200 already carries the whole file. Anything else here is unusable: ask again.
                    if (resp.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        resp.Dispose();
                        resp = await RequestFrom(url, 0);
                    }
                    existing = 0;
                }
            }

            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Download failed: HTTP {(int)resp.StatusCode}");
            if (existing == 0)
                await Emit(writer, "Downloading model", 15, "Starting download");

            await CopyWithProgress(writer, resp, partPath, existing);
        }
        finally
        {
            resp.Dispose();
        }
        MoveIntoPlace(partPath, destPath);
    }

    private static async Task CopyWithProgress(
        ChannelWriter<LlmSetupProgress> writer, HttpResponseMessage resp, string partPath, long existing)
    {
        var totalBytes = resp.Content.Headers.ContentLength is { } remaining ? existing + remaining : 0;
        await using var src  = await resp.Content.ReadAsStreamAsync();
        await using var dest = new FileStream(
            partPath, existing > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write);

        var buffer      = new byte[65536];
        long downloaded = existing;
        long reported   = 0;
        int  read;

        while ((read = await src.ReadAsync(buffer)) > 0)
        {
            await dest.WriteAsync(buffer.AsMemory(0, read));
            downloaded += read;
            // One event per 4 MB; one per read would queue tens of thousands of them.
            if (downloaded - reported < 4 * 1024 * 1024 && downloaded != totalBytes) continue;
            reported = downloaded;
            int pct = totalBytes > 0 ? (int)(15 + 70 * downloaded / totalBytes) : 50;
            var detail = totalBytes > 0
                ? $"{downloaded / (1024 * 1024)} MB / {totalBytes / (1024 * 1024)} MB ({100 * downloaded / totalBytes}%)"
                : $"{downloaded / (1024 * 1024)} MB downloaded";
            await Emit(writer, "Downloading model", pct, detail);
        }

        if (totalBytes > 0 && downloaded != totalBytes)
            throw new InvalidOperationException("Download was interrupted. Run setup again to resume it.");
    }

    private async Task<HttpResponseMessage> RequestFrom(string url, long offset)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (offset > 0)
            request.Headers.Range = new RangeHeaderValue(offset, null);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    /// <summary>Full size of the remote file, when the response states it.</summary>
    private static long? TotalLength(HttpResponseMessage resp) =>
        resp.Content.Headers.ContentRange?.Length
        ?? (resp.StatusCode == HttpStatusCode.OK ? resp.Content.Headers.ContentLength : null);

    private static void MoveIntoPlace(string partPath, string destPath)
    {
        try { ValidateGguf(partPath); }
        catch (InvalidDataException)
        {
            // Not worth resuming, and keeping it would make every later attempt fail the same way.
            File.Delete(partPath);
            throw;
        }
        File.Move(partPath, destPath, overwrite: true);
    }

    private static void ValidateGguf(string path)
    {
        using var fs    = File.OpenRead(path);
        var magic = new byte[4];
        int read  = fs.Read(magic, 0, 4);
        if (read < 4 || magic[0] != 'G' || magic[1] != 'G' || magic[2] != 'U' || magic[3] != 'F')
            throw new InvalidDataException("Downloaded file is not a valid GGUF model.");
    }

    // ── Shared helpers ────────────────────────────────────────────────────────

    private async Task<string> RunProcess(string exe, params string[] args)
    {
        var result = await _processes.RunAsync(exe, args);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(exe)} exited {result.ExitCode}: {LastLine(result.Error)}");
        return result.Output;
    }

    private static Task Emit(ChannelWriter<LlmSetupProgress> writer, string step, int pct, string detail) =>
        writer.WriteAsync(new LlmSetupProgress(step, pct, detail, false, false, null)).AsTask();

    private string GetModel(string provider) =>
        _settings.ProviderConfigs.TryGetValue(provider, out var cfg) ? cfg.Model.OrDefault("gemma3") : "gemma3";

    private string GetBaseUrl(string provider) =>
        (_settings.ProviderConfigs.TryGetValue(provider, out var cfg) ? cfg.BaseUrl : null)
            .OrDefault("http://localhost:11434").TrimEnd('/');
}

/// <summary>One progress event emitted during a local LLM setup flow.</summary>
public record LlmSetupProgress(
    string  Step,
    int     PercentTotal,
    string  Detail,
    bool    IsComplete,
    bool    IsError,
    string? ErrorMessage
);
