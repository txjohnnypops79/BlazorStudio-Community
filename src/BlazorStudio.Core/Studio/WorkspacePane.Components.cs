using BlazorStudio.Core.Services;
using System.Text.Json;

namespace BlazorStudio.Core;

public partial class WorkspacePane
{
    bool registrationOpen, registering;
    string registrationMode = "Source", registrationPath = "", registrationJson = "", registrationError = "";
    CustomComponentDescriptor? registrationCandidate;
    ComponentRegistrations? registrationSnapshot;
    string? registrationPage;
    async Task OpenRegistrationAsync()
    {
        if (Active is not { } active || nativeDocument is null) return;
        try
        {
            if (documents.Any(d => d.Snapshot.Name == CustomComponentRegistrations.FileName && d.Dirty)) throw new WorkspaceOperationException("Save or close your manifest source edits before registering another component.");
            registrationSnapshot = await CustomComponentRegistrations.LoadAsync(Solution, Workspace, active.Snapshot.Path, nativeDocument, lifetime.Token);
            registrationPage = active.Snapshot.Path;
            registrationPath = active.Snapshot.Path;
            registrationCandidate = null; registrationError = ""; registrationOpen = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Fail("Component registration: " + ex.Message); }
    }
    async Task InspectRegistrationAsync()
    {
        if (registrationSnapshot is null || registering) return;
        registering = true; registrationError = ""; registrationCandidate = null;
        try
        {
            if (registrationMode == "Source") registrationCandidate = await CustomComponentDiscovery.DiscoverAsync(Solution, Workspace, registrationSnapshot.Project.Path, registrationPath, lifetime.Token);
            else
            {
                registrationCandidate = JsonSerializer.Deserialize<CustomComponentDescriptor>(registrationJson, CustomComponentRegistry.Json) ?? throw new WorkspaceOperationException("Paste a complete component descriptor.");
                registrationCandidate.Approved = true;
                CustomComponentRegistry.ValidateDescriptor(registrationCandidate);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { registrationError = ex.Message; }
        finally { registering = false; }
    }
    async Task SaveRegistrationAsync()
    {
        if (registrationCandidate is null || registrationSnapshot is null || registering) return;
        registering = true; registrationError = "";
        try
        {
            var saved = await CustomComponentRegistrations.SaveAsync(Solution, Workspace, registrationSnapshot, registrationCandidate, lifetime.Token);
            // An already-open clean manifest buffer must track the new snapshot, never overwrite it later.
            var open = documents.FirstOrDefault(d => d.Snapshot.Path == saved.Path);
            if (open is not null) { if (open.Dirty) throw new WorkspaceOperationException("Registration saved; reopen the manifest to review your pending buffer."); open.Snapshot = saved.Snapshot!; open.Text = saved.Snapshot!.Text; }
            registrationOpen = false;
            await FilesChanged.InvokeAsync();
            if (Active?.Snapshot.Path == registrationPage) await ShowDesignAsync();
            message = "Registered " + registrationCandidate.DisplayName + ". Drag it from Custom components into a supported container.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { registrationError = ex.Message; }
        finally { registering = false; }
    }
}
