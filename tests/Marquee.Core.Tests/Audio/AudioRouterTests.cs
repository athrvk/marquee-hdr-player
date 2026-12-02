using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Xunit.Abstractions;

namespace Marquee.Core.Tests.Audio;

public class AudioRouterTests(ITestOutputHelper output)
{
    static StreamInfo Audio(string codec, int channels = 6, int rate = 48000, long bitrate = 640_000, byte[]? extraData = null) => new(
        Index: 1, Kind: StreamKind.Audio, CodecName: codec, Language: null, Title: null,
        IsDefault: true, IsForced: false, IsCommentary: false, IsHearingImpaired: false, IsVisualImpaired: false,
        Channels: channels, ChannelLayoutMask: 0, SampleRate: rate, BitRate: bitrate, Profile: 0,
        Width: 0, Height: 0, FrameRate: 0, ColorTransfer: 0, ColorPrimaries: 0, ColorSpace: 0, ColorRange: 0,
        ExtraData: extraData ?? [], Dovi: null);

    [Theory]
    [InlineData("eac3", true, "Compressed")]
    [InlineData("eac3", false, "DecodeToPcm")]
    [InlineData("ac3", true, "Compressed")]
    [InlineData("ac3", false, "DecodeToPcm")]
    [InlineData("aac", false, "Compressed")]
    [InlineData("mp3", false, "Compressed")]
    [InlineData("truehd", true, "DecodeToPcm")]
    [InlineData("dts", true, "DecodeToPcm")]
    [InlineData("flac", true, "DecodeToPcm")]
    [InlineData("opus", true, "DecodeToPcm")]
    public void Routes_per_codec_matrix(string codec, bool dolby, string expected)
    {
        var route = AudioRouter.Decide(Audio(codec), dolby);
        Assert.Equal(expected, route.GetType().Name);
    }

    [Fact]
    public void Compressed_eac3_has_subtype_channels_rate_bitrate_only()
    {
        var route = Assert.IsType<AudioRoute.Compressed>(AudioRouter.Decide(Audio("eac3", 6, 48000, 768_000), true));
        Assert.Equal("EAC3", route.Properties.Subtype);
        Assert.Equal(6u, route.Properties.ChannelCount);
        Assert.Equal(48000u, route.Properties.SampleRate);
        Assert.Equal(768_000u, route.Properties.Bitrate);
        // Nothing beyond what the spike sets: the bag holds exactly the attributes those four fields produce.
        var reference = new Windows.Media.MediaProperties.AudioEncodingProperties
        {
            Subtype = "EAC3", ChannelCount = 6, SampleRate = 48000, Bitrate = 768_000,
        };
        Assert.Equal(reference.Properties.Keys.Order(), route.Properties.Properties.Keys.Order());
    }

    [Fact]
    public void Raw_aac_carries_payload_type_0_and_the_audio_specific_config()
    {
        byte[] asc = [0x11, 0x90]; // AAC LC, 48 kHz, stereo
        var route = Assert.IsType<AudioRoute.Compressed>(AudioRouter.Decide(Audio("aac", 2, 48000, 128_000, asc), false));

        Assert.Equal("AAC", route.Properties.Subtype);
        Assert.Equal(0u, route.Properties.Properties[AudioRouter.AacPayloadTypeAttribute]);
        Assert.Equal(
            new byte[] { 0, 0, 0xFE, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x11, 0x90 },
            (byte[])route.Properties.Properties[AudioRouter.UserDataAttribute]);
    }

