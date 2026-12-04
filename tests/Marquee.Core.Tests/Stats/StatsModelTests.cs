using Marquee.Core.Demux;
using Marquee.Core.Stats;
using Marquee.Core.Tracks;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Stats;

public class StatsModelTests
{
    private static readonly StatsInput Blank = new(
        null, null, null, null, false, false, null, false, false, null, false, 0, 0, 80, false, null, null,
        null, null, null, null, null, TimeSpan.Zero, null, 0);

    private static StreamInfo Vid(string codec = "hevc", int profile = 2, int w = 3840, int h = 2160, double fps = 23.976,
        long bitRate = 18_400_000, int transfer = 16, int primaries = 9, DoviConfig? dovi = null) =>
        new(0, StreamKind.Video, codec, null, null, true, false, false, false, false, 0, 0, 0, bitRate, profile, w, h, fps,
            transfer, primaries, 0, 0, [], dovi);

    private static StreamInfo Aud(string codec = "eac3", int channels = 6, long bitRate = 0) =>
        new(1, StreamKind.Audio, codec, "eng", null, true, false, false, false, false, channels, 0, 48000, bitRate, 0,
            0, 0, 0, 0, 0, 0, 0, [], null);

    private static string Row(StatsModel m, string label) => m.Rows.Single(r => r.Label == label).Value;

    private static StatsModel Tick(StatsInput input)
    {
        var m = new StatsModel(new FakeTimeProvider());
        m.Tick(input);
        return m;
    }

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void Chapter_row_after_position()
    {
        var labels = Tick(Blank).Rows.Select(r => r.Label).ToList();
        Assert.Equal(labels.IndexOf("Position") + 1, labels.IndexOf("Chapter"));

        Assert.Equal("\u2014", Row(Tick(Blank), "Chapter"));
        Assert.Equal("3 / 12 \u00b7 The Harbour", Row(Tick(Blank with { Chapter = new ChapterStats(3, 12, "The Harbour") }), "Chapter"));
    }

    [Fact]
    public void Sync_row_follows_subtitles()
    {
        var labels = Tick(Blank).Rows.Select(r => r.Label).ToList();
        Assert.Equal(labels.IndexOf("Subtitles") + 1, labels.IndexOf("Sync"));
        Assert.Equal(labels.IndexOf("Sync") + 1, labels.IndexOf("Source"));

        string Sync(SyncStats? s) => Row(Tick(Blank with { Sync = s }), "Sync");
        Assert.Equal("\u2014", Sync(null));
        Assert.Equal("audio \u2212150 ms \u00b7 subtitles +1.3 s", Sync(new(Ms(-150), AudioSyncState.Applied, Ms(1300))));
        Assert.Equal("audio \u2212150 ms (applying) \u00b7 subtitles off", Sync(new(Ms(-150), AudioSyncState.Applying, null)));
        Assert.Equal("audio \u2212150 ms (on Play) \u00b7 subtitles off", Sync(new(Ms(-150), AudioSyncState.OnPlay, null)));
        Assert.Equal("audio +50 ms (next seek) \u00b7 subtitles 0.0 s", Sync(new(Ms(50), AudioSyncState.NextSeek, Ms(0))));
        Assert.Equal("audio 0 ms (next item) \u00b7 subtitles off", Sync(new(Ms(0), AudioSyncState.NextItem, null)));
        Assert.Equal("audio \u2014 \u00b7 subtitles off", Sync(new(null, AudioSyncState.Applied, null)));
    }

    [Fact]
    public void The_sync_row_is_in_the_debug_text()
    {
        var m = Tick(Blank with { Sync = new SyncStats(Ms(-150), AudioSyncState.Applied, null) });
        Assert.Contains("audio \u2212150 ms \u00b7 subtitles off", m.DebugText("1.0.0", null));
    }

    [Fact]
    public void Rows_come_in_the_designed_order()
    {
        var m = Tick(Blank);
        Assert.Equal(
            ["Video", "Frames", "Dolby", "Colour", "Audio", "Volume", "Subtitles", "Sync", "Source", "Speed", "Read-ahead", "Buffer", "Position", "Chapter"],
            m.Rows.Select(r => r.Label));
    }

