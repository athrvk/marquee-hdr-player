using Marquee.Core.Demux;
using Marquee.Core.IO;

namespace Marquee.Core.Subtitles;

/// <summary>
/// Reads a whole subtitle file next to the video into cues, through FFmpeg: the bytes are turned into UTF-8
/// (<see cref="SubtitleEncoding.ToUtf8"/>), demuxed from memory with only the text subtitle demuxers allowed
/// (<see cref="FormatWhitelist"/>), and every packet of the first subtitle stream is decoded. The reader owns its demuxer and
/// decoder and disposes both; nothing is shared with a playing source's pump. Never throws: a file that can't be read gives an
/// empty list and one log line.
/// </summary>
public static class SidecarReader
{
    /// <summary>The FFmpeg demuxers a subtitle file may open with (<c>.ssa</c> files go through <c>ass</c>).</summary>
    public const string FormatWhitelist = "srt,ass,webvtt";

    /// <summary>Reads the file at <see cref="SidecarFile.Path"/>. The log line names the file, never its folder.</summary>
    public static IReadOnlyList<SubtitleCue> Read(SidecarFile file, int streamIndex, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        var name = Path.GetFileName(file.Path);
        byte[] content;
        try
        {
            content = File.ReadAllBytes(file.Path);
        }
        catch (Exception ex)
        {
            // The exception's type, not its message: an IO message carries the full path.
            log?.Invoke($"Subtitle file not read (could not read the file): {name}: {ex.GetType().Name}");
            return [];
        }
        return ReadContent(content, streamIndex, SubtitleEncoding.SystemFallback, log, name);
    }

    /// <summary>Reads a subtitle file's content; the cues carry <paramref name="streamIndex"/> and come in time order.</summary>
    public static IReadOnlyList<SubtitleCue> Read(byte[] content, int streamIndex, Action<string>? log = null) =>
        ReadContent(content, streamIndex, SubtitleEncoding.SystemFallback, log, null);

    /// <summary>Reads a subtitle file's content with the encoding for invalid UTF-8 given (tests pin it).</summary>
    internal static IReadOnlyList<SubtitleCue> Read(byte[] content, int streamIndex, System.Text.Encoding fallback, Action<string>? log) =>
        ReadContent(content, streamIndex, fallback, log, null);

    private static IReadOnlyList<SubtitleCue> ReadContent(
        byte[] content, int streamIndex, System.Text.Encoding fallback, Action<string>? log, string? name)
    {
        var what = name is null ? "" : $": {name}";
        try
        {
            ArgumentNullException.ThrowIfNull(content);
            using var source = new MemoryByteSource(SubtitleEncoding.ToUtf8(content, fallback));

            MediaDemuxer demuxer;
            try
            {
                demuxer = MediaDemuxer.Open(source, FormatWhitelist);
            }
            catch (Exception ex)
            {
                log?.Invoke($"Subtitle file not read (could not open){what}: {ex.Message}");
                return [];
            }

            // Disposed before the source it reads from (using declarations dispose in reverse order).
            using (demuxer)
            {
                var stream = demuxer.Streams.FirstOrDefault(s => s.Kind == StreamKind.Subtitle);
                if (stream is null)
                {
                    log?.Invoke($"Subtitle file not read (no subtitle stream){what}");
                    return [];
                }
                demuxer.SetActiveStreams(new HashSet<int> { stream.Index });

                using var decoder = new SubtitleDecoder(stream);
                var cues = new List<SubtitleCue>();
                while (demuxer.TryReadPacket(out var packet))
                {
                    if (packet.StreamIndex != stream.Index) continue;
                    foreach (var (start, duration, text) in decoder.Decode(packet))
                        cues.Add(SubtitleCue.FromDecoded(streamIndex, start, duration, text));
                }
                return cues.OrderBy(c => c.Start).ToList(); // stable: cues at the same time keep the file's order
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"Subtitle file not read{what}: {ex.Message}");
            return [];
        }
    }
}
