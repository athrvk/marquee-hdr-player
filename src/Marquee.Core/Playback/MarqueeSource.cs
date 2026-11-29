using System.Runtime.InteropServices.WindowsRuntime;
using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Video;
using Windows.Media.Core;
using Windows.Media.MediaProperties;

namespace Marquee.Core.Playback;

/// <summary>
/// Plays an <see cref="IByteSource"/> through Windows: FFmpeg demuxes it, a <see cref="PacketPump"/> thread fills
/// per-stream queues, and a <see cref="MediaStreamSource"/> hands the samples to Media Foundation. Video goes
/// compressed (with Dolby Vision tags when available); audio goes compressed or is decoded to PCM by FFmpeg,
/// per <see cref="AudioRouter"/>.
/// <para>
/// M1 plays the first video stream and the default audio stream (else the first); every other stream is turned
/// off in the demuxer. No seeking (<c>CanSeek = false</c>). A source failure is logged and ends every stream, so
/// playback ends (null samples) rather than hanging. A bad packet is logged and skipped.
/// </para>
/// <para>
/// Threading: only the pump thread calls the demuxer and decoders. <see cref="Open"/> reads the container header
/// on the calling thread and can block on the network, so don't call it on the UI thread.
/// </para>
/// </summary>
public sealed class MarqueeSource : IDisposable
{
    internal const int VideoQueueCapacity = 120;
    internal const int AudioQueueCapacity = 400;
    private static readonly TimeSpan PumpExitWait = TimeSpan.FromSeconds(2);

    private readonly IByteSource _source;
    private readonly PacketPump _pump;
    private readonly TimeSpan _frameDuration;
    private int _disposed;
    private int _videoSamplesServed;
    private int _audioSamplesServed;

    private MarqueeSource(
        IByteSource source, MediaDemuxer demuxer, StreamInfo? video, VideoPlan? plan,
        StreamInfo? audio, AudioEncodingProperties? audioProperties, PcmDecoder? pcm)
    {
        _source = source;
        Video = video;
        Audio = audio;

        var lanes = new List<PumpStream>();
        var descriptors = new List<IMediaStreamDescriptor>();
        if (video is not null && plan is not null)
        {
            lanes.Add(new PumpStream(video.Index, VideoQueueCapacity, p => [Compressed(p, plan.ToSample(p), p.IsKeyframe)]));
            descriptors.Add(new VideoStreamDescriptor(plan.Properties));
            var rate = plan.Properties.FrameRate;
            _frameDuration = rate.Numerator > 0 && rate.Denominator > 0
                ? TimeSpan.FromTicks(TimeSpan.TicksPerSecond * rate.Denominator / rate.Numerator)
                : TimeSpan.Zero;
        }
        if (audio is not null && audioProperties is not null)
        {
            Func<DemuxPacket, IEnumerable<PumpSample>> convert = pcm is null
                ? p => [Compressed(p, p.Data, isKeyframe: true)]
                : p => pcm.Decode(p).Select(f => new PumpSample(f.Samples, f.Timestamp, null, f.Duration, true));
            lanes.Add(new PumpStream(audio.Index, AudioQueueCapacity, convert));
            descriptors.Add(new AudioStreamDescriptor(audioProperties));
        }

        demuxer.SetActiveStreams(lanes.Select(l => l.Index).ToHashSet());

        Mss = new MediaStreamSource(descriptors[0])
        {
            CanSeek = false,
            BufferTime = TimeSpan.FromSeconds(1),
        };
        if (demuxer.Duration > TimeSpan.Zero) Mss.Duration = demuxer.Duration;
        for (int i = 1; i < descriptors.Count; i++) Mss.AddStreamDescriptor(descriptors[i]);
        Mss.Starting += OnStarting;
        Mss.SampleRequested += OnSampleRequested;
        Mss.Closed += OnClosed;

        // The pump thread is the demuxer's (and decoder's) only user from here on, so it frees them when it stops.
        _pump = new PacketPump(demuxer.TryReadPacket, lanes, log: RaiseLog, onExit: () =>
        {
            pcm?.Dispose();
            demuxer.Dispose();
        });
        _pump.Start();
    }

    public MediaStreamSource Mss { get; }

    /// <summary>The video stream being played, or null for an audio-only file.</summary>
    public StreamInfo? Video { get; }

    /// <summary>The audio stream being played, or null for a video-only file.</summary>
    public StreamInfo? Audio { get; }

    /// <summary>Diagnostics: skipped packets, source failures, end of stream. Raised on the pump or a Media Foundation thread.</summary>
    public event Action<string>? Log;

    /// <summary>Completes when the pump thread has stopped and freed the demuxer and decoder.</summary>
    internal Task PumpExited => _pump.Exited;

    /// <summary>Samples handed to Media Foundation so far (diagnostics and tests).</summary>
    internal int VideoSamplesServed => Volatile.Read(ref _videoSamplesServed);

    internal int AudioSamplesServed => Volatile.Read(ref _audioSamplesServed);

