using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.Playback;

namespace Marquee.Core.Tests.Demux;

public class ContainerTitleTests
{
    [FfmpegFact]
    public void Container_title_is_read_from_the_format_metadata()
    {
        using var source = new FileByteSource(SyntheticClips.TitledMkv());
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Equal("Northbound S01E03 The Pass", demuxer.Title);
    }

    [FfmpegFact]
    public void An_untitled_container_has_no_title()
    {
        using var source = new FileByteSource(SyntheticClips.H264AacMp4());
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Null(demuxer.Title);
    }

    [FfmpegFact]
    public async Task The_source_passes_the_container_title_on()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.TitledMkv()), env);

        Assert.Equal("Northbound S01E03 The Pass", source.ContainerTitle);
    }
}
