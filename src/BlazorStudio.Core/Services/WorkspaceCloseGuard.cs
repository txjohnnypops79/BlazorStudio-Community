namespace BlazorStudio.Core.Services;

/// <summary>Lets the native window ask the source workspace about unsaved changes before closing.</summary>
public sealed class WorkspaceCloseGuard
{
    private Func<Task<bool>>? check;
    public Task<bool> RequestCloseAsync() => check?.Invoke() ?? Task.FromResult(true);
    public IDisposable Register(Func<Task<bool>> handler)
    {
        check = handler;
        return new Registration(() => { if (check == handler) check = null; });
    }
    private sealed class Registration(Action clear) : IDisposable
    {
        public void Dispose() => clear();
    }
}
