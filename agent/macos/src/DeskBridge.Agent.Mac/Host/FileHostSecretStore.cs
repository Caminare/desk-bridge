using DeskBridge.Agent.Core.Relay;

namespace DeskBridge.Agent.Mac.Host;

/// <summary>
/// Stores the per-host secret in a file only the current user can read or write (mode 0600), like an SSH key. FileVault
/// encrypts it at rest. Not the Keychain yet: an unsigned agent gets a new identity with every update, and the
/// Keychain would then ask the user to allow access again, which a background agent can't wait on.
/// </summary>
public sealed class FileHostSecretStore(string path) : IHostSecretStore
{
    public string? Load()
    {
        try
        {
            if (!File.Exists(path)) return null;
            string secret = File.ReadAllText(path).Trim();
            return secret.Length == 0 ? null : secret;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable: behave as not enrolled; the relay decides.
            return null;
        }
    }

    public void Save(string secret)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(tmp, options))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(secret);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public void Clear()
    {
        if (File.Exists(path)) File.Delete(path);
    }

    public override string ToString() => nameof(FileHostSecretStore);
}
