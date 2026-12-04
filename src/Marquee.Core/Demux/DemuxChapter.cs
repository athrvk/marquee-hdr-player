namespace Marquee.Core.Demux;

/// <summary>
/// One chapter as the container wrote it: <see cref="Start"/> and <see cref="End"/> in stream time (the packets' time domain,
/// not yet shifted by the start position), <see cref="End"/> null when the container gave none, <see cref="Title"/> null when
/// blank. <c>Marquee.Core.Chapters.ChapterList.From</c> cleans the list.
/// </summary>
public sealed record DemuxChapter(TimeSpan Start, TimeSpan? End, string? Title);
