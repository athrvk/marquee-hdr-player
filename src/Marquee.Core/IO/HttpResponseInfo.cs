namespace Marquee.Core.IO;

/// <summary>
/// What the first successful HTTP response said about the resource.
/// </summary>
/// <param name="Length">
/// The total length: Content-Range's total (a 206), or Content-Length for a 200 or a 206 without Content-Range; -1 when
/// unknown, which includes a 206 with <c>bytes a-b/*</c> (its Content-Length is only the part's).
/// </param>
/// <param name="FileName">The Content-Disposition file name (<c>filename*</c> over <c>filename</c>, unquoted, folder parts stripped), or null.</param>
/// <param name="MediaType">The Content-Type media type (no parameters), or null.</param>
public sealed record HttpResponseInfo(long Length, string? FileName, string? MediaType);