    [Theory]
    [InlineData("hevc", 2, 3840, 2160, 23.976, 18_400_000L, "HEVC Main 10 · 3840×2160 · 23.976 fps · 18.4 Mb/s")]
    [InlineData("hevc", 1, 1920, 1080, 24.0, 0L, "HEVC Main · 1920×1080 · 24 fps")]
    [InlineData("h264", 100, 1280, 720, 0.0, 0L, "H.264 · 1280×720")]
    [InlineData("av1", 0, 0, 0, 0.0, 0L, "AV1")]
    [InlineData("mystery", 0, 0, 0, 0.0, 0L, "MYSTERY")]
    public void Video_row(string codec, int profile, int w, int h, double fps, long bitRate, string expected)
    {
        var m = Tick(Blank with { Video = Vid(codec, profile, w, h, fps, bitRate) });
        Assert.Equal(expected, Row(m, "Video"));
    }

    [Fact]
    public void Video_and_dolby_and_colour_are_dashes_without_a_video()
    {
        var m = Tick(Blank);
        Assert.Equal("—", Row(m, "Video"));
        Assert.Equal("—", Row(m, "Dolby"));
        Assert.Equal("—", Row(m, "Colour"));
        Assert.Equal("—", Row(m, "Frames"));
    }

    [Fact]
    public void Frames_row_shows_the_viewport()
    {
        var m = Tick(Blank with { ViewportWidth = 2560, ViewportHeight = 1440 });
        Assert.Equal("viewport 2560×1440", Row(m, "Frames"));
    }

    [Fact]
    public void Dolby_row_without_a_dovi_config_is_a_dash()
    {
        Assert.Equal("—", Row(Tick(Blank with { Video = Vid() }), "Dolby"));
    }

    [Fact]
    public void Dolby_row_tags_on()
    {
        var v = Vid(dovi: new DoviConfig(8, 6, 1, true, false));
        var m = Tick(Blank with { Video = v, DolbyVisionInstalled = true, DvCodecString = "dvhe.08.06" });
        Assert.Equal("Vision 8.1 (level 6), HDR10-compatible · tags on", Row(m, "Dolby"));
    }

    [Fact]
    public void Dolby_row_tags_off_when_the_extensions_are_missing()
    {
        var v = Vid(dovi: new DoviConfig(8, 6, 1, true, false));
        var m = Tick(Blank with { Video = v, DolbyVisionInstalled = false });
        Assert.Equal("Vision 8.1 (level 6), HDR10-compatible · tags off (Dolby Vision Extensions missing)", Row(m, "Dolby"));
    }

    [Fact]
    public void Dolby_row_profile_5_has_no_compatibility_part()
    {
        var v = Vid(dovi: new DoviConfig(5, 7, 0, true, false));
        var m = Tick(Blank with { Video = v, DolbyVisionInstalled = true, DvCodecString = "dvhe.05.07" });
        Assert.Equal("Vision 5 (level 7) · tags on", Row(m, "Dolby"));
    }

    [Fact]
    public void Dolby_row_profile_7_reports_the_dropped_layer()
    {
        var v = Vid(dovi: new DoviConfig(7, 6, 6, true, true));
        var m = Tick(Blank with { Video = v, DvLayersDropped = true, DolbyVisionInstalled = true });
        Assert.Equal("Vision 7 · enhancement layer dropped (HDR10 base)", Row(m, "Dolby"));
    }

    [Theory]
    [InlineData(16, 9, true, true, "PQ · BT.2020 · Windows HDR on (auto)")]
    [InlineData(16, 9, true, false, "PQ · BT.2020 · Windows HDR on")]
    [InlineData(18, 9, true, false, "HLG · BT.2020 · Windows HDR on")]
    [InlineData(1, 1, false, false, "SDR · BT.709 · Windows HDR off")]
    [InlineData(0, 0, false, false, "SDR · Windows HDR off")]
    [InlineData(16, 9, null, false, "PQ · BT.2020 · Windows HDR —")]
    public void Colour_row(int transfer, int primaries, bool? hdrOn, bool auto, string expected)
    {
        var m = Tick(Blank with { Video = Vid(transfer: transfer, primaries: primaries), HdrOn = hdrOn, HdrSwitchedByMarquee = auto });
        Assert.Equal(expected, Row(m, "Colour"));
    }

