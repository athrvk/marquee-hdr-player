using System.Diagnostics;
using System.Text.Json;
using Marquee.Core.Display;
using Guard = Marquee.Core.Tests.IO.Guard;

namespace Marquee.Core.Tests.Display;

public sealed class HdrSessionTests : IDisposable
{
    private static readonly DisplayTarget MonitorA = new(0x0000_0001_0000_ABCDL, 4352);
    private static readonly DisplayTarget MonitorB = new(0x0000_0001_0000_ABCDL, 4353);
    private const string PathA = @"\\?\DISPLAY#TST0001#5&1a2b3c4d&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string PathB = @"\\?\DISPLAY#TST0002#5&1a2b3c4d&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    /// <summary>A crashed run's owner is gone.</summary>
    private static bool OwnerGone(int pid, long startTicks) => false;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-hdr-" + Guid.NewGuid().ToString("N"));
    private readonly string _state;
    private readonly List<string> _log = [];
    private readonly FakeHdrDisplay _display = new();

    public HdrSessionTests()
    {
        _state = Path.Combine(_dir, "hdr-restore.json");
        _display.StableIds[MonitorA] = PathA;
        _display.StableIds[MonitorB] = PathB;
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private HdrSession NewSession() => new(_display, _state, _log.Add);

    private JsonElement[] ReadEntries()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(_state));
        return [.. doc.RootElement.GetProperty("Entries").EnumerateArray().Select(e => e.Clone())];
    }

    /// <summary>The single entry in the restore file.</summary>
    private (long Luid, uint TargetId, bool OriginalEnabled) ReadState()
    {
        var entry = Assert.Single(ReadEntries());
        return (entry.GetProperty("AdapterLuid").GetInt64(), entry.GetProperty("TargetId").GetUInt32(),
            entry.GetProperty("OriginalEnabled").GetBoolean());
    }

    private string? ReadStateString(string name) => Assert.Single(ReadEntries()).GetProperty(name).GetString();

    /// <summary>A session switched MonitorA on, then the process died: no Restore, no Dispose.</summary>
    private void CrashAfterSwitchingA()
    {
        _display.Supported.Add(MonitorA);
        Assert.True(NewSession().PrepareFor(MonitorA, contentIsHdr: true));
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
        Assert.Equal(PathA, ReadStateString("DevicePath"));
        var entry = Assert.Single(ReadEntries());
        Assert.Equal(Environment.ProcessId, entry.GetProperty("OwnerPid").GetInt32());
        Assert.Equal(JsonValueKind.Number, entry.GetProperty("OwnerStartUtcTicks").ValueKind);
        Assert.Contains(MonitorA, _display.Enabled);
    }

    [Fact]
    public void SwitchedOn_follows_PrepareFor_and_Restore()
    {
        _display.Supported.Add(MonitorA);
        using var session = NewSession();
        Assert.False(session.SwitchedOn);

        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        Assert.True(session.SwitchedOn);

        session.Restore();
        Assert.False(session.SwitchedOn);

        // SDR content after a switch puts it back at once.
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        Assert.True(session.SwitchedOn);
        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: false));
        Assert.False(session.SwitchedOn);
    }

    [Fact]
    public async Task SwitchedOn_does_not_wait_behind_a_switch_in_progress()
    {
        // The stats panel reads SwitchedOn on the UI thread while PrepareFor may be inside the slow Windows HDR switch.
        // The switch is held for good until the test releases it, so a read that returns proves it does not wait.
        _display.Supported.Add(MonitorA);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _display.OnSet = (_, on) =>
        {
            if (!on) return;
            entered.Set();
            release.Wait(Guard.HangGuard);
        };
        using var session = NewSession();

        var prepare = Task.Run(() => session.PrepareFor(MonitorA, contentIsHdr: true));
        try
        {
            Guard.WaitUntil(() => entered.IsSet, "the HDR switch starting");
            var read = Task.Run(() => session.SwitchedOn);
            Assert.False(Guard.Result(read, "reading SwitchedOn during the switch"));
            Assert.False(prepare.IsCompleted); // still inside the switch
        }
        finally
        {
            release.Set();
        }

        Assert.True(await Guard.ResultAsync(prepare, "the HDR switch finishing"));
        Assert.True(session.SwitchedOn);
    }

    [Fact]
    public void SwitchedOn_stays_false_when_HDR_was_already_on()
    {
        _display.Supported.Add(MonitorA);
        _display.Enabled.Add(MonitorA);
        using var session = NewSession();

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: true));
        Assert.False(session.SwitchedOn);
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
    public void Restore_keeps_state_file_when_switching_back_fails()
    {
        _display.Supported.Add(MonitorA);
        var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        _display.FailWith = "SetDeviceInfo failed: 31";

        session.Dispose();

        Assert.True(File.Exists(_state)); // the next launch retries
        Assert.Contains(_log, l => l.Contains("SetDeviceInfo failed: 31"));
    }

    [Fact]
    public void Dispose_with_an_unreadable_state_file_does_not_throw_and_keeps_the_entries()
    {
        _display.Supported.Add(MonitorA);
        var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        var before = File.ReadAllText(_state);

        using (new FileStream(_state, FileMode.Open, FileAccess.Read, FileShare.None)) // another process holds it
        {
            var ex = Record.Exception(session.Dispose);
            Assert.Null(ex);
        }

        Assert.DoesNotContain(MonitorA, _display.Enabled); // the display itself is still put back
        Assert.Equal(before, File.ReadAllText(_state));     // not treated as corrupt and replaced
        Assert.Contains(_log, l => l.Contains("cannot read restore file"));
    }

    [Fact]
    public void Move_with_an_unreadable_state_file_does_not_throw()
    {
        _display.Supported.Add(MonitorA);
        _display.Supported.Add(MonitorB);
        using var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));

        using (new FileStream(_state, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var ex = Record.Exception(() => session.MoveTo(MonitorB, contentIsHdr: true));
            Assert.Null(ex);
        }

        Assert.DoesNotContain(MonitorA, _display.Enabled);
        Assert.DoesNotContain(MonitorB, _display.Enabled); // no record could be written, so B is not switched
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
        Assert.Equal(PathB, ReadStateString("DevicePath"));

        session.Restore();
        Assert.Equal((MonitorB, false), _display.SetCalls[^1]);
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void Two_sessions_keep_separate_entries()
    {
        _display.Supported.Add(MonitorA);
        _display.Supported.Add(MonitorB);
        var first = NewSession();
        var second = NewSession();
        Assert.True(first.PrepareFor(MonitorA, contentIsHdr: true));
        Assert.True(second.PrepareFor(MonitorB, contentIsHdr: true));
        Assert.Equal(2, ReadEntries().Length);

        second.Dispose();

        Assert.Equal((MonitorA.AdapterLuid, MonitorA.TargetId, false), ReadState()); // first's record survives
        first.Dispose();
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void RestorePending_restores_and_clears_after_crash()
    {
        CrashAfterSwitchingA();

        var nextLaunch = new FakeHdrDisplay();
        nextLaunch.StableIds[MonitorA] = PathA;
        nextLaunch.Supported.Add(MonitorA);
        nextLaunch.Enabled.Add(MonitorA);
        HdrSession.RestorePending(nextLaunch, _state, _log.Add, OwnerGone);

        Assert.Equal([(MonitorA, false)], nextLaunch.SetCalls);
        Assert.False(File.Exists(_state));

        HdrSession.RestorePending(nextLaunch, _state, _log.Add, OwnerGone); // nothing left: no-op
        Assert.Single(nextLaunch.SetCalls);
    }

    [Fact]
    public void RestorePending_after_reboot_finds_the_display_by_device_path()
    {
        CrashAfterSwitchingA();

        // After a reboot the adapter LUID (and here the target id) are new; the monitor's device path is not.
        var rebooted = new DisplayTarget(0x0000_0002_0000_1234L, 4400);
        var nextLaunch = new FakeHdrDisplay();
        nextLaunch.StableIds[rebooted] = PathA;
        nextLaunch.StableIds[new DisplayTarget(0x0000_0002_0000_1234L, 4401)] = PathB;
        HdrSession.RestorePending(nextLaunch, _state, _log.Add, OwnerGone);

        Assert.Equal([(rebooted, false)], nextLaunch.SetCalls);
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void RestorePending_keeps_state_file_when_the_display_is_not_connected()
    {
        CrashAfterSwitchingA();

        var nextLaunch = new FakeHdrDisplay();
        nextLaunch.StableIds[MonitorB] = PathB; // only the other monitor is connected
        HdrSession.RestorePending(nextLaunch, _state, _log.Add, OwnerGone);

        Assert.Empty(nextLaunch.SetCalls);
        Assert.True(File.Exists(_state));
        Assert.Contains(_log, l => l.Contains("not connected"));
    }

    [Fact]
    public void RestorePending_keeps_state_file_when_restore_fails()
    {
        CrashAfterSwitchingA();

        var nextLaunch = new FakeHdrDisplay { FailWith = "SetDeviceInfo failed: 31" };
        nextLaunch.StableIds[MonitorA] = PathA;
        HdrSession.RestorePending(nextLaunch, _state, _log.Add, OwnerGone);

        Assert.Equal([(MonitorA, false)], nextLaunch.SetCalls);
        Assert.True(File.Exists(_state));
        Assert.Contains(_log, l => l.Contains("SetDeviceInfo failed: 31"));
    }

    [Fact]
    public void RestorePending_leaves_a_running_instance_alone()
    {
        CrashAfterSwitchingA(); // written by this (live) test process

        var secondInstance = new FakeHdrDisplay();
        secondInstance.StableIds[MonitorA] = PathA;
        HdrSession.RestorePending(secondInstance, _state, _log.Add); // the real process check

        Assert.Empty(secondInstance.SetCalls);
        Assert.True(File.Exists(_state));
    }

    [Fact]
    public void Process_check_tells_a_live_owner_from_a_reused_pid()
    {
        using var self = Process.GetCurrentProcess();
        var start = self.StartTime.ToUniversalTime().Ticks;

        Assert.True(HdrSession.IsProcessAlive(self.Id, start));
        Assert.False(HdrSession.IsProcessAlive(self.Id, start - TimeSpan.TicksPerHour)); // same pid, different process
    }

    [Fact]
    public void RestorePending_deletes_corrupt_state_file()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_state, "{ not json");

        HdrSession.RestorePending(_display, _state, _log.Add, OwnerGone);

        Assert.Empty(_display.SetCalls);
        Assert.False(File.Exists(_state));
        Assert.NotEmpty(_log);
    }

    [Fact]
    public void RestorePending_deletes_state_file_with_mistyped_field()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_state, """{"Entries":[{"AdapterLuid":"0x1ABCD","TargetId":4352,"OriginalEnabled":false}]}""");

        HdrSession.RestorePending(_display, _state, _log.Add, OwnerGone);

        Assert.Empty(_display.SetCalls);
        Assert.False(File.Exists(_state));
        Assert.Contains(_log, l => l.Contains("corrupt"));
    }

    [Fact]
    public void An_sdr_item_after_this_session_switched_restores_now()
    {
        _display.Supported.Add(MonitorA);
        using var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: false));

        Assert.Equal([(MonitorA, true), (MonitorA, false)], _display.SetCalls);
        Assert.False(File.Exists(_state));

        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        Assert.Equal((MonitorA, true), _display.SetCalls[^1]);
        Assert.Single(ReadEntries());
    }

    [Fact]
    public void An_hdr_item_after_this_session_switched_keeps_hdr_on()
    {
        _display.Supported.Add(MonitorA);
        using var session = NewSession();

        session.PrepareFor(MonitorA, contentIsHdr: true);
        session.PrepareFor(MonitorA, contentIsHdr: true);

        Assert.Equal([(MonitorA, true)], _display.SetCalls);
        Assert.Contains(MonitorA, _display.Enabled);
    }

    [Fact]
    public void An_sdr_item_never_touches_hdr_the_user_turned_on()
    {
        _display.Supported.Add(MonitorA);
        _display.Enabled.Add(MonitorA);
        using var session = NewSession();

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: false));

        Assert.Empty(_display.SetCalls);
        Assert.Contains(MonitorA, _display.Enabled);
    }

    [Fact]
    public void A_failed_restore_now_keeps_the_entry()
    {
        _display.Supported.Add(MonitorA);
        using var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        _display.FailWith = "SetDeviceInfo failed: 31";

        session.PrepareFor(MonitorA, contentIsHdr: false);

        Assert.True(File.Exists(_state));
        Assert.Contains(_log, l => l.Contains("SetDeviceInfo failed: 31"));
    }

    [Fact]
    public void Consent_off_never_switches()
    {
        _display.Supported.Add(MonitorA);
        using var session = NewSession();
        session.AutoSwitch = false;

        Assert.False(session.PrepareFor(MonitorA, contentIsHdr: true));

        Assert.Empty(_display.SetCalls);
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void Consent_off_still_restores_what_this_session_switched()
    {
        _display.Supported.Add(MonitorA);
        using var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        session.AutoSwitch = false;

        session.PrepareFor(MonitorA, contentIsHdr: false);

        Assert.Equal([(MonitorA, true), (MonitorA, false)], _display.SetCalls);
        Assert.False(File.Exists(_state));
    }

    [Fact]
    public void Consent_off_move_restores_the_old_display_and_leaves_the_new_alone()
    {
        _display.Supported.Add(MonitorA);
        _display.Supported.Add(MonitorB);
        using var session = NewSession();
        Assert.True(session.PrepareFor(MonitorA, contentIsHdr: true));
        session.AutoSwitch = false;

        session.MoveTo(MonitorB, contentIsHdr: true);

        Assert.Equal([(MonitorA, true), (MonitorA, false)], _display.SetCalls);
        Assert.False(File.Exists(_state));
    }
}
