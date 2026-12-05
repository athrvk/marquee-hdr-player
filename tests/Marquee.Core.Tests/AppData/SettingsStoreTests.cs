using System.Text.Json.Nodes;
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

    [Fact]
    public void Update_check_is_on_when_missing()
    {
        Assert.True(new SettingsStore(PathOf).LoadUpdateCheck());
        Assert.False(File.Exists(PathOf));
    }

    [Fact]
    public void Update_check_is_on_when_the_key_is_missing()
    {
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":-150}");
        Assert.True(new SettingsStore(PathOf).LoadUpdateCheck());
    }

    [Fact]
    public void Update_check_round_trips_false_then_true()
    {
        var store = new SettingsStore(PathOf);
        Assert.True(store.SaveUpdateCheck(false));
        Assert.False(store.LoadUpdateCheck());
        Assert.False(new SettingsStore(PathOf).LoadUpdateCheck());
        Assert.True(store.SaveUpdateCheck(true));
        Assert.True(store.LoadUpdateCheck());
    }

    [Fact]
    public void The_update_check_key_is_update_check() => Assert.Equal("updateCheck", SettingsStore.UpdateCheckKey);

    [Fact]
    public void Update_check_reads_null_for_a_corrupt_file_and_a_save_refuses_and_never_overwrites()
    {
        File.WriteAllText(PathOf, "{not json");
        var before = File.ReadAllBytes(PathOf);
        var log = new List<string>();
        var store = new SettingsStore(PathOf, log.Add);

        Assert.Null(store.LoadUpdateCheck());
        Assert.False(store.SaveUpdateCheck(false));
        Assert.Contains("settings: not saved, the file could not be read", log);
        Assert.Equal(before, File.ReadAllBytes(PathOf));
    }

    [Fact]
    public void Update_check_reads_null_for_a_locked_file()
    {
        File.WriteAllText(PathOf, "{\"updateCheck\":true}");
        using var held = new FileStream(PathOf, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Null(new SettingsStore(PathOf).LoadUpdateCheck());
    }

    [Theory]
    [InlineData("\"no\"")]
    [InlineData("\"false\"")]
    [InlineData("0")]
    [InlineData("null")]
    [InlineData("{}")]
    public void Update_check_reads_off_for_a_non_boolean_value(string json)
    {
        File.WriteAllText(PathOf, "{\"updateCheck\":" + json + "}");
        Assert.False(new SettingsStore(PathOf).LoadUpdateCheck());
    }

    [Fact]
    public void Update_check_reads_a_json_true_as_on()
    {
        File.WriteAllText(PathOf, "{\"updateCheck\":true}");
        Assert.True(new SettingsStore(PathOf).LoadUpdateCheck());
    }

    [Fact]
    public void Saving_the_update_check_keeps_unknown_keys()
    {
        File.WriteAllText(PathOf, "{\"oledCare\":true,\"audioOffsetMs\":-150}");
        Assert.True(new SettingsStore(PathOf).SaveUpdateCheck(false));

        var json = JsonNode.Parse(File.ReadAllText(PathOf))!.AsObject();
        Assert.True(json["oledCare"]!.GetValue<bool>());
        Assert.Equal(-150, json["audioOffsetMs"]!.GetValue<long>());
        Assert.False(json["updateCheck"]!.GetValue<bool>());
    }

    [Fact]
    public void Saving_the_audio_offset_keeps_the_update_check()
    {
        var store = new SettingsStore(PathOf);
        Assert.True(store.SaveUpdateCheck(false));
        Assert.True(store.SaveAudioOffset(Ms(-100)));
        Assert.False(store.LoadUpdateCheck());
        Assert.Equal(Ms(-100), store.LoadAudioOffset());
    }

    [Fact]
    public void A_hand_edit_between_load_and_save_survives_the_next_save()
    {
        var s = new SettingsStore(PathOf);
        Assert.True(s.SaveAudioOffset(Ms(-50)));
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":-50,\"updateCheck\":false,\"oledCare\":true}");

        Assert.True(s.SaveAudioOffset(Ms(-100)));
        var json = JsonNode.Parse(File.ReadAllText(PathOf))!.AsObject();
        Assert.False(json["updateCheck"]!.GetValue<bool>());
        Assert.True(json["oledCare"]!.GetValue<bool>());
        Assert.Equal(-100, json["audioOffsetMs"]!.GetValue<long>());
    }

    [Fact]
    public void A_save_after_the_file_was_corrupted_with_no_load_between_refuses()
    {
        var s = new SettingsStore(PathOf);
        Assert.True(s.SaveAudioOffset(Ms(-50)));
        File.WriteAllText(PathOf, "{ broken");
        var before = File.ReadAllBytes(PathOf);

        Assert.False(s.SaveAudioOffset(Ms(-100)));
        Assert.False(s.SaveUpdateCheck(false));
        Assert.Equal(before, File.ReadAllBytes(PathOf));
    }

    [Fact]
    public void OledCare_reads_true_when_missing()
    {
        Assert.True(new SettingsStore(PathOf).LoadOledCare());
        Assert.False(File.Exists(PathOf));
    }

    [Fact]
    public void OledCare_round_trips_false()
    {
        Assert.True(new SettingsStore(PathOf).SaveOledCare(false));
        Assert.Contains("\"oledCare\":false", File.ReadAllText(PathOf));
        Assert.False(new SettingsStore(PathOf).LoadOledCare());
    }

    [Theory]
    [InlineData("\"no\"")]
    [InlineData("0")]
    [InlineData("null")]
    [InlineData("{}")]
    public void OledCare_not_a_boolean_reads_true(string json)
    {
        File.WriteAllText(PathOf, "{\"oledCare\": " + json + "}");
        Assert.True(new SettingsStore(PathOf).LoadOledCare());
    }

    [Fact]
    public void A_corrupt_file_reads_oled_care_on_and_is_never_overwritten()
    {
        File.WriteAllText(PathOf, "{ not json");
        var before = File.ReadAllBytes(PathOf);
        var log = new List<string>();
        var store = new SettingsStore(PathOf, log.Add);

        Assert.True(store.LoadOledCare());
        Assert.False(store.SaveOledCare(false));
        Assert.Equal(before, File.ReadAllBytes(PathOf));
        Assert.NotEmpty(log);
    }

    [Fact]
    public void Saving_oled_care_keeps_the_audio_offset_and_unknown_fields()
    {
        File.WriteAllText(PathOf, "{\"audioOffsetMs\":-150,\"updateCheck\":false}");
        var store = new SettingsStore(PathOf);
        Assert.True(store.SaveOledCare(false));

        Assert.Equal(Ms(-150), new SettingsStore(PathOf).LoadAudioOffset());
        Assert.Contains("\"updateCheck\":false", File.ReadAllText(PathOf));
    }

    [Fact]
    public void Saving_the_audio_offset_keeps_oled_care()
    {
        var store = new SettingsStore(PathOf);
        Assert.True(store.SaveOledCare(false));
        Assert.True(store.SaveAudioOffset(Ms(50)));
        Assert.False(store.LoadOledCare());
        Assert.False(new SettingsStore(PathOf).LoadOledCare());
    }
}
