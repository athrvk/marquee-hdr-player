using System.Text.Json;
using Marquee.Core.Display;

namespace Marquee.Core.Tests.Display;

public sealed class HdrSessionTests : IDisposable
{
    private static readonly DisplayTarget MonitorA = new(0x0000_0001_0000_ABCDL, 4352);
    private static readonly DisplayTarget MonitorB = new(0x0000_0001_0000_ABCDL, 4353);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-hdr-" + Guid.NewGuid().ToString("N"));
    private readonly string _state;
    private readonly List<string> _log = [];
    private readonly FakeHdrDisplay _display = new();

    public HdrSessionTests()
    {
        _state = Path.Combine(_dir, "hdr-restore.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private HdrSession NewSession() => new(_display, _state, _log.Add);

    private (long Luid, uint TargetId, bool OriginalEnabled) ReadState()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(_state));
        var root = doc.RootElement;
        return (root.GetProperty("AdapterLuid").GetInt64(), root.GetProperty("TargetId").GetUInt32(),
            root.GetProperty("OriginalEnabled").GetBoolean());
    }

    [Fact]
    public void Hdr_content_on_supported_display_with_hdr_off_turns_on_and_persists_original()
    {
        _display.Supported.Add(MonitorA);
        string? stateAtSet = null;
        _display.OnSet = (_, enabled) =>
        {
            if (enabled) stateAtSet = File.Exists(_state) ? File.ReadAllText(_state) : null;
        };
        using var session = NewSession();

        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));

        Assert.Equal([(MonitorA, true)], _display.SetCalls);
        Assert.NotNull(stateAtSet); // written before the Set call
        Assert.Equal((MonitorA.AdapterLuid, MonitorA.TargetId, false), ReadState());
        Assert.Contains(MonitorA, _display.Enabled);
    }

    [Fact]
    public void Hdr_already_on_is_never_touched()
    {
        _display.Supported.Add(MonitorA);
        _display.Enabled.Add(MonitorA);
        var session = NewSession();

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: true));
        session.Restore();
        session.Dispose();

        Assert.Empty(_display.SetCalls);
        Assert.False(File.Exists(_state));
        Assert.Contains(MonitorA, _display.Enabled);
    }

    [Fact]
    public void Sdr_content_leaves_setting_alone()
    {
        _display.Supported.Add(MonitorA);
        var session = NewSession();

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: false));
        session.Dispose();

        Assert.Empty(_display.SetCalls);
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void Unsupported_display_does_nothing()
    {
        var session = NewSession();

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: true));
        session.Dispose();

        Assert.Empty(_display.SetCalls);
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void Restore_turns_off_only_what_it_turned_on_and_deletes_state_file()
    {
        _display.Supported.Add(MonitorA);
        _display.Supported.Add(MonitorB);
        _display.Enabled.Add(MonitorB); // the user's own HDR on another monitor
        var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));

        session.Restore();
        session.Restore();
        session.Dispose();

        Assert.Equal([(MonitorA, true), (MonitorA, false)], _display.SetCalls);
        Assert.False(File.Exists(_state));
        Assert.DoesNotContain(MonitorA, _display.Enabled);
        Assert.Contains(MonitorB, _display.Enabled);
    }

    [Fact]
    public void Failed_switch_is_logged_and_does_not_throw()
    {
        _display.Supported.Add(MonitorA);
        _display.FailWith = "SetDeviceInfo failed: 87";
        var session = NewSession();

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: true));
        session.Dispose();

        Assert.False(File.Exists(_state));
        Assert.Contains(_log, l => l.Contains("SetDeviceInfo failed: 87"));
        Assert.Equal([(MonitorA, true)], _display.SetCalls); // nothing to restore
    }

    [Fact]
    public void Move_to_other_display_restores_old_and_prepares_new()
    {
        _display.Supported.Add(MonitorA);
        _display.Supported.Add(MonitorB);
        using var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));

        session.MoveTo(MonitorB, contentIsHdr: true);

        Assert.Equal([(MonitorA, true), (MonitorA, false), (MonitorB, true)], _display.SetCalls);
        Assert.Equal((MonitorB.AdapterLuid, MonitorB.TargetId, false), ReadState());

        session.Restore();
        Assert.Equal((MonitorB, false), _display.SetCalls[^1]);
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void RestorePending_restores_and_clears_after_crash()
    {
        _display.Supported.Add(MonitorA);
        var crashed = NewSession();
        Assert.True(crashed.PrepareFor(MonitorA, contentIsHdr: true));
        // The process dies here: no Restore, no Dispose.

        var nextLaunch = new FakeHdrDisplay();
        nextLaunch.Supported.Add(MonitorA);
        nextLaunch.Enabled.Add(MonitorA);
        HdrSession.RestorePending(nextLaunch, _state, _log.Add);

        Assert.Equal([(MonitorA, false)], nextLaunch.SetCalls);
        Assert.False(File.Exists(_state));

        HdrSession.RestorePending(nextLaunch, _state, _log.Add); // nothing left: no-op
        Assert.Single(nextLaunch.SetCalls);
    }

    [Fact]
    public void RestorePending_deletes_corrupt_state_file()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_state, "{ not json");

        HdrSession.RestorePending(_display, _state, _log.Add);

        Assert.Empty(_display.SetCalls);
        Assert.False(File.Exists(_state));
        Assert.NotEmpty(_log);
    }
}
