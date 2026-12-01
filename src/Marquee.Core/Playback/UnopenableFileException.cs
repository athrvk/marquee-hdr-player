namespace Marquee.Core.Playback;

/// <summary>A local file that can't be opened: missing, a folder, empty, or unreadable. The message is the line shown to the user.</summary>
public sealed class UnopenableFileException(string path, Exception? inner = null) : Exception(ErrorMessages.CantOpenFile, inner)
{
    /// <summary>The file's path, for the log only (never shown).</summary>
    public string Path { get; } = path;
}
