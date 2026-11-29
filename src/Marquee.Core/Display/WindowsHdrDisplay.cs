using System.Runtime.InteropServices;

namespace Marquee.Core.Display;

/// <summary>
/// Windows HDR through the display configuration API (QueryDisplayConfig / DisplayConfigGetDeviceInfo /
/// DisplayConfigSetDeviceInfo). Prefers GET_ADVANCED_COLOR_INFO_2 / SET_HDR_STATE (Windows 11 24H2+, where the older
/// "advanced color" bits also cover SDR auto color management) and falls back to GET_ADVANCED_COLOR_INFO /
/// SET_ADVANCED_COLOR_STATE. Thin wrapper: no decisions here, and it never throws.
/// </summary>
public sealed class WindowsHdrDisplay(Action<string>? log = null) : IHdrDisplay
{
    public DisplayTarget? TargetForWindow(IntPtr hwnd)
    {
        try
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfoW(monitor, ref info))
            {
                log?.Invoke($"hdr: no monitor for the window (error {Marshal.GetLastPInvokeError()})");
                return null;
            }

            var paths = QueryActivePaths();
            if (paths is null) return null;
            foreach (var path in paths)
            {
                var name = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                name.header = Header(DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                    path.sourceInfo.adapterId, path.sourceInfo.id);
                var rc = DisplayConfigGetDeviceInfo(ref name);
                if (rc != ERROR_SUCCESS) continue;
                if (string.Equals(name.viewGdiDeviceName, info.szDevice, StringComparison.OrdinalIgnoreCase))
                    return new DisplayTarget(path.targetInfo.adapterId.ToInt64(), path.targetInfo.id);
            }
            log?.Invoke($"hdr: no active display path for monitor {info.szDevice}");
            return null;
        }
        catch (Exception ex)
        {
            log?.Invoke($"hdr: target lookup failed: {ex.Message}");
            return null;
        }
    }

    public string? StableId(DisplayTarget t) => DevicePath(Luid(t), t.TargetId);

    public DisplayTarget? Resolve(string stableId)
    {
        try
        {
            var paths = QueryActivePaths();
            if (paths is null) return null;
            foreach (var path in paths)
            {
                if (string.Equals(DevicePath(path.targetInfo.adapterId, path.targetInfo.id), stableId, StringComparison.OrdinalIgnoreCase))
                    return new DisplayTarget(path.targetInfo.adapterId.ToInt64(), path.targetInfo.id);
            }
            return null;
        }
        catch (Exception ex)
        {
            log?.Invoke($"hdr: resolving a device path failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>The monitor device path of a target (DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME), or null.</summary>
    private string? DevicePath(LUID adapter, uint targetId)
    {
        try
        {
            var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = Header(DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(), adapter, targetId),
            };
            var rc = DisplayConfigGetDeviceInfo(ref name);
            if (rc != ERROR_SUCCESS)
            {
                log?.Invoke($"hdr: GET_TARGET_NAME for {adapter.ToInt64():X16}/{targetId} returned {rc}");
                return null;
            }
            return string.IsNullOrEmpty(name.monitorDevicePath) ? null : name.monitorDevicePath;
        }
        catch (Exception ex)
        {
            log?.Invoke($"hdr: GET_TARGET_NAME failed: {ex.Message}");
            return null;
        }
    }

    public bool IsHdrSupported(DisplayTarget t) => Query(t) is { } c && c.Supported;

    public bool IsHdrEnabled(DisplayTarget t) => Query(t) is { } c && c.Enabled;

    public bool TrySetHdrEnabled(DisplayTarget t, bool enabled, out string? error)
    {
        try
        {
            var current = Query(t);
            if (current is null)
            {
                error = $"cannot read the colour state of {t}";
                return false;
            }

            int rc;
            if (current.Value.V2)
            {
                var set = new DISPLAYCONFIG_SET_HDR_STATE
                {
                    header = Header(DISPLAYCONFIG_DEVICE_INFO_SET_HDR_STATE, Marshal.SizeOf<DISPLAYCONFIG_SET_HDR_STATE>(), Luid(t), t.TargetId),
                    value = enabled ? 1u : 0u,
                };
                rc = DisplayConfigSetDeviceInfo(ref set);
            }
            else
            {
                var set = new DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE
                {
                    header = Header(DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE,
                        Marshal.SizeOf<DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>(), Luid(t), t.TargetId),
                    value = enabled ? 1u : 0u,
                };
                rc = DisplayConfigSetDeviceInfo(ref set);
            }

            if (rc != ERROR_SUCCESS)
            {
                error = $"DisplayConfigSetDeviceInfo({(current.Value.V2 ? "SET_HDR_STATE" : "SET_ADVANCED_COLOR_STATE")}) returned {rc}";
                return false;
            }
            log?.Invoke($"hdr: {t} set enabled={enabled} via {(current.Value.V2 ? "SET_HDR_STATE" : "SET_ADVANCED_COLOR_STATE")}");
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private readonly record struct ColorState(bool V2, bool Supported, bool Enabled);

    /// <summary>
    /// Decodes GET_ADVANCED_COLOR_INFO_2. Supported is bit 4 (highDynamicRangeSupported). Enabled means the display is actually in
    /// HDR, i.e. activeColorMode == HDR: bit 5 (highDynamicRangeUserEnabled) alone can stay set while the active mode is SDR, for
    /// example after a SET_HDR_STATE that Windows refused with ERROR_ACCESS_DENIED on a locked session.
    /// </summary>
    internal static (bool Supported, bool Enabled) DecodeInfo2(uint value, int activeColorMode) =>
        ((value & (1u << 4)) != 0, activeColorMode == DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR);

    private ColorState? Query(DisplayTarget t)
    {
        try
        {
            var info2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
            {
                header = Header(DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2,
                    Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(), Luid(t), t.TargetId),
            };
            var rc = DisplayConfigGetDeviceInfo(ref info2);
            if (rc == ERROR_SUCCESS)
            {
                var v = info2.value;
                var (supported, enabled) = DecodeInfo2(v, info2.activeColorMode);
                var state = new ColorState(true, supported, enabled);
                log?.Invoke($"hdr: {t} GET_ADVANCED_COLOR_INFO_2 value=0x{v:X} userEnabled={(v & (1u << 5)) != 0} activeColorMode={info2.activeColorMode} -> supported={state.Supported} enabled={state.Enabled}");
                return state;
            }

            var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
            {
                header = Header(DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO,
                    Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(), Luid(t), t.TargetId),
            };
            var rc1 = DisplayConfigGetDeviceInfo(ref info);
            if (rc1 != ERROR_SUCCESS)
            {
                log?.Invoke($"hdr: {t} colour info failed (INFO_2 returned {rc}, INFO returned {rc1})");
                return null;
            }
            // bit 0 advancedColorSupported, bit 1 advancedColorEnabled, bit 3 advancedColorForceDisabled.
            var v1 = info.value;
            var legacy = new ColorState(false, (v1 & 1u) != 0 && (v1 & (1u << 3)) == 0, (v1 & (1u << 1)) != 0);
            log?.Invoke($"hdr: {t} GET_ADVANCED_COLOR_INFO (INFO_2 returned {rc}) value=0x{v1:X} -> supported={legacy.Supported} enabled={legacy.Enabled}");
            return legacy;
        }
        catch (Exception ex)
        {
            log?.Invoke($"hdr: {t} colour info failed: {ex.Message}");
            return null;
        }
    }

    private DISPLAYCONFIG_PATH_INFO[]? QueryActivePaths()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var rc = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount);
            if (rc != ERROR_SUCCESS)
            {
                log?.Invoke($"hdr: GetDisplayConfigBufferSizes returned {rc}");
                return null;
            }
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            rc = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (rc == ERROR_INSUFFICIENT_BUFFER) continue; // the topology changed between the two calls
            if (rc != ERROR_SUCCESS)
            {
                log?.Invoke($"hdr: QueryDisplayConfig returned {rc}");
                return null;
            }
            return paths[..(int)pathCount];
        }
        log?.Invoke("hdr: QueryDisplayConfig kept returning ERROR_INSUFFICIENT_BUFFER");
        return null;
    }

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header(int type, int size, LUID adapter, uint id) =>
        new() { type = type, size = (uint)size, adapterId = adapter, id = id };

    private static LUID Luid(DisplayTarget t) => LUID.FromInt64(t.AdapterLuid);

    /// <summary>Marshalled sizes, for a smoke check against the Windows SDK (expected 72, 64, 84, 420, 32, 36, 24, 24, 104).</summary>
    public static string StructSizes() =>
        $"path={Marshal.SizeOf<DISPLAYCONFIG_PATH_INFO>()} mode={Marshal.SizeOf<DISPLAYCONFIG_MODE_INFO>()} " +
        $"sourceName={Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>()} targetName={Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>()} colorInfo={Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>()} " +
        $"colorInfo2={Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>()} setAdvanced={Marshal.SizeOf<DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>()} " +
        $"setHdr={Marshal.SizeOf<DISPLAYCONFIG_SET_HDR_STATE>()} monitorInfo={Marshal.SizeOf<MONITORINFOEXW>()}";

    // ---- Win32 ----

    private const int ERROR_SUCCESS = 0;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
    private const int DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE = 10;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2 = 15;
    private const int DISPLAYCONFIG_DEVICE_INFO_SET_HDR_STATE = 16;
    private const int DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;

        public readonly long ToInt64() => ((long)HighPart << 32) | LowPart;

        public static LUID FromInt64(long value) => new() { LowPart = (uint)(value & 0xFFFF_FFFF), HighPart = (int)(value >> 32) };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public int outputTechnology;
        public int rotation;
        public int scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public int scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    /// <summary>Not read: only sized (64 bytes, 8-byte aligned union of target/source/desktop modes).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        [FieldOffset(0)] public int infoType;
        [FieldOffset(4)] public uint id;
        [FieldOffset(8)] public LUID adapterId;
        [FieldOffset(16)] public ulong unionStart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public int outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public int colorEncoding;
        public uint bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public int colorEncoding;
        public uint bitsPerColorChannel;
        public int activeColorMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_HDR_STATE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public int monitorLeft, monitorTop, monitorRight, monitorBottom;
        public int workLeft, workTop, workRight, workBottom;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE setPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_HDR_STATE setPacket);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);
}
