using System.Runtime.InteropServices;

namespace Marquee.Core.Launch;

/// <summary>Turns a redirected activation's command line into the argument array <see cref="LaunchArgs.Parse"/> takes.</summary>
public static partial class ActivationArgs
{
    /// <summary>Splits a command line with Windows' own rules (<c>CommandLineToArgvW</c>); a blank string gives no arguments.</summary>
    public static string[] Split(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        // CommandLineToArgvW answers an empty string with the current exe's path.
        if (string.IsNullOrWhiteSpace(commandLine)) return [];

        var argv = CommandLineToArgvW(commandLine, out var count);
        if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var result = new string[count];
            for (var i = 0; i < count; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { LocalFree(argv); }
    }

    /// <summary>Splits the arguments of a launch activation and drops a leading token that is the exe (ends in <c>.exe</c>).</summary>
    public static string[] FromLaunchArguments(string arguments)
    {
        var parts = Split(arguments);
        return parts.Length > 0 && parts[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? parts[1..] : parts;
    }

    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr hMem);
}
