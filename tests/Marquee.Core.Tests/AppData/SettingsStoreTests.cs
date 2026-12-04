using Marquee.Core.AppData;

namespace Marquee.Core.Tests.AppData;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mq-settings-" + Guid.NewGuid().ToString("N"));
    private string PathOf => Path.Combine(_dir, "settings.json");
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    public SettingsStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Missing_reads_zero()
    {
        Assert.Equal(TimeSpan.Zero, new SettingsStore(PathOf).LoadAudioOffset());
        Assert.False(File.Exists(PathOf)); // reading writes nothing
    }

    [Fact]
    public void A_round_trip_keeps_minus_150()
    {
        var store = new SettingsStore(PathOf);
        Assert.True(store.SaveAudioOffset(Ms(-150)));

        Assert.Contains("\"audioOffsetMs\":-150", File.ReadAllText(PathOf));
        Assert.Equal(Ms(-150), new SettingsStore(PathOf).LoadAudioOffset());
        Assert.Equal(Ms(-150), store.LoadAudioOffset());
    }

    [Fact]
    public void Saving_creates_the_folder_and_leaves_no_temp_file()
    {
        var nested = Path.Combine(_dir, "a", "b", "settings.json");
        Assert.True(new SettingsStore(nested).SaveAudioOffset(Ms(50)));
        Assert.Equal(Ms(50), new SettingsStore(nested).LoadAudioOffset());
        Assert.Equal([nested], Directory.GetFiles(Path.GetDirectoryName(nested)!));
    }

    [Fact]
    public void A_corrupt_file_reads_zero_and_is_never_overwritten()
    {
        File.WriteAllText(PathOf, "{ not json at all");
        var before = File.ReadAllBytes(PathOf);
        var log = new List<string>();
        var store = new SettingsStore(PathOf, log.Add);

        Assert.Equal(TimeSpan.Zero, store.LoadAudioOffset());
        Assert.False(store.SaveAudioOffset(Ms(-150)));
        Assert.Equal(before, File.ReadAllBytes(PathOf));
        Assert.NotEmpty(log);

        // Not even by a store that never loaded: Save reads first.
        Assert.False(new SettingsStore(PathOf).SaveAudioOffset(Ms(-150)));
        Assert.Equal(before, File.ReadAllBytes(PathOf));
    }

    [Fact]
    public void A_file_that_is_not_an_object_is_unreadable_too()
    {
        File.WriteAllText(PathOf, "[1, 2, 3]");
        var before = File.ReadAllBytes(PathOf);
        var store = new SettingsStore(PathOf);
        Assert.Equal(TimeSpan.Zero, store.LoadAudioOffset());
        Assert.False(store.SaveAudioOffset(Ms(50)));
        Assert.Equal(before, File.ReadAllBytes(PathOf));
    }

    [Fact]
    public void A_locked_file_reads_zero_and_is_never_overwritten()
    {
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":-150}");
        var before = File.ReadAllBytes(PathOf);
        var store = new SettingsStore(PathOf);

        using (new FileStream(PathOf, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(TimeSpan.Zero, store.LoadAudioOffset());
            Assert.False(store.SaveAudioOffset(Ms(200)));
        }

        Assert.Equal(before, File.ReadAllBytes(PathOf));
        // Once the lock is gone the file is read, and a save goes through.
        Assert.Equal(Ms(-150), store.LoadAudioOffset());
        Assert.True(store.SaveAudioOffset(Ms(200)));
        Assert.Equal(Ms(200), new SettingsStore(PathOf).LoadAudioOffset());
    }

    [Theory]
    [InlineData("2500", 2000)]
    [InlineData("33", 50)]
    [InlineData("-25", -50)]
    [InlineData("-90000", -2000)]
    [InlineData("1e30", 2000)]
    [InlineData("\"loud\"", 0)]
    [InlineData("null", 0)]
    public void A_hand_edited_audio_value_is_clamped_and_rounded_on_read(string json, double expectedMs)
    {
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":" + json + "}");
        Assert.Equal(Ms(expectedMs), new SettingsStore(PathOf).LoadAudioOffset());
    }

    [Fact]
    public void A_save_clamps_and_rounds_and_keeps_fields_it_does_not_know()
    {
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":0,\"somethingNew\":{\"a\":1}}");
        var store = new SettingsStore(PathOf);
        Assert.True(store.SaveAudioOffset(Ms(2500)));

        var text = File.ReadAllText(PathOf);
        Assert.Contains("\"audioOffsetMs\":2000", text);
        Assert.Contains("\"somethingNew\"", text);
        Assert.Equal(Ms(2000), store.LoadAudioOffset());
    }

    [Fact]
    public void A_hand_edited_duplicate_key_reads_zero_never_throws_and_is_never_overwritten()
    {
        // JsonNode.Parse accepts it; the object throws ArgumentException once something reads it.
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":-150,\"audioOffsetMs\":50}");
        var before = File.ReadAllBytes(PathOf);
        var log = new List<string>();
        var store = new SettingsStore(PathOf, log.Add);

        Assert.Equal(TimeSpan.Zero, store.LoadAudioOffset());
        Assert.False(store.SaveAudioOffset(Ms(200)));
        Assert.Equal(before, File.ReadAllBytes(PathOf));
        Assert.NotEmpty(log);

        Assert.False(new SettingsStore(PathOf).SaveAudioOffset(Ms(200))); // a store that never loaded reads first
        Assert.Equal(before, File.ReadAllBytes(PathOf));
    }

    [Fact]
    public void A_save_after_a_load_that_found_the_file_corrupted_refuses()
    {
        // A good load, the file corrupted, a fresh load (which fails), then a save. A file corrupted mid-session with no load
        // in between is out of scope: that save writes from the last good read.
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":-150}");
        var store = new SettingsStore(PathOf);
        Assert.Equal(Ms(-150), store.LoadAudioOffset());

        File.WriteAllText(PathOf, "{ broken since");
        var before = File.ReadAllBytes(PathOf);
        Assert.Equal(TimeSpan.Zero, store.LoadAudioOffset());
        Assert.False(store.SaveAudioOffset(Ms(200)));
        Assert.Equal(before, File.ReadAllBytes(PathOf));
    }

    [Fact]
    public void An_empty_file_is_unreadable_not_zero_settings()
    {
        File.WriteAllText(PathOf, "");
        var store = new SettingsStore(PathOf);
        Assert.Equal(TimeSpan.Zero, store.LoadAudioOffset());
        Assert.False(store.SaveAudioOffset(Ms(50)));
    }
}
