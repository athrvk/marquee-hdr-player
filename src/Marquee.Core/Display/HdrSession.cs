using System.Text.Json;

namespace Marquee.Core.Display;

/// <summary>
/// Switches Windows HDR on for HDR content and puts it back afterwards (Auto-HDR).
/// <list type="bullet">
/// <item>Only a display that supports HDR, with HDR off, is switched. A display already in HDR is never touched.</item>
/// <item>Before switching, the original state is written to <c>stateFilePath</c>, so a crashed run is undone by
/// <see cref="RestorePending"/> on the next launch.</item>
/// <item>Never throws: failures are logged and playback goes on.</item>
/// </list>
/// Thread-safe: <see cref="Restore"/> may be called from process-exit or crash handlers.
/// </summary>
public sealed class HdrSession(IHdrDisplay display, string stateFilePath, Action<string>? log = null) : IDisposable
{
    private readonly object _gate = new();
    private DisplayTarget? _switched;
    private bool _disposed;

    /// <summary>Gets <paramref name="target"/> ready for the content. Returns true when it switched HDR on.</summary>
    public bool PrepareFor(DisplayTarget target, bool contentIsHdr)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            try
            {
                if (_switched is { } previous && previous != target) RestoreLocked();
                if (!contentIsHdr)
                {
                    Log($"hdr: {target} SDR content, setting left alone");
                    return false;
                }
                if (!display.IsHdrSupported(target))
                {
                    Log($"hdr: {target} does not support HDR, setting left alone");
                    return false;
                }
                if (display.IsHdrEnabled(target))
                {
                    Log($"hdr: {target} HDR already on, setting left alone");
                    return false;
                }

                if (!TryWriteState(target)) return false;
                if (!display.TrySetHdrEnabled(target, true, out var error))
                {
                    Log($"hdr: switching {target} on failed: {error}");
                    DeleteState(stateFilePath, log);
                    return false;
                }
                _switched = target;
                Log($"hdr: switched {target} on");
                return true;
            }
            catch (Exception ex)
            {
                Log($"hdr: prepare {target} failed: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>The window moved to another display: put the old one back, then prepare the new one.</summary>
    public void MoveTo(DisplayTarget newTarget, bool contentIsHdr)
    {
        lock (_gate)
        {
            if (_disposed) return;
            Log($"hdr: window moved to {newTarget}");
            RestoreLocked();
            PrepareFor(newTarget, contentIsHdr);
        }
    }

    /// <summary>Switches back only what this session switched on, then deletes the state file. Idempotent.</summary>
    public void Restore()
    {
        lock (_gate) RestoreLocked();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            RestoreLocked();
            _disposed = true;
        }
    }

    /// <summary>
    /// Startup: if a state file was left by a crashed run, switch that display back and delete the file.
    /// A corrupt file is logged and deleted.
    /// </summary>
    public static void RestorePending(IHdrDisplay display, string stateFilePath, Action<string>? log = null)
    {
        try
        {
            if (!File.Exists(stateFilePath)) return;
            if (!TryReadState(stateFilePath, out var target, out var originalEnabled))
            {
                log?.Invoke("hdr: restore file is corrupt, deleting it");
            }
            else if (!originalEnabled)
            {
                log?.Invoke($"hdr: restoring {target} left on by a previous run");
                if (!display.TrySetHdrEnabled(target, false, out var error))
                    log?.Invoke($"hdr: restoring {target} failed: {error}");
            }
            DeleteState(stateFilePath, log);
        }
        catch (Exception ex)
        {
            log?.Invoke($"hdr: pending restore failed: {ex.Message}");
        }
    }

    private void RestoreLocked()
    {
        if (_switched is not { } target) return;
        _switched = null;
        try
        {
            if (display.TrySetHdrEnabled(target, false, out var error)) Log($"hdr: switched {target} back off");
            else Log($"hdr: switching {target} back off failed: {error}");
        }
        catch (Exception ex)
        {
            Log($"hdr: restore {target} failed: {ex.Message}");
        }
        DeleteState(stateFilePath, log);
    }

    private bool TryWriteState(DisplayTarget target)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(stateFilePath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(new { target.AdapterLuid, target.TargetId, OriginalEnabled = false });
            var temp = stateFilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, stateFilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without a record a crash could leave HDR on for good, so don't switch.
            Log($"hdr: cannot write restore file, not switching {target}: {ex.Message}");
            return false;
        }
    }

    private static bool TryReadState(string path, out DisplayTarget target, out bool originalEnabled)
    {
        target = default;
        originalEnabled = true;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("AdapterLuid", out var luid) || !luid.TryGetInt64(out var luidValue)
                || !root.TryGetProperty("TargetId", out var id) || !id.TryGetUInt32(out var idValue)
                || !root.TryGetProperty("OriginalEnabled", out var original)
                || original.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return false;
            target = new DisplayTarget(luidValue, idValue);
            originalEnabled = original.GetBoolean();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void DeleteState(string path, Action<string>? log)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"hdr: cannot delete restore file: {ex.Message}");
        }
    }

    private void Log(string message) => log?.Invoke(message);
}
