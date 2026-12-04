using System.Diagnostics;
using System.Text.Json;

namespace BlazorStudio.Core.Services;

public static class RazorSourceParser
{
    private static readonly SemaphoreSlim Workers = new(4, 4);
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 256 };
    public static async Task<RazorParseResult> ParseAsync(string text, string path, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsBrowser()) return new(null, ["Native Razor parsing requires the desktop or server host."]);
        if (text.Length > 4 * 1024 * 1024) return new(null, ["Files over 4 MB are code-only."]);
        var worker = Path.Combine(AppContext.BaseDirectory, "RazorWorker", "BlazorStudio.RazorWorker.dll");
        if (!File.Exists(worker)) return new(null, ["The Razor parser worker is unavailable. Source editing remains available."]);
        await Workers.WaitAsync(cancellationToken);
        try { return await RunAsync(); }
        finally { Workers.Release(); }
        async Task<RazorParseResult> RunAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var process = new Process { StartInfo = new("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true } };
            process.StartInfo.ArgumentList.Add(worker);
            try
            {
                process.Start();
                using var registration = timeout.Token.Register(() => { if (OperatingSystem.IsBrowser()) return; try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new RazorParseRequest(text, path)).AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                var result = await output;
                if (process.ExitCode != 0) return new(null, ["Razor parser failed: " + await error]);
                return JsonSerializer.Deserialize<RazorParseResult>(result, Json) ?? new(null, ["Invalid Razor parser response."]);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested) { return new(null, ["Razor parsing unavailable: " + ex.Message]); }
        }
    }
}