    // A stream presented as Dolby Vision is HDR whatever its transfer says (profile 5 web releases often leave it
    // unspecified): the row names Dolby Vision rather than SDR. With PQ it still reads PQ.
    [Theory]
    [InlineData(5, 0, 2, "dvhe.05.06", "Dolby Vision · BT.2020 · Windows HDR on (auto)")]
    [InlineData(8, 1, 16, "dvhe.08.06", "PQ · BT.2020 · Windows HDR on (auto)")]
    [InlineData(5, 0, 2, null, "SDR · BT.2020 · Windows HDR on (auto)")] // not presented as DV: the base layer's own transfer
    public void Colour_row_for_dolby_vision(int profile, int compat, int transfer, string? codecString, string expected)
    {
        var v = Vid(transfer: transfer, primaries: 9, dovi: new DoviConfig(profile, 6, compat, true, false));
        var m = Tick(Blank with
        {
            Video = v, DolbyVisionInstalled = codecString is not null, DvCodecString = codecString,
            HdrOn = true, HdrSwitchedByMarquee = true,
        });
        Assert.Equal(expected, Row(m, "Colour"));
    }

    private static AudioTrack Track(bool atmos, long bitRate = 768_000) =>
        new(1, "eng", "English", "eac3", 6, atmos, atmos, false, true, bitRate);

    [Fact]
    public void Audio_row_atmos_to_windows()
    {
        var m = Tick(Blank with
        {
            Audio = Aud(), AudioTrack = Track(true), AudioCompressed = true, DolbyDecoderPresent = true,
        });
        Assert.Equal("E-AC-3 5.1 Atmos (JOC) · 768 kb/s · Dolby decoder", Row(m, "Audio"));
    }

    [Fact]
    public void Audio_row_atmos_decoded_to_pcm_is_bed_only()
    {
        var m = Tick(Blank with { Audio = Aud(), AudioTrack = Track(true), AudioCompressed = false });
        Assert.Equal("E-AC-3 5.1 Atmos (JOC, bed only) · 768 kb/s · decoded to PCM", Row(m, "Audio"));
    }

    [Fact]
    public void Audio_row_aac_to_windows_is_not_the_dolby_decoder()
    {
        var m = Tick(Blank with { Audio = Aud("aac", 2, 128_000), AudioTrack = null, AudioCompressed = true, DolbyDecoderPresent = true });
        Assert.Equal("AAC 2.0 · 128 kb/s · Windows decoder", Row(m, "Audio"));
    }

    [Fact]
    public void Audio_row_decoded_to_pcm()
    {
        var m = Tick(Blank with { Audio = Aud("ac3", 2, 192_000), AudioTrack = null });
        Assert.Equal("AC-3 2.0 · 192 kb/s · decoded to PCM", Row(m, "Audio"));
    }

    [Fact]
    public void Audio_row_truehd_atmos_is_plain_atmos()
    {
        var track = new AudioTrack(1, "eng", "English", "truehd", 8, true, true, false, true, 0);
        var m = Tick(Blank with { Audio = Aud("truehd", 8), AudioTrack = track });
        Assert.Equal("TrueHD 7.1 Atmos · decoded to PCM", Row(m, "Audio"));
    }

    [Fact]
    public void Audio_row_without_audio_is_a_dash()
    {
        Assert.Equal("—", Row(Tick(Blank), "Audio"));
    }

    [Theory]
    [InlineData(80, false, "80 % · not muted")]
    [InlineData(35, true, "35 % · muted")]
    public void Volume_row(int percent, bool muted, string expected)
    {
        Assert.Equal(expected, Row(Tick(Blank with { VolumePercent = percent, Muted = muted }), "Volume"));
    }

    [Theory]
    [InlineData(false, false, "English (SDH) · SRT · embedded")]
    [InlineData(true, false, "English (SDH) · SRT · file")]
    [InlineData(false, true, "Off")]
    public void Subtitles_row(bool isFile, bool off, string expected)
    {
        var sub = new SubtitleTrack(2, "eng", "English (SDH)", false, true, false, isFile);
        var input = off ? Blank : Blank with { Subtitle = sub, SubtitleCodec = "subrip" };
        Assert.Equal(expected, Row(Tick(input), "Subtitles"));
    }

