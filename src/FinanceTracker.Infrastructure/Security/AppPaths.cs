namespace FinanceTracker.Infrastructure.Security;

public sealed class VaultOptions
{
    public const string SectionName = "Vault";

    /// <summary>
    /// Where the old local vault (finance.db and vault.json) lives, for <c>import-local</c>. Defaults to the
    /// per-user app data folder.
    /// </summary>
    public string? DataDirectory { get; set; }

    /// <summary>Minutes of inactivity before the vault locks itself.</summary>
    public int IdleLockMinutes { get; set; } = 15;

    public string ResolveDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(DataDirectory))
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(DataDirectory));
        }

        var root = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "FinanceTracker");
    }
}
