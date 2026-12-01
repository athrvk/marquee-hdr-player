namespace Marquee.Core.Launch;

/// <summary>
/// The slice of <c>HKEY_CURRENT_USER</c> that registration needs. <paramref name="subKey"/> is relative to HKCU;
/// a null <c>name</c> is the key's default value.
/// </summary>
public interface IRegistryWriter
{
    /// <summary>The string value, or null when the key or value does not exist.</summary>
    string? GetString(string subKey, string? name);

    /// <summary>Creates the key when needed and sets the value (REG_SZ).</summary>
    void SetString(string subKey, string? name, string value);

    /// <summary>Deletes the key and everything under it; a missing key is not an error.</summary>
    void DeleteTree(string subKey);

    /// <summary>Deletes one value; a missing key or value is not an error.</summary>
    void DeleteValue(string subKey, string name);
}
