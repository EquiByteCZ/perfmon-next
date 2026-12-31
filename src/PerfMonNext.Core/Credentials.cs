using System.Text;
using System.Text.Json;

namespace PerfMonNext.Core;

public interface ISecretProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] protectedBytes);
}

public interface ICredentialVault
{
    /// <summary>Stores a credential for this session only (not remembered).</summary>
    void Set(string machineId, string userName, string password);
    /// <summary>Stores a credential and records whether the user chose to remember it on this PC.</summary>
    void Set(string machineId, string userName, string password, bool remember);
    bool TryGet(string machineId, out string userName, out string password);
    /// <summary>True when the credential is in memory and marked to be remembered on this PC.</summary>
    bool IsRemembered(string machineId);
    /// <summary>Turns remembering on or off for a stored credential. Turning it off removes it from disk on the next save.</summary>
    void SetRemembered(string machineId, bool remember);
    void Remove(string machineId);
    /// <summary>Serializes only the credentials marked as remembered.</summary>
    string ExportProtected(ISecretProtector protector);
    /// <summary>Loads stored credentials (all marked as remembered). Returns true when the file held entries that must not stay on disk and should be rewritten.</summary>
    bool ImportProtected(string json, ISecretProtector protector);
}

public sealed class MemoryCredentialVault : ICredentialVault
{
    /// <summary>Format written from 0.3.9 on. Version 1 files (0.3.8 and earlier) are read and rewritten as version 2.</summary>
    public const int CurrentVersion = 2;

    private readonly Dictionary<string, Entry> _items = new(StringComparer.Ordinal);

    private sealed record Entry(string User, string Password, bool Remembered);

    public void Set(string machineId, string userName, string password) =>
        Set(machineId, userName, password, remember: false);

    public void Set(string machineId, string userName, string password, bool remember) =>
        _items[machineId] = new Entry(userName, password, remember);

    public bool TryGet(string machineId, out string userName, out string password)
    {
        if (_items.TryGetValue(machineId, out var item))
        {
            userName = item.User;
            password = item.Password;
            return true;
        }

        userName = "";
        password = "";
        return false;
    }

    public bool IsRemembered(string machineId) =>
        _items.TryGetValue(machineId, out var item) && item.Remembered;

    public void SetRemembered(string machineId, bool remember)
    {
        if (_items.TryGetValue(machineId, out var item))
            _items[machineId] = item with { Remembered = remember };
    }

    public void Remove(string machineId) => _items.Remove(machineId);

    public string ExportProtected(ISecretProtector protector)
    {
        var entries = _items
            .Where(pair => pair.Value.Remembered)
            .Select(pair => new ProtectedEntry
            {
                MachineId = pair.Key,
                UserName = pair.Value.User,
                Secret = Convert.ToBase64String(protector.Protect(Encoding.UTF8.GetBytes(pair.Value.Password))),
                Remembered = true
            }).ToList();
        return JsonSerializer.Serialize(new ProtectedFile { Version = CurrentVersion, Entries = entries }, JsonDefaults.Options);
    }

    public bool ImportProtected(string json, ISecretProtector protector)
    {
        var file = JsonSerializer.Deserialize<ProtectedFile>(json, JsonDefaults.Options)
            ?? throw new WorkspaceFormatException("Credential file is empty.");
        if (file.Version > CurrentVersion)
            throw new WorkspaceFormatException("Credential file is newer than this build.");
        _items.Clear();
        var rewrite = file.Version < CurrentVersion;
        foreach (var entry in file.Entries)
        {
            // Version 1 files have no remember flag: every entry in them was written to disk, so keep it,
            // but rewrite the file in the version 2 format. Version 2 entries explicitly marked as not
            // remembered must not stay on disk.
            if (file.Version >= CurrentVersion && entry.Remembered == false)
            {
                rewrite = true;
                continue;
            }

            var password = Encoding.UTF8.GetString(protector.Unprotect(Convert.FromBase64String(entry.Secret)));
            _items[entry.MachineId] = new Entry(entry.UserName, password, Remembered: true);
        }

        return rewrite;
    }

    private sealed class ProtectedFile
    {
        public int Version { get; set; }
        public List<ProtectedEntry> Entries { get; set; } = [];
    }

    private sealed class ProtectedEntry
    {
        public string MachineId { get; set; } = "";
        public string UserName { get; set; } = "";
        public string Secret { get; set; } = "";
        public bool? Remembered { get; set; }
    }
}
