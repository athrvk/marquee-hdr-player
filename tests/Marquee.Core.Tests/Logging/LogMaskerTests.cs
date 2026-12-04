using Marquee.Core.Logging;

namespace Marquee.Core.Tests.Logging;

public class LogMaskerTests
{
    private static readonly string Profile = Path.Combine(Path.GetTempPath(), "profile-home").TrimEnd('\\');

    private static string FakeDrivePath(string rest)
    {
        char drive = 'Q';
        return $"{drive}:\\{rest}";
    }

    [Fact]
    public void A_stremio_url_loses_its_id()
    {
        var line = "GET http://127.0.0.1:11470/" + new string('a', 40) + "/0 ok";
        Assert.Equal("GET http://127.0.0.1:11470/<id>/0 ok", LogMasker.Mask(line, Profile));
    }

    [Fact]
    public void A_long_base64url_segment_is_hidden()
    {
        var line = "https://example.test/" + new string('Z', 24) + "/x";
        Assert.Equal("https://example.test/<id>/x", LogMasker.Mask(line, Profile));
    }

    [Fact]
    public void A_query_string_is_hidden()
    {
        Assert.Equal("open https://example.test/video?…", LogMasker.Mask("open https://example.test/video?token=abc&x=1", Profile));
    }

    [Fact]
    public void Short_path_segments_are_kept()
    {
        const string line = "http://127.0.0.1:11470/movie/tt0000001.json";
        Assert.Equal(line, LogMasker.Mask(line, Profile));
    }

    [Fact]
    public void The_profile_folder_becomes_a_tilde()
    {
        var path = Path.Combine(Profile, "Videos", "clip.mkv");
        Assert.Equal("opening ~\\Videos\\clip.mkv", LogMasker.Mask("opening " + path, Profile));
        Assert.Equal("opening ~\\videos\\clip.mkv", LogMasker.Mask("opening " + path.ToLowerInvariant(), Profile));
    }

    [Fact]
    public void Another_local_path_keeps_only_its_file_name()
    {
        var path = FakeDrivePath("Media\\Shows\\clip.mkv");
        Assert.Equal("opening …\\clip.mkv", LogMasker.Mask("opening " + path, Profile));

        var unc = "\\\\server\\share\\dir\\other.mp4";
        Assert.Equal("opening …\\other.mp4", LogMasker.Mask("opening " + unc, Profile));

        var quoted = $"Could not find file '{FakeDrivePath("Media\\My Show\\clip one.mkv")}'.";
        Assert.Equal("Could not find file '…\\clip one.mkv'.", LogMasker.Mask(quoted, Profile));
    }

    [Fact]
    public void An_apostrophe_inside_a_quoted_path_does_not_end_it()
    {
        var quoted = $"Could not find file '{FakeDrivePath("Bob's Videos\\x.mkv")}'.";
        Assert.Equal("Could not find file '…\\x.mkv'.", LogMasker.Mask(quoted, Profile));

        var atEnd = $"opening '{FakeDrivePath("Bob's Videos\\Show's Name\\y.mkv")}'";
        Assert.Equal("opening '…\\y.mkv'", LogMasker.Mask(atEnd, Profile));
    }

    [Fact]
    public void An_unquoted_path_with_spaces_keeps_only_its_file_name()
    {
        Assert.Equal("opening …\\file.mkv at 0 s",
            LogMasker.Mask("opening " + FakeDrivePath("My Media\\Show\\file.mkv") + " at 0 s", Profile));
        Assert.Equal("opening …\\x.mkv",
            LogMasker.Mask("opening " + FakeDrivePath("Jane Doe\\Videos\\x.mkv"), Profile));
    }

    [Fact]
    public void A_path_that_only_starts_like_the_profile_is_not_a_tilde()
    {
        var other = Profile + "x\\Videos\\y.mkv";
        Assert.Equal("opening …\\y.mkv", LogMasker.Mask("opening " + other, Profile));
    }

    [Fact]
    public void A_url_ending_in_punctuation_still_loses_its_id()
    {
        var id = new string('a', 40);
        Assert.Equal("see http://127.0.0.1:11470/<id>, then", LogMasker.Mask($"see http://127.0.0.1:11470/{id}, then", Profile));
        Assert.Equal("(http://127.0.0.1:11470/<id>/0)", LogMasker.Mask($"(http://127.0.0.1:11470/{id}/0)", Profile));
        Assert.Equal("http://127.0.0.1:11470/<id>.", LogMasker.Mask($"http://127.0.0.1:11470/{id}.", Profile));
    }

    [Fact]
    public void An_id_inside_a_segment_is_masked()
    {
        var id = new string('c', 40);
        Assert.Equal("http://127.0.0.1:11470/<id>.json", LogMasker.Mask($"http://127.0.0.1:11470/{id}.json", Profile));
    }

    [Fact]
    public void A_display_path_keeps_its_first_segment()
    {
        Assert.Equal("monitor DISPLAY#TSTx#…", LogMasker.Mask("monitor DISPLAY#TSTx#4&1a2b&0&UID1#{guid}", Profile));
    }

    [Fact]
    public void A_line_without_anything_to_hide_is_unchanged()
    {
        Assert.Equal("seek to 12.5 s", LogMasker.Mask("seek to 12.5 s", null));
    }

    [Fact]
    public void Update_lines_mask_the_profile()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        var line = $"update: downloading to {profile}\\AppData\\Local\\Marquee\\updates\\x.part";
        Assert.Equal("update: downloading to ~\\AppData\\Local\\Marquee\\updates\\x.part", LogMasker.Mask(line, profile));
    }
}
