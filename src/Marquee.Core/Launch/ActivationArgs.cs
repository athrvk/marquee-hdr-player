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

    /// <summary>
    /// Splits the arguments of a launch activation into the arguments after the exe.
    /// <list type="bullet">
    /// <item><paramref name="unpackaged"/> (no package identity): the arguments are the whole command line, so argv[0] is
    /// always the exe, however it was typed (<c>marquee clip.mkv</c>, a quoted full path): it is dropped.</item>
    /// <item>Packaged: the arguments come without the exe; a leading token that ends in <c>.exe</c> is still dropped.</item>
    /// </list>
    /// </summary>
    public static string[] FromLaunchArguments(string arguments, bool unpackaged)
    {
        var parts = Split(arguments);
        if (parts.Length == 0) return parts;
        return unpackaged || parts[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? parts[1..] : parts;
    }

    /// <summary>
    /// The arguments for a file activation: <c>--</c> and the first path, the shape of <c>Marquee.exe -- &lt;path&gt;</c>.
    /// Empty when there is no path or the first is blank (only the first is ever played).
    /// </summary>
    public static string[] FromFile(IReadOnlyList<string?> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.Count > 0 && !string.IsNullOrWhiteSpace(paths[0]) ? ["--", paths[0]!] : [];
    }

    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr hMem);
}
