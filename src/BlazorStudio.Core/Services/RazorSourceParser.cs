using System.Diagnostics;
using System.Text.Json;

namespace BlazorStudio.Core.Services;

/// <summary>Runs the out-of-process Razor parser. One automatic retry recovers from a killed or crashed worker.</summary>
public static class RazorSourceParser
{
    private static readonly SemaphoreSlim Workers = new(4, 4);
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 256 };

    // Every visual edit also needs the layout and _Imports files, and undo returns to
    // text that was just parsed. Starting a worker for those again takes most of the time.
    private const int Remembered = 32;
    private static readonly LinkedList<(string Text, string Path, RazorParseResult Result)> Recent = new();

    static RazorParseResult? Recall(string text, string path)
    {
        lock (Recent)
        {
            for (var node = Recent.First; node is not null; node = node.Next)
            {
                if (node.Value.Path != path || node.Value.Text != text) continue;
                Recent.Remove(node); Recent.AddFirst(node);
                return node.Value.Result;
            }
            return null;
        }
    }

    static RazorParseResult Remember(string text, string path, RazorParseResult result)
    {
        if (result.Root is null) return result;
        lock (Recent)
        {
            Recent.AddFirst((text, path, result));
            if (Recent.Count > Remembered) Recent.RemoveLast();
        }
        return result;
    }

    /// <summary>Test hook: fail this many Run attempts before allowing success. Production code leaves this at 0.</summary>
    public static int FailuresBeforeSuccess;

    public static async Task<RazorParseResult> ParseAsync(string text, string path, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsBrowser()) return new(null, ["Native Razor parsing requires the desktop or server host."]);
        if (text.Length > 4 * 1024 * 1024) return new(null, ["Files over 4 MB are code-only."]);
        var worker = Path.Combine(AppContext.BaseDirectory, "RazorWorker", "BlazorStudio.RazorWorker.dll");
        if (!File.Exists(worker)) return new(null, ["The Razor parser worker is unavailable. Source editing remains available."]);
        if (FailuresBeforeSuccess == 0 && Recall(text, path) is { } recent) return recent;
        await Workers.WaitAsync(cancellationToken);
        try
        {
            var first = await RunAsync(worker, text, path, cancellationToken);
            if (!NeedsRetry(first) || cancellationToken.IsCancellationRequested) return Remember(text, path, first);
            return Remember(text, path, await RunAsync(worker, text, path, cancellationToken));
        }
        finally { Workers.Release(); }
    }

    static bool NeedsRetry(RazorParseResult result) =>
        result.Root is null && result.Errors.Any(error =>
            error.StartsWith("Razor parser failed", StringComparison.Ordinal)
            || error.StartsWith("Razor parsing unavailable", StringComparison.Ordinal)
            || error.StartsWith("Invalid Razor parser", StringComparison.Ordinal));

    static async Task<RazorParseResult> RunAsync(string worker, string text, string path, CancellationToken cancellationToken)
    {
        if (FailuresBeforeSuccess > 0)
        {
            FailuresBeforeSuccess--;
            return new(null, ["Razor parser failed: simulated worker failure."]);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var process = new Process
        {
            StartInfo = new(DotNetCommand.Path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        process.StartInfo.ArgumentList.Add(worker);
        try
        {
            process.Start();
            using var registration = timeout.Token.Register(() =>
            {
                if (OperatingSystem.IsBrowser()) return;
                try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            });
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new RazorParseRequest(text, path)).AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            var result = await output;
            if (process.ExitCode != 0) return new(null, ["Razor parser failed: " + await error]);
            return JsonSerializer.Deserialize<RazorParseResult>(result, Json) ?? new(null, ["Invalid Razor parser response."]);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new(null, ["Razor parsing unavailable: " + ex.Message]);
        }
    }
}
