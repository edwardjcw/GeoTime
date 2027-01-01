using System.Runtime.CompilerServices;
using GeoTime.Api.Llm;
using GeoTime.Core.Compute;

namespace GeoTime.Tests;

/// <summary>Process-wide defaults applied before any test runs.</summary>
internal static class TestEnvironment
{
    private static readonly string TempDir =
        Path.Combine(Path.GetTempPath(), $"geotime-tests-{Environment.ProcessId}-{Guid.NewGuid():N}");

    /// <summary>
    /// Run tests on the CPU accelerator unless a backend is chosen explicitly, so results do not
    /// depend on the machine's GPU. Set GEOTIME_COMPUTE=auto to exercise the GPU.
    /// LLM settings always go to a temporary file, never the developer's own, and start on the Template
    /// provider so that no test talks to a local Ollama or a paid API.
    /// </summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(GpuComputeService.ComputeEnvVar)))
            Environment.SetEnvironmentVariable(GpuComputeService.ComputeEnvVar, "cpu");

        Directory.CreateDirectory(TempDir);
        var settingsPath = Path.Combine(TempDir, "llm-settings.json");
        File.WriteAllText(settingsPath, """{ "ActiveProvider": "Template", "ProviderConfigs": {} }""");
        Environment.SetEnvironmentVariable(LlmSettingsService.SettingsPathEnvVar, settingsPath);

        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GEOTIME_PERF_LOG_DIR")))
            Environment.SetEnvironmentVariable("GEOTIME_PERF_LOG_DIR", Path.Combine(TempDir, "logs"));

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(TempDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left in temp */ }
        };
    }
}