    /// <summary>
    /// Opens the container, picks the streams and starts reading ahead. Takes ownership of <paramref name="source"/>:
    /// it is disposed with this object, or before <see cref="Open"/> throws.
    /// Throws <see cref="UnsupportedMediaException"/> for a video codec Windows can't be handed, or a file with
    /// neither video nor audio; source and container errors propagate as they are.
    /// </summary>
    public static MarqueeSource Open(IByteSource source, PlaybackEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(env);

        MediaDemuxer? demuxer = null;
        PcmDecoder? pcm = null;
        try
        {
            demuxer = MediaDemuxer.Open(source);
            var streams = demuxer.Streams;
            var video = streams.FirstOrDefault(s => s.Kind == StreamKind.Video && !s.IsAttachedPicture);
            var audio = streams.FirstOrDefault(s => s.Kind == StreamKind.Audio && s.IsDefault)
                ?? streams.FirstOrDefault(s => s.Kind == StreamKind.Audio);
            if (video is null && audio is null)
                throw new UnsupportedMediaException("The file has no video or audio stream.");

            var plan = video is null ? null : VideoFormatBuilder.Build(video, env.DolbyVisionInstalled);

            AudioEncodingProperties? audioProperties = null;
            if (audio is not null)
            {
                switch (AudioRouter.Decide(audio, env.DolbyDecoderPresent))
                {
                    case AudioRoute.Compressed compressed:
                        audioProperties = compressed.Properties;
                        break;
                    default:
                        pcm = new PcmDecoder(audio);
                        audioProperties = pcm.OutputProperties;
                        break;
                }
            }

            return new MarqueeSource(source, demuxer, video, plan, audio, audioProperties, pcm);
        }
        catch
        {
            pcm?.Dispose();
            demuxer?.Dispose();
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Stops the pump, ends any pending sample request with a null sample, and disposes the source (which aborts a
    /// blocked read). The pump thread then frees the demuxer and decoder; this waits briefly for it.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _pump.Dispose();
        try
        {
            _source.Dispose();
        }
        catch (Exception ex)
        {
            RaiseLog($"disposing the source failed: {ex.GetType().Name}: {ex.Message}");
        }
        _pump.Exited.Wait(PumpExitWait);
    }

    private static PumpSample Compressed(DemuxPacket p, byte[] data, bool isKeyframe) =>
        new(data, p.Timestamp, p.DecodeTimestamp ?? p.Timestamp, p.Duration, isKeyframe);

    private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
    {
        try
        {
            args.Request.SetActualStartPosition(TimeSpan.Zero);
        }
        catch (Exception ex)
        {
            RaiseLog($"start request failed: 0x{ex.HResult:X8} {ex.Message}");
        }
    }

    private void OnClosed(MediaStreamSource sender, MediaStreamSourceClosedEventArgs args)
    {
        try
        {
            RaiseLog($"media stream source closed: {args.Request.Reason}");
        }
        catch
        {
            // Diagnostics only.
        }
    }

    private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        MediaStreamSourceSampleRequest request;
        MediaStreamSourceSampleRequestDeferral deferral;
        try
        {
            request = args.Request;
            deferral = request.GetDeferral();
        }
        catch (Exception ex)
        {
            RaiseLog($"sample request failed: 0x{ex.HResult:X8} {ex.Message}");
            return;
        }
        _ = ServeAsync(request, deferral);
    }

    /// <summary>Answers one request from the pump's queue; never throws (it runs unobserved).</summary>
    private async Task ServeAsync(MediaStreamSourceSampleRequest request, MediaStreamSourceSampleRequestDeferral deferral)
    {
        try
        {
            bool isVideo = request.StreamDescriptor is VideoStreamDescriptor;
            var stream = isVideo ? Video : Audio;
            var sample = stream is null ? null : await _pump.ReadAsync(stream.Index).ConfigureAwait(false);
            request.Sample = sample is null ? null : ToMediaSample(sample, isVideo);
            if (sample is not null)
            {
                if (isVideo) Interlocked.Increment(ref _videoSamplesServed);
                else Interlocked.Increment(ref _audioSamplesServed);
            }
        }
        catch (Exception ex)
        {
            RaiseLog($"sample request failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            try { request.Sample = null; } catch { /* the request is already gone */ }
        }
        finally
        {
            try { deferral.Complete(); } catch { /* the source was closed meanwhile */ }
        }
    }

    private MediaStreamSample ToMediaSample(PumpSample s, bool isVideo)
    {
        var sample = MediaStreamSample.CreateFromBuffer(s.Data.AsBuffer(), s.Timestamp);
        sample.KeyFrame = s.IsKeyframe;
        if (s.DecodeTimestamp is { } dts) sample.DecodeTimestamp = dts;
        var duration = s.Duration > TimeSpan.Zero ? s.Duration : isVideo ? _frameDuration : TimeSpan.Zero;
        if (duration > TimeSpan.Zero) sample.Duration = duration;
        return sample;
    }

    private void RaiseLog(string message)
    {
        try
        {
            Log?.Invoke(message);
        }
        catch
        {
            // A throwing subscriber must not break playback.
        }
    }
}