    [Theory]
    [InlineData("hdmv_pgs_subtitle", "English · PGS · embedded")]
    [InlineData("dvd_subtitle", "English · VobSub · embedded")]
    public void Picture_subtitles_row(string codec, string expected)
    {
        var sub = new SubtitleTrack(2, "eng", "English", false, false, false, false, false, true);
        Assert.Equal(expected, Row(Tick(Blank with { Subtitle = sub, SubtitleCodec = codec }), "Subtitles"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:11470/stream", 0, "Stremio · 0 retries")]
    [InlineData("https://example.test/video.mkv", 2, "Web · 2 retries")]
    [InlineData("http://127.0.0.1:8080/video.mkv", 1, "Web · 1 retry")]
    [InlineData("movie.mkv", 5, "File")]
    [InlineData(null, 5, "—")]
    public void Source_row(string? location, int retries, string expected)
    {
        Assert.Equal(expected, Row(Tick(Blank with { Location = location, Retries = retries }), "Source"));
    }

    [Fact]
    public void Read_ahead_row_uses_mebibytes_labelled_mb()
    {
        var m = Tick(Blank with { ReadAheadBuffered = (long)(41.2 * 1_048_576), ReadAheadCapacity = 64L * 1_048_576 });
        Assert.Equal("41.2 / 64 MB", Row(m, "Read-ahead"));
        Assert.Equal("—", Row(Tick(Blank), "Read-ahead"));
    }

    [Fact]
    public void Buffer_row_is_the_video_ahead()
    {
        Assert.Equal("7.4 s", Row(Tick(Blank with { VideoAhead = TimeSpan.FromSeconds(7.4) }), "Buffer"));
        Assert.Equal("—", Row(Tick(Blank), "Buffer"));
    }

    [Theory]
    [InlineData(2530, 6641, 3, "0:42:10 / 1:50:41 · seeks 3")]
    [InlineData(65, 300, 0, "1:05 / 5:00 · seeks 0")]
    [InlineData(65, -1, 2, "1:05 · seeks 2")]
    public void Position_row(double position, double duration, int seeks, string expected)
    {
        var input = Blank with
        {
            Position = TimeSpan.FromSeconds(position),
            Duration = duration < 0 ? null : TimeSpan.FromSeconds(duration),
            Seeks = seeks,
        };
        Assert.Equal(expected, Row(Tick(input), "Position"));
    }

    [Fact]
    public void Speed_is_bytes_per_second_between_ticks()
    {
        var clock = new FakeTimeProvider();
        var m = new StatsModel(clock);
        var input = Blank with { Location = "http://127.0.0.1:11470/x", BytesDelivered = 1_000_000 };
        m.Tick(input);
        Assert.Equal("—", Row(m, "Speed"));
        Assert.Equal(0, m.Speed.Count);

        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 13_300_000 });
        Assert.Equal("12.3 MB/s", Row(m, "Speed"));
        Assert.Equal([12_300_000d], m.Speed.Values);

        clock.Advance(TimeSpan.FromSeconds(2));
        m.Tick(input with { BytesDelivered = 15_300_000 });
        Assert.Equal([12_300_000d, 1_000_000d], m.Speed.Values);
    }

    [Fact]
    public void A_counter_that_goes_backwards_restarts_the_baseline_without_a_negative_sample()
    {
        var clock = new FakeTimeProvider();
        var m = new StatsModel(clock);
        var input = Blank with { Location = "http://127.0.0.1:11470/x" };
        m.Tick(input with { BytesDelivered = 5_000_000 });
        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 6_000_000 });
        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 100 });
        Assert.Equal(1, m.Speed.Count);
        Assert.All(m.Speed.Values, v => Assert.True(v >= 0));
        Assert.Equal("—", Row(m, "Speed"));

        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 2_000_100 });
        Assert.Equal(2, m.Speed.Count);
        Assert.Equal(2_000_000d, m.Speed.Values[1]);
    }

    [Fact]
    public void The_rings_keep_the_last_60_samples()
    {
        var ring = new SampleRing(StatsModel.RingLength);
        for (int i = 1; i <= 75; i++) ring.Add(i);
        Assert.Equal(60, ring.Count);
        Assert.Equal(16d, ring.Values[0]);
        Assert.Equal(75d, ring.Values[^1]);

        var clock = new FakeTimeProvider();
        var m = new StatsModel(clock);
        for (int i = 0; i < 70; i++)
        {
            m.Tick(Blank with { VideoAhead = TimeSpan.FromSeconds(i) });
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(60, m.Buffer.Count);
        Assert.Equal(10d, m.Buffer.Values[0]);
        Assert.Equal(69d, m.Buffer.Values[^1]);
    }

    [Fact]
    public void Reset_clears_the_rings()
    {
        var clock = new FakeTimeProvider();
        var m = new StatsModel(clock);
        var input = Blank with { BytesDelivered = 10, VideoAhead = TimeSpan.FromSeconds(3) };
        m.Tick(input);
        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 20 });
        Assert.Equal(1, m.Speed.Count);

        m.Reset();
        Assert.Equal(0, m.Speed.Count);
        Assert.Equal(0, m.Buffer.Count);
        Assert.Empty(m.Rows);

        // The baseline is gone too: the first tick after a reset adds no speed sample.
        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 5 });
        Assert.Equal(0, m.Speed.Count);
    }

    [Fact]
    public void Debug_text_is_masked()
    {
        var sep = "\\";
        var profile = string.Join(sep, "C:", "Us" + "ers", "someone");
        var other = string.Join(sep, "D:", "Media", "Films", "Secret Name.mkv");
        var hex = new string('a', 40);
        var location = $"http://127.0.0.1:11470/{hex}/0?x=1";
        var clock = new FakeTimeProvider();
        var m = new StatsModel(clock);
        var sub = new SubtitleTrack(2, "eng", string.Join(sep, profile, "subs", "x"), false, false, false, true);
        m.Tick(Blank with { Location = location, Subtitle = sub, SubtitleCodec = "subrip" });
        // Put a second drive path in a row value as well.
        var m2 = new StatsModel(clock);
        m2.Tick(Blank with
        {
            Location = location,
            Subtitle = new SubtitleTrack(2, "eng", other, false, false, false, true),
            SubtitleCodec = "subrip",
        });

        var text = m.DebugText("1.2.3", profile);
        var text2 = m2.DebugText("1.2.3", profile);

        // The stream location never reaches the debug text at all.
        Assert.DoesNotContain(hex, text);
        Assert.DoesNotContain("x=1", text);
        Assert.DoesNotContain("127.0.0.1:11470/", text);
        Assert.DoesNotContain(profile, text);
        Assert.Contains("~", text);

        Assert.DoesNotContain(hex, text2);
        Assert.DoesNotContain("127.0.0.1:11470/", text2);
        Assert.DoesNotContain(string.Join(sep, "D:", "Media"), text2);
        Assert.DoesNotContain("Films", text2);
        Assert.Contains("Secret Name.mkv", text2);
        Assert.Contains("…\\", text2);
    }

    [Fact]
    public void A_tick_without_a_byte_counter_drops_the_speed_and_the_baseline()
    {
        var clock = new FakeTimeProvider();
        var m = new StatsModel(clock);
        var input = Blank with { Location = "http://127.0.0.1:11470/x" };
        m.Tick(input with { BytesDelivered = 1_000_000 });
        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 2_000_000 });
        Assert.Equal("1.0 MB/s", Row(m, "Speed"));

        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = null });
        Assert.Equal("—", Row(m, "Speed"));

        // The next counter starts a fresh baseline: no delta against the old one.
        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 9_000_000 });
        Assert.Equal(1, m.Speed.Count);
        Assert.Equal("—", Row(m, "Speed"));
    }

    [Fact]
    public void A_negative_video_ahead_is_clamped_to_zero()
    {
        var m = Tick(Blank with { VideoAhead = TimeSpan.FromSeconds(-2) });
        Assert.Equal("0.0 s", Row(m, "Buffer"));
        Assert.Equal([0d], m.Buffer.Values);
    }

    [Fact]
    public void Ring_values_are_a_snapshot()
    {
        var ring = new SampleRing(3);
        ring.Add(1);
        var snapshot = ring.Values;
        ring.Add(2);
        Assert.Equal([1d], snapshot);
        Assert.Equal([1d, 2d], ring.Values);
    }

    [Fact]
    public void Debug_text_lists_rows_then_version_and_local_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 20, 30, 15, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var m = new StatsModel(clock);
        m.Tick(Blank with { VolumePercent = 80 });
        var lines = m.DebugText("1.2.3", null).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(16, lines.Length);
        Assert.Equal("Volume     80 % · not muted", lines[5]);
        Assert.Equal("Marquee 1.2.3", lines[14]);
        Assert.Equal("2026-12-02 20:30:15", lines[15]);
    }

    [Fact]
    public void A_local_file_reads_dashes_for_the_network_rows()
    {
        var clock = new FakeTimeProvider();
        var m = new StatsModel(clock);
        var input = Blank with
        {
            Location = "movie.mkv", BytesDelivered = 100, Retries = 0,
            ReadAheadBuffered = 10_485_760, ReadAheadCapacity = 64L * 1_048_576,
        };
        m.Tick(input);
        clock.Advance(TimeSpan.FromSeconds(1));
        m.Tick(input with { BytesDelivered = 5_000_000 });
        Assert.Equal("File", Row(m, "Source"));
        Assert.Equal("—", Row(m, "Speed"));
        Assert.Equal("—", Row(m, "Read-ahead"));
    }
}
