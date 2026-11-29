using FFmpegInteropX;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace DvSpike;

/// Stock FFmpegInteropX (no fork). FFmpeg demuxes and decodes audio; HEVC goes to the system decoder.
/// Experiment: the library gives no access to its stream descriptor, so set the DV tags on the descriptor
/// handed to us in the first video SampleRequested, i.e. as a format change before the first frame.
static class FFmpegSpike
{
    static readonly Guid RpuNalType = new("ed336efd-244f-428d-9153-28f399458890");

    public static async Task<MediaPlaybackItem> CreateAsync(SpikeOptions o)
    {
        Log.Section($"ffmpeginteropx: dv-tags={o.FFmpegDv}");
        var config = new MediaSourceConfig();
        config.Video.VideoDecoderMode = VideoDecoderMode.ForceSystemDecoder; // compressed HEVC to MF, so DV can apply
        config.General.ReadAheadBufferEnabled = true;
        if (Environment.GetEnvironmentVariable("SPIKE_HDR_ENABLED") == "1")
        {
            config.Video.HdrSupport = HdrSupport.Enabled;
            Log.Info("config.Video.HdrSupport = Enabled");
        }

        var fms = await FFmpegMediaSource.CreateFromUriAsync(o.Source!, config);
        Log.Info($"format={fms.FormatInfo.FormatName} duration={fms.Duration}");
        foreach (var v in fms.VideoStreams)
            Log.Info($"video stream {v.StreamIndex}: {v.CodecName} {v.PixelWidth}x{v.PixelHeight} engine={v.DecoderEngine} hdrMeta={v.HasHdrMetadata} hdrActive={v.IsHdrActive}");
        foreach (var a in fms.AudioStreams)
            Log.Info($"audio stream {a.StreamIndex}: {a.CodecName} ch={a.Channels} layout={a.ChannelLayout} engine={a.DecoderEngine} active={a.IsActive} lang={a.Language}");

        // In 2.x the MediaStreamSource only exists once a playback item has been created.
        var item = fms.CreateMediaPlaybackItem();
        var mss = fms.GetMediaStreamSource()
            ?? throw new InvalidOperationException("FFmpegInteropX exposed no MediaStreamSource even after CreateMediaPlaybackItem");
        bool seenVideo = false, seenAudio = false;
        mss.SampleRequested += (_, e) =>
        {
            switch (e.Request.StreamDescriptor)
            {
                case VideoStreamDescriptor v when !seenVideo:
                    seenVideo = true;
                    var p = v.EncodingProperties;
                    Log.Info($"library video descriptor: subtype={Names.Subtype(p.Subtype)} {p.Width}x{p.Height}");
                    foreach (var kv in p.Properties)
                        Log.Info($"  lib {Names.Attribute(kv.Key)} ({kv.Value?.GetType().Name}) = {Names.Value(kv.Value)}");
                    if (o.FFmpegDv)
                    {
                        if (Environment.GetEnvironmentVariable("SPIKE_DV_ONLY") != "1")
                        {
                            // The library sets no HDR10 attributes at all, so add the full minimal recipe.
                            p.Properties[new Guid("5fb0fce9-be5c-4935-a811-ec838f8eed93")] = 15u; // transfer: PQ (2084)
                            p.Properties[new Guid("dbfbe4d7-0740-4ee0-8192-850ab0e21935")] = 9u;  // primaries: BT.2020
                            p.Properties[new Guid("3e23d450-2c75-4d25-a00e-b91670d12327")] = 4u;  // matrix: BT.2020
                            p.Properties[new Guid("c21b8ee5-b956-4071-8daf-325edf5cab11")] = 2u;  // nominal range 16-235
                        }
                        p.Properties[SpikeOptions.CodecStringAttribute] = o.MssCodec ?? "dvhe.08";
                        p.Properties[RpuNalType] = 62u;
                        Log.Info("set HDR10 + DV tags on the live descriptor (format change before first video sample)");
                        foreach (var kv in p.Properties)
                            Log.Info($"  now {Names.Attribute(kv.Key)} ({kv.Value?.GetType().Name}) = {Names.Value(kv.Value)}");
                    }
                    break;
                case AudioStreamDescriptor a when !seenAudio:
                    seenAudio = true;
                    var ap = a.EncodingProperties;
                    Log.Info($"library audio descriptor: subtype={Names.Subtype(ap.Subtype)} ch={ap.ChannelCount} rate={ap.SampleRate} bits={ap.BitsPerSample}");
                    break;
            }
        };

        // Keep the FFmpegMediaSource alive for the whole playback; it owns the MediaStreamSource.
        Keep = fms;
        return item;
    }

    static FFmpegMediaSource? Keep;
}
