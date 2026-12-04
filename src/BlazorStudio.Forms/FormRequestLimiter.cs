namespace BlazorStudio.Forms;

/// <summary>Bounded per-actor request budget for one server. Hosts should add distributed quotas for a server farm.</summary>
public sealed class FormRequestLimiter(TimeProvider clock)
{
    readonly object gate = new();
    readonly Dictionary<string, (DateTimeOffset Start, int Count)> windows = new(StringComparer.Ordinal);
    public void Check(FormActor actor)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var expired in windows.Where(p => now - p.Value.Start >= TimeSpan.FromMinutes(1)).Select(p => p.Key).ToArray()) windows.Remove(expired);
            var key = actor.TenantId + "\n" + actor.UserId;
            if (!windows.TryGetValue(key, out var window))
            { if (windows.Count >= 5000) throw new InvalidOperationException("The form service is busy."); window = (now, 0); }
            if (window.Count >= 120) throw new InvalidOperationException("The form request limit was reached. Try again shortly.");
            windows[key] = (window.Start, window.Count + 1);
        }
    }
}
