using Microsoft.Win32;

namespace Marquee.Core.Launch;

/// <summary>The real HKCU. Not unit-tested: tests use a fake <see cref="IRegistryWriter"/>.</summary>
public sealed class CurrentUserRegistry : IRegistryWriter
{
    public string? GetString(string subKey, string? name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        return key?.GetValue(name ?? "", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public void SetString(string subKey, string? name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
        key.SetValue(name ?? "", value, RegistryValueKind.String);
    }

    public void DeleteTree(string subKey)
        => Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);

    public void DeleteValue(string subKey, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}
