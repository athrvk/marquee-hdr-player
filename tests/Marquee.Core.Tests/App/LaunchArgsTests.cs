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
    public void M3u8_with_crlf_and_comments_skips_to_the_first_http_entry()
    {
        var m3u = Path.Combine(_dir, "list.m3u8");
        File.WriteAllText(m3u, "#EXTM3U\r\n#EXTINF:0,title\r\nC:\\x\\local.mkv\r\n  https://127.0.0.1:1/x/0  \r\n");

        Assert.Equal("https://127.0.0.1:1/x/0", LaunchArgs.Parse([m3u]).Source);
    }

    [Fact]
    public void M3u_without_http_entry_throws()
    {
        var m3u = Path.Combine(_dir, "empty.m3u");
        File.WriteAllText(m3u, "#EXTM3U\n#EXTINF:0\nC:\\x\\a.mkv\n");

        Assert.Throws<InvalidDataException>(() => LaunchArgs.Parse([m3u]));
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
