using Xunit;

using System.Text;
using System.Text.Json;
using PerfMonNext.Core;

namespace PerfMonNext.Core.Tests;

public class CredentialPersistenceTests
{
    private sealed class ReverseProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plaintext)
        {
            var copy = plaintext.ToArray();
            Array.Reverse(copy);
            return copy;
        }

        public byte[] Unprotect(byte[] protectedBytes) => Protect(protectedBytes);
    }

    private static readonly ReverseProtector Protector = new();

    private static List<string> StoredIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("entries").EnumerateArray()
            .Select(e => e.GetProperty("machineId").GetString()!).ToList();
    }

    private static string SecretOf(string password) =>
        Convert.ToBase64String(Protector.Protect(Encoding.UTF8.GetBytes(password)));

    /// <summary>Models "remove a machine": drop it from the vault and save, as RemoveMachine does.</summary>
    private static string RemoveAndSave(MemoryCredentialVault vault, string id)
    {
        vault.Remove(id);
        return vault.ExportProtected(Protector);
    }

    [Fact]
    public void Removing_a_machine_does_not_persist_other_non_remembered_passwords()
    {
        var vault = new MemoryCredentialVault();
        vault.Set("a", @"CONTOSO\a", "remembered-a", remember: true);
        vault.Set("b", @"CONTOSO\b", "session-only-b", remember: false);
        vault.Set("c", @"CONTOSO\c", "remembered-c", remember: true);

        var saved = RemoveAndSave(vault, "c");

        Assert.Equal(["a"], StoredIds(saved));
        Assert.DoesNotContain(SecretOf("session-only-b"), saved);
        // The session-only password is still usable in memory.
        Assert.True(vault.TryGet("b", out _, out var b));
        Assert.Equal("session-only-b", b);
    }

    [Fact]
    public void Removing_the_only_remembered_machine_leaves_no_passwords_on_disk()
    {
        var vault = new MemoryCredentialVault();
        vault.Set("a", "u", "remembered-a", remember: true);
        vault.Set("b", "u", "session-only-b", remember: false);

        var saved = RemoveAndSave(vault, "a");

        Assert.Empty(StoredIds(saved));
    }

    [Fact]
    public void Adding_a_remembered_machine_does_not_persist_earlier_non_remembered_passwords()
    {
        // Add server B without remember, then add server or cluster nodes A with remember: the add saves.
        var vault = new MemoryCredentialVault();
        vault.Set("b", "u", "session-only-b", remember: false);
        vault.Set("n1", "u", "cluster-pw", remember: true);
        vault.Set("n2", "u", "cluster-pw", remember: true);

        var saved = vault.ExportProtected(Protector);

        Assert.Equal(["n1", "n2"], StoredIds(saved).OrderBy(x => x).ToList());
        Assert.DoesNotContain(SecretOf("session-only-b"), saved);
    }

    [Fact]
    public void Remembered_passwords_round_trip_through_save_and_load()
    {
        var vault = new MemoryCredentialVault();
        vault.Set("a", @"CONTOSO\jaromir", "s3cret", remember: true);
        vault.Set("b", @"CONTOSO\other", "session", remember: false);
        var saved = vault.ExportProtected(Protector);

        var copy = new MemoryCredentialVault();
        Assert.False(copy.ImportProtected(saved, Protector));
        Assert.True(copy.TryGet("a", out var user, out var password));
        Assert.Equal(@"CONTOSO\jaromir", user);
        Assert.Equal("s3cret", password);
        Assert.True(copy.IsRemembered("a"));
        Assert.False(copy.TryGet("b", out _, out _));
    }

    [Fact]
    public void Turning_remember_off_removes_the_stored_password_on_next_save()
    {
        var vault = new MemoryCredentialVault();
        vault.Set("a", "u", "pw-a", remember: true);
        vault.Set("b", "u", "pw-b", remember: true);

        vault.SetRemembered("a", false);
        var saved = vault.ExportProtected(Protector);

        Assert.Equal(["b"], StoredIds(saved));
        Assert.DoesNotContain(SecretOf("pw-a"), saved);
        Assert.True(vault.TryGet("a", out _, out var a));
        Assert.Equal("pw-a", a);
    }

    [Fact]
    public void Plain_set_keeps_a_credential_session_only()
    {
        var vault = new MemoryCredentialVault();
        vault.Set("a", "u", "pw-a");
        Assert.False(vault.IsRemembered("a"));
        Assert.Empty(StoredIds(vault.ExportProtected(Protector)));
    }

    [Fact]
    public void Legacy_file_is_loaded_and_flagged_for_rewrite_in_the_new_format()
    {
        var legacy = JsonSerializer.Serialize(new
        {
            version = 1,
            entries = new[]
            {
                new { machineId = "a", userName = "u", secret = SecretOf("pw-a") },
                new { machineId = "b", userName = "u", secret = SecretOf("pw-b") }
            }
        });

        var vault = new MemoryCredentialVault();
        Assert.True(vault.ImportProtected(legacy, Protector));
        Assert.True(vault.TryGet("a", out _, out var a));
        Assert.Equal("pw-a", a);

        var rewritten = vault.ExportProtected(Protector);
        using var doc = JsonDocument.Parse(rewritten);
        Assert.Equal(2, doc.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(["a", "b"], StoredIds(rewritten).OrderBy(x => x).ToList());
    }

    [Fact]
    public void Entries_marked_not_remembered_in_a_stored_file_are_dropped_and_cleaned()
    {
        var leaked = JsonSerializer.Serialize(new
        {
            version = 2,
            entries = new object[]
            {
                new { machineId = "a", userName = "u", secret = SecretOf("pw-a"), remembered = true },
                new { machineId = "b", userName = "u", secret = SecretOf("leaked-b"), remembered = false }
            }
        });

        var vault = new MemoryCredentialVault();
        Assert.True(vault.ImportProtected(leaked, Protector));
        Assert.False(vault.TryGet("b", out _, out _));
        var cleaned = vault.ExportProtected(Protector);
        Assert.Equal(["a"], StoredIds(cleaned));
        Assert.DoesNotContain(SecretOf("leaked-b"), cleaned);
    }

    [Fact]
    public void Saved_file_never_contains_a_plain_password()
    {
        var vault = new MemoryCredentialVault();
        vault.Set("a", "u", "plain-secret", remember: true);
        Assert.DoesNotContain("plain-secret", vault.ExportProtected(Protector));
    }
}
