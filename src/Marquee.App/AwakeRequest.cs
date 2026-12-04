using System.Runtime.InteropServices;
using Marquee.Core.Playback;

namespace Marquee.App;

/// <summary>
/// <see cref="IAwakeRequest"/> over <c>SetThreadExecutionState</c>. The state belongs to the calling thread, so both calls
/// come from the UI thread, which lives as long as the window.
/// </summary>
sealed class AwakeRequest : IAwakeRequest
{
    const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);

    public bool Hold() => SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED) != 0;

    public void Release() => SetThreadExecutionState(ES_CONTINUOUS);
}
