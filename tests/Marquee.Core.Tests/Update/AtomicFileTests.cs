using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-atomic-" + Guid.NewGuid().ToString("N")[..8]);

    public AtomicFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Target => Path.Combine(_dir, "t.json");
    private string Temp => Path.Combine(_dir, "t.json.1.tmp");

    [Fact]
    public void A_missing_target_is_created()
    {
        File.WriteAllText(Temp, "new");
        AtomicFile.Replace(Temp, Target);
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Equal([Target], Directory.GetFiles(_dir));
    }

    [Fact]
    public void An_existing_target_is_replaced_and_leaves_no_backup()
    {
        File.WriteAllText(Target, "old");
        File.WriteAllText(Temp, "new");
        AtomicFile.Replace(Temp, Target);
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Equal([Target], Directory.GetFiles(_dir));
    }

    [Fact]
    public void The_backup_is_per_process_so_another_writers_backup_never_blocks_a_replace()
    {
        // Another writer's backup, held open (its old content still has a reader): under one shared ".bak" name this replace
        // could neither delete nor reuse it. Per process, the two never meet, and the other one is left alone.
        var shared = Target + ".bak";
        var theirs = Target + "." + (Environment.ProcessId + 1) + ".bak";
        File.WriteAllText(Target, "old");
        File.WriteAllText(Temp, "new");
        using (new FileStream(shared, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(theirs, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            AtomicFile.Replace(Temp, Target);
        }
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.True(File.Exists(theirs));
        Assert.False(File.Exists(AtomicFile.BackupOf(Target)));
        Assert.Equal(Target + "." + Environment.ProcessId + ".bak", AtomicFile.BackupOf(Target));
    }

    [Fact]
    public void A_target_that_vanishes_after_the_check_still_gets_the_content()
    {
        File.WriteAllText(Target, "old");
        File.WriteAllText(Temp, "new");
        var calls = 0;
        // A reader moves the file aside between the existence check and the replace.
        AtomicFile.Replace(Temp, Target, () => { if (calls++ == 0) File.Delete(Target); });
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Equal([Target], Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_target_that_appears_after_the_check_still_gets_the_content()
    {
        File.WriteAllText(Temp, "new");
        var calls = 0;
        // Another writer creates the file between the existence check and the move.
        AtomicFile.Replace(Temp, Target, () => { if (calls++ == 0) File.WriteAllText(Target, "other"); });
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Equal([Target], Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_missing_temp_is_a_failure_not_a_retry()
    {
        var calls = 0;
        Assert.ThrowsAny<IOException>(() => AtomicFile.Replace(Temp, Target, () => calls++));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void A_target_that_keeps_changing_fails_after_a_bounded_number_of_tries()
    {
        File.WriteAllText(Temp, "new");
        var calls = 0;
        // Every attempt the target flips: exists -> deleted before Replace, absent -> created before Move.
        Assert.ThrowsAny<IOException>(() => AtomicFile.Replace(Temp, Target, () =>
        {
            calls++;
            if (File.Exists(Target)) File.Delete(Target); else File.WriteAllText(Target, "other");
        }));
        Assert.Equal(4, calls);
    }
}
