namespace Marquee.Core.IO;

/// <summary>
/// What the first successful HTTP response said about the resource.
/// </summary>
/// <param name="Length">The total length (Content-Range's, else Content-Length), or -1 when unknown.</param>
/// <param name="FileName">The Content-Disposition file name (<c>filename*</c> over <c>filename</c>, unquoted, folder parts stripped), or null.</param>
/// <param name="MediaType">The Content-Type media type (no parameters), or null.</param>
public sealed record HttpResponseInfo(long Length, string? FileName, string? MediaType);
