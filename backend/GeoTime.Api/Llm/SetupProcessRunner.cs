using System.Diagnostics;
using System.Text;

namespace GeoTime.Api.Llm;

/// <summary>Launches external programs for local LLM setup. Replaced by a fake in tests.</summary>
public interface ISetupProcessRunner
{
    /// <summary>
    /// Run a program to completion. <paramref name="onLine"/> receives each non-blank line of
    /// stdout and stderr as it arrives; calls are never concurrent.
    /// </summary>
    Task<SetupProcessResult> RunAsync(string exe, IReadOnlyList<string> args, Action<string>? onLine = null);

    /// <summary>Start a long-running program without waiting for it.</summary>
    void StartDetached(string exe, IReadOnlyList<string> args);
}

/// <summary>Outcome of a finished setup process.</summary>
public sealed record SetupProcessResult(int ExitCode, string Output, string Error);

/// <summary>Runs real operating-system processes.</summary>
public sealed class SetupProcessRunner : ISetupProcessRunner
{
    private static readonly TimeSpan PipeCloseTimeout = TimeSpan.FromSeconds(5);

    public async Task<SetupProcessResult> RunAsync(
        string exe, IReadOnlyList<string> args, Action<string>? onLine = null)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute        = false,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exe}");

        // Read both pipes at the same time: a process that fills the unread one blocks forever.
        var callbackLock = new object();
        var output = ReadLines(proc.StandardOutput, onLine, callbackLock);
        var error  = ReadLines(proc.StandardError,  onLine, callbackLock);
        await proc.WaitForExitAsync();

        // The pipes normally close with the process, but stay open if it left a child behind that
        // inherited them (an installer starting its app), so do not wait for them indefinitely.
        try { await Task.WhenAll(output, error).WaitAsync(PipeCloseTimeout); }
        catch (TimeoutException) { }
        return new SetupProcessResult(
            proc.ExitCode,
            output.IsCompletedSuccessfully ? output.Result : "",
            error.IsCompletedSuccessfully  ? error.Result  : "");
    }

    public void StartDetached(string exe, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false };
        Process.Start(psi)?.Dispose();
    }

    private static async Task<string> ReadLines(StreamReader reader, Action<string>? onLine, object callbackLock)
    {
        var text = new StringBuilder();
        while (await reader.ReadLineAsync() is { } line)
        {
            text.AppendLine(line);
            if (onLine == null || string.IsNullOrWhiteSpace(line)) continue;
            lock (callbackLock) onLine(line);
        }
        return text.ToString();
    }
}
