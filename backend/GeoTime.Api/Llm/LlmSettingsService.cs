using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GeoTime.Api.Llm;

/// <summary>
/// Holds runtime-mutable LLM configuration shared across all providers.
/// Seeds from <c>appsettings.json</c> on startup; persists user changes to
/// <c>llm-settings.json</c> in the app-data directory so restarts aren't needed.
/// </summary>
public class LlmSettingsService
{
    /// <summary>Environment variable that overrides where user settings are stored.</summary>
    public const string SettingsPathEnvVar = "GEOTIME_LLM_SETTINGS_PATH";

    /// <summary>Marks an API key in the settings file as protected with Windows DPAPI.</summary>
    private const string ProtectedPrefix = "dpapi:";

    private readonly string _settingsPath;
    private readonly object _lock = new();

    /// <summary>Name of the currently active provider, e.g. "Gemini".</summary>
    public string ActiveProvider { get; private set; } = "Template";

    /// <summary>Per-provider configuration keyed by provider name.</summary>
    public ConcurrentDictionary<string, ProviderSettings> ProviderConfigs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public LlmSettingsService(IConfiguration configuration)
    {
        _settingsPath = configuration["GeoTime:LlmSettingsPath"]
            .OrDefault(Environment.GetEnvironmentVariable(SettingsPathEnvVar)
            .OrDefault(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GeoTime",
                "llm-settings.json")));

        // Seed defaults from appsettings.json Llm section
        var llmSection = configuration.GetSection("Llm");

        var preferenceOrder = llmSection.GetSection("PreferenceOrder").Get<string[]>()
            ?? ["Gemini", "OpenAi", "Anthropic", "Ollama", "LlamaSharp", "Template"];
        ActiveProvider = preferenceOrder.FirstOrDefault() ?? "Template";

        foreach (var name in new[] { "Gemini", "OpenAi", "Anthropic", "Ollama", "LlamaSharp", "Template" })
        {
            var section = llmSection.GetSection(name);
            ProviderConfigs[name] = new ProviderSettings(
                ApiKey:      section["ApiKey"],
                Model:       section["Model"],
                BaseUrl:     section["BaseUrl"],
                ModelPath:   section["ModelPath"],
                ModelUrl:    section["ModelUrl"],
                ContextSize: section.GetValue<int?>("ContextSize"),
                GpuLayers:   section.GetValue<int?>("GpuLayers")
            );
        }

        // Overlay with persisted user settings if they exist
        LoadFromFile();
    }

    /// <summary>Change the active provider at runtime. Thread-safe.</summary>
    public void SetActiveProvider(string name)
    {
        lock (_lock) { ActiveProvider = name; }
    }

    /// <summary>
    /// Merge <paramref name="settings"/> into a named provider's configuration. Thread-safe.
    /// Null fields keep their current value; an empty string resets a field to the built-in default.
    /// The API key is the exception: null, empty and masked values all keep the stored key, so saving
    /// another field never erases it. Use <see cref="ClearApiKey"/> to remove it.
    /// </summary>
    public void UpdateProviderConfig(string name, ProviderSettings settings)
    {
        lock (_lock)
        {
            var current = ProviderConfigs.TryGetValue(name, out var c) ? c : new ProviderSettings();
            ProviderConfigs[name] = new ProviderSettings(
                ApiKey:      IsBlankOrMasked(settings.ApiKey) ? current.ApiKey : settings.ApiKey!.Trim(),
                Model:       settings.Model       ?? current.Model,
                BaseUrl:     settings.BaseUrl     ?? current.BaseUrl,
                ModelPath:   settings.ModelPath   ?? current.ModelPath,
                ModelUrl:    settings.ModelUrl    ?? current.ModelUrl,
                ContextSize: settings.ContextSize ?? current.ContextSize,
                GpuLayers:   settings.GpuLayers   ?? current.GpuLayers);
        }
    }

    /// <summary>Remove the stored API key of a provider. Thread-safe.</summary>
    public void ClearApiKey(string name)
    {
        lock (_lock)
        {
            if (ProviderConfigs.TryGetValue(name, out var current))
                ProviderConfigs[name] = current with { ApiKey = null };
        }
    }

    private static bool IsBlankOrMasked(string? key) =>
        string.IsNullOrWhiteSpace(key) || key.Contains('•') || key.Contains("***");

    /// <summary>Persist current settings to <c>llm-settings.json</c>.</summary>
    public void Save()
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_settingsPath))!);
                var payload = new PersistedSettings(
                    ActiveProvider,
                    ProviderConfigs.ToDictionary(p => p.Key, p => p.Value with { ApiKey = ProtectKey(p.Value.ApiKey) }));
                WriteOwnerOnly(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // Non-critical — settings just won't survive a restart
            }
        }
    }

    private void LoadFromFile()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return;
            var json = File.ReadAllText(_settingsPath);
            var data = JsonSerializer.Deserialize<PersistedSettings>(json);
            if (data == null) return;
            if (!string.IsNullOrWhiteSpace(data.ActiveProvider))
                ActiveProvider = data.ActiveProvider;
            var hasPlaintextKey = false;
            foreach (var (name, cfg) in data.ProviderConfigs)
            {
                hasPlaintextKey |= !string.IsNullOrWhiteSpace(cfg.ApiKey) && !cfg.ApiKey.StartsWith(ProtectedPrefix);
                ProviderConfigs[name] = cfg with { ApiKey = UnprotectKey(cfg.ApiKey) };
            }

            // Files written by earlier versions hold plaintext keys: rewrite them protected.
            if (hasPlaintextKey && OperatingSystem.IsWindows())
                Save();
        }
        catch
        {
            // Ignore corrupt or missing settings file
        }
    }

    /// <summary>Replace the settings file in one step; on Unix only the owner may read it.</summary>
    private void WriteOwnerOnly(string json)
    {
        var tempPath = $"{_settingsPath}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var writer = new StreamWriter(tempPath, options))
                writer.Write(json);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        catch
        {
            File.Delete(tempPath);
            throw;
        }
    }

    private static string? ProtectKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || !OperatingSystem.IsWindows()) return key;
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser);
        return ProtectedPrefix + Convert.ToBase64String(bytes);
    }

    private static string? UnprotectKey(string? stored)
    {
        if (stored == null || !stored.StartsWith(ProtectedPrefix)) return stored;
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var bytes = Convert.FromBase64String(stored[ProtectedPrefix.Length..]);
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null; // Written by another Windows user or machine; the key must be entered again.
        }
    }

    private sealed record PersistedSettings(
        string ActiveProvider,
        Dictionary<string, ProviderSettings> ProviderConfigs);
}

/// <summary>Configuration for a single LLM provider.</summary>
public record ProviderSettings(
    string? ApiKey,
    string? Model,
    string? BaseUrl,
    string? ModelPath,
    string? ModelUrl,
    int?    ContextSize,
    int?    GpuLayers
)
{
    public ProviderSettings() : this(null, null, null, null, null, null, null) { }
}

internal static class SettingValueExtensions
{
    /// <summary>
    /// The configured value, or <paramref name="fallback"/> when it is null or blank.
    /// appsettings.json ships empty strings for unset values, which <c>??</c> does not replace.
    /// </summary>
    public static string OrDefault(this string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