    [Fact]
    public void Aac_without_extradata_is_treated_as_adts()
    {
        var route = Assert.IsType<AudioRoute.Compressed>(AudioRouter.Decide(Audio("aac", 2), false));

        Assert.Equal(1u, route.Properties.Properties[AudioRouter.AacPayloadTypeAttribute]);
        Assert.Equal(
            new byte[] { 1, 0, 0xFE, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            (byte[])route.Properties.Properties[AudioRouter.UserDataAttribute]);
    }

    // An ADTS frame starts with the 12-bit sync word 0xFFF; a raw AAC access unit carries no header.
    private static readonly byte[] AdtsFrame = [0xFF, 0xF1, 0x4C, 0x80, 0x2E, 0x7F, 0xFC, 0x21];
    private static readonly byte[] RawAccessUnit = [0x21, 0x10, 0x05, 0x00, 0xA0, 0x19];

    [Fact]
    public void An_adts_first_packet_means_payload_type_1_even_with_extradata()
    {
        byte[] asc = [0x11, 0x90];
        var route = Assert.IsType<AudioRoute.Compressed>(
            AudioRouter.Decide(Audio("aac", 2, 48000, 128_000, asc), false, AdtsFrame));

        Assert.Equal(1u, route.Properties.Properties[AudioRouter.AacPayloadTypeAttribute]);
        Assert.Equal(
            new byte[] { 1, 0, 0xFE, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            (byte[])route.Properties.Properties[AudioRouter.UserDataAttribute]);
    }

    [Fact]
    public void A_raw_first_packet_means_payload_type_0_even_without_extradata()
    {
        var route = Assert.IsType<AudioRoute.Compressed>(AudioRouter.Decide(Audio("aac", 2), false, RawAccessUnit));

        Assert.Equal(0u, route.Properties.Properties[AudioRouter.AacPayloadTypeAttribute]);
        Assert.Equal(
            new byte[] { 0, 0, 0xFE, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            (byte[])route.Properties.Properties[AudioRouter.UserDataAttribute]);

        byte[] asc = [0x11, 0x90];
        var withConfig = Assert.IsType<AudioRoute.Compressed>(
            AudioRouter.Decide(Audio("aac", 2, 48000, 128_000, asc), false, RawAccessUnit));
        Assert.Equal(0u, withConfig.Properties.Properties[AudioRouter.AacPayloadTypeAttribute]);
        Assert.Equal(
            new byte[] { 0, 0, 0xFE, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x11, 0x90 },
            (byte[])withConfig.Properties.Properties[AudioRouter.UserDataAttribute]);
    }

    [Fact]
    public void Without_a_first_packet_empty_extradata_still_means_adts()
    {
        var route = Assert.IsType<AudioRoute.Compressed>(AudioRouter.Decide(Audio("aac", 2), false, firstPacket: null));
        Assert.Equal(1u, route.Properties.Properties[AudioRouter.AacPayloadTypeAttribute]);

        byte[] asc = [0x11, 0x90];
        var raw = Assert.IsType<AudioRoute.Compressed>(
            AudioRouter.Decide(Audio("aac", 2, 48000, 128_000, asc), false, firstPacket: null));
        Assert.Equal(0u, raw.Properties.Properties[AudioRouter.AacPayloadTypeAttribute]);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xF1 }, true)]
    [InlineData(new byte[] { 0xFF, 0xF9, 0x50 }, true)]
    [InlineData(new byte[] { 0xFF, 0xE1 }, false)]
    [InlineData(new byte[] { 0xFF }, false)]
    [InlineData(new byte[] { 0x21, 0xF1 }, false)]
    [InlineData(new byte[0], false)]
    public void IsAdts_needs_the_full_12_bit_sync(byte[] packet, bool expected) =>
        Assert.Equal(expected, AudioRouter.IsAdts(packet));

    [Fact]
    public void Unknown_bitrate_falls_back_to_default()
    {
        var route = Assert.IsType<AudioRoute.Compressed>(AudioRouter.Decide(Audio("ac3", bitrate: 0), true));
        Assert.Equal("AC3", route.Properties.Subtype);
        Assert.Equal(640_000u, route.Properties.Bitrate);
    }

    [Fact]
    public async Task Probe_agrees_with_unfiltered_codec_query()
    {
        var all = await new Windows.Media.Core.CodecQuery().FindAllAsync(
            Windows.Media.Core.CodecKind.Audio, Windows.Media.Core.CodecCategory.Decoder, "");
        Assert.NotEmpty(all);
        bool installed = all.Any(c => c.DisplayName.Contains("Dolby Digital Plus Decoder", StringComparison.OrdinalIgnoreCase));

        var errors = new List<string>();
        bool present = await DolbyDecoderProbe.IsPresentAsync(errors.Add);
        output.WriteLine($"Dolby Digital Plus Decoder present: {present} (unfiltered query says {installed}); errors: {errors.Count}");

        Assert.Empty(errors);
        if (installed) Assert.True(present);
    }
}
