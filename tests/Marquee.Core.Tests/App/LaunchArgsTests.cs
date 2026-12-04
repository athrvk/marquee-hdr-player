namespace Marquee.Core.Tests.App;

public sealed class LaunchArgsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-launchargs-" + Guid.NewGuid().ToString("N"));

    public LaunchArgsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Parses_path_and_flags()
    {
        var args = LaunchArgs.Parse([@"C:\x\a.mkv", "--log"]);

        Assert.Equal(@"C:\x\a.mkv", args.Source);
        Assert.True(args.Log);
        Assert.False(args.OverlayCheck);
    }

    [Fact]
    public void Parses_seek_test_flag()
    {
        Assert.True(LaunchArgs.Parse(["http://127.0.0.1:1/x/0", "--seek-test"]).SeekTest);
        Assert.False(LaunchArgs.Parse(["http://127.0.0.1:1/x/0"]).SeekTest);
    }

    [Fact]
    public void After_update_is_a_flag()
    {
        var a = LaunchArgs.Parse(["--after-update"]);
        Assert.True(a.AfterUpdate);
        Assert.Null(a.Source);
        Assert.True(LaunchArgs.Parse(["--AFTER-UPDATE", "http://127.0.0.1:1/x/0"]).AfterUpdate);
        Assert.Equal("http://127.0.0.1:1/x/0", LaunchArgs.Parse(["--After-Update", "http://127.0.0.1:1/x/0"]).Source);
        Assert.False(LaunchArgs.Parse(["http://127.0.0.1:1/x/0"]).AfterUpdate);
    }

    [Fact]
    public void After_update_after_the_separator_is_a_source()
    {
        var a = LaunchArgs.Parse(["--", "--after-update"]);
        Assert.Equal("--after-update", a.Source);
        Assert.False(a.AfterUpdate);
    }

    [Fact]
    public void Parses_volume_check()
    {
        var args = LaunchArgs.Parse(["--volume-check", "http://127.0.0.1:1/x/0"]);

        Assert.True(args.VolumeCheck);
        Assert.Equal("http://127.0.0.1:1/x/0", args.Source);
        Assert.False(args.OverlayCheck);
        Assert.False(LaunchArgs.Parse(["http://127.0.0.1:1/x/0"]).VolumeCheck);
    }

    [Fact]
    public void Flags_may_come_before_the_source()
    {
        var args = LaunchArgs.Parse(["--overlay-check", "http://127.0.0.1:1/x/0"]);

        Assert.Equal("http://127.0.0.1:1/x/0", args.Source);
        Assert.False(args.Log);
        Assert.True(args.OverlayCheck);
    }

    [Fact]
    public void M3u_file_yields_first_http_entry()
    {
        var m3u = Path.Combine(_dir, "list.m3u");
        File.WriteAllText(m3u, "#EXTM3U\n#EXTINF:0\nhttp://127.0.0.1:1/x/0\nhttp://127.0.0.1:1/x/1\n");

        Assert.Equal("http://127.0.0.1:1/x/0", LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void M3u8_with_crlf_comments_and_blanks_skips_to_the_first_entry()
    {
        var m3u = Path.Combine(_dir, "list.m3u8");
        File.WriteAllText(m3u, "#EXTM3U\r\n#EXTINF:0,title\r\n\r\n  https://127.0.0.1:1/x/0  \r\n");

        Assert.Equal("https://127.0.0.1:1/x/0", LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void M3u_without_a_playable_entry_throws()
    {
        var m3u = Path.Combine(_dir, "empty.m3u");
        File.WriteAllText(m3u, "#EXTM3U\n#EXTINF:0\n\n   \n");

        var ex = Assert.Throws<InvalidDataException>(() => LaunchArgs.Parse([m3u]));
        Assert.Equal("The playlist 'empty.m3u' has nothing to play.", ex.Message);
    }

    private string WritePlaylist(string name, params string[] lines)
    {
        var m3u = Path.Combine(_dir, name);
        File.WriteAllText(m3u, string.Join("\n", lines) + "\n");
        return m3u;
    }

    [Fact]
    public void A_playlist_with_an_http_entry_still_plays_it()
    {
        var m3u = WritePlaylist("h.m3u", "#EXTM3U", "http://127.0.0.1:1/x/0");

        Assert.Equal("http://127.0.0.1:1/x/0", LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void A_playlist_with_an_absolute_local_entry_plays_it()
    {
        var local = Path.Combine(_dir, "movie.mkv");
        var m3u = WritePlaylist("abs.m3u", "#EXTM3U", local);

        Assert.Equal(local, LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void A_relative_entry_resolves_against_the_playlists_folder()
    {
        var m3u = WritePlaylist("rel.m3u", Path.Combine("sub", "a.mkv"));

        Assert.Equal(Path.Combine(_dir, "sub", "a.mkv"), LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void A_file_uri_entry_becomes_its_path()
    {
        var local = Path.Combine(_dir, "uri movie.mkv");
        var m3u = WritePlaylist("uri.m3u", new Uri(local).AbsoluteUri);

        Assert.Equal(local, LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void The_first_playable_entry_wins()
    {
        var local = Path.Combine(_dir, "first.mkv");
        var m3u = WritePlaylist("first.m3u", "# comment", "", "   ", local, "http://127.0.0.1:1/x/0");

        Assert.Equal(local, LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void An_entry_with_another_scheme_is_skipped_for_a_later_playable_one()
    {
        var local = Path.Combine(_dir, "later.mkv");
        var m3u = WritePlaylist("schemes.m3u", "#EXTM3U", "ftp://x", "rtsp://127.0.0.1:1/x", local);

        Assert.Equal(local, LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void A_playlist_with_only_another_scheme_has_nothing_to_play()
    {
        var m3u = WritePlaylist("ftp.m3u", "#EXTM3U", "ftp://x");

        var ex = Assert.Throws<InvalidDataException>(() => LaunchArgs.Parse([m3u]));
        Assert.Equal("The playlist 'ftp.m3u' has nothing to play.", ex.Message);
    }

    [Fact]
    public void A_drive_rooted_entry_is_not_a_scheme()
    {
        var local = Path.Combine(_dir, "rooted.mkv"); // drive-rooted on Windows: "<letter>:" and a backslash, no "//"
        var m3u = WritePlaylist("rooted.m3u", "#EXTM3U", local);

        Assert.Equal(local, LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void A_playlist_with_nothing_playable_throws_InvalidData()
    {
        var m3u = WritePlaylist("none.m3u", "#EXTM3U", "# only comments", "");

        Assert.Throws<InvalidDataException>(() => LaunchArgs.Parse([m3u]));
    }

    [Fact]
    public void A_playlist_with_a_local_entry_is_marked_from_a_playlist()
    {
        var local = Path.Combine(_dir, "a.mkv");
        var m3u = WritePlaylist("local.m3u", "#EXTM3U", local);

        var args = LaunchArgs.Parse([m3u]);

        Assert.Equal(local, args.Source);
        Assert.True(args.FromPlaylist);
    }

    [Fact]
    public void A_playlist_with_an_http_entry_is_marked_from_a_playlist()
    {
        var m3u = WritePlaylist("stream.m3u", "#EXTM3U", "http://127.0.0.1:1/x/0");

        Assert.True(LaunchArgs.Parse(["--", m3u]).FromPlaylist);
    }

    [Fact]
    public void A_plain_video_path_is_not_from_a_playlist()
    {
        var args = LaunchArgs.Parse([Path.Combine(_dir, "a.mkv")]);

        Assert.False(args.FromPlaylist);
    }

    [Fact]
    public void A_url_after_the_separator_is_not_from_a_playlist()
    {
        Assert.False(LaunchArgs.Parse(["--", "http://127.0.0.1:1/x/0"]).FromPlaylist);
    }

    [Fact]
    public void No_source_is_the_ready_screen()
    {
        var args = LaunchArgs.Parse(["--log"]);

        Assert.Null(args.Source);
        Assert.True(args.Log);
    }

    [Fact]
    public void A_check_mode_without_a_source_throws()
    {
        Assert.Throws<ArgumentException>(() => LaunchArgs.Parse(["--overlay-check"]));
    }

    [Fact]
    public void Double_dash_then_url()
    {
        Assert.Equal("http://127.0.0.1:1/x/0", LaunchArgs.Parse(["--", "http://127.0.0.1:1/x/0"]).Source);
    }

    [Fact]
    public void Nothing_after_double_dash_is_a_flag()
    {
        var args = LaunchArgs.Parse(["--", "--log", "http://127.0.0.1:1/x/0"]);

        Assert.Equal("--log", args.Source);
        Assert.False(args.Log);
    }

    [Fact]
    public void Flags_before_double_dash_still_count()
    {
        var args = LaunchArgs.Parse(["--log", "--", "http://127.0.0.1:1/x/0"]);

        Assert.True(args.Log);
        Assert.Equal("http://127.0.0.1:1/x/0", args.Source);
    }

    [Fact]
    public void Double_dash_then_a_flag_like_file_name()
    {
        Assert.Equal("--weird-name.mkv", LaunchArgs.Parse(["--", "--weird-name.mkv"]).Source);
    }

    [Fact]
    public void Register_and_unregister_flags()
    {
        var reg = LaunchArgs.Parse(["--register"]);
        Assert.True(reg.Register);
        Assert.False(reg.Unregister);
        Assert.Null(reg.Source);

        var unreg = LaunchArgs.Parse(["--unregister"]);
        Assert.True(unreg.Unregister);
        Assert.False(unreg.Register);
        Assert.Null(unreg.Source);
    }
}
