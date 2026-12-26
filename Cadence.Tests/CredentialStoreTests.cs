using System.Text;
using Cadence.Platform;
using Xunit;

namespace Cadence.Tests;

/// <summary>
/// F-063's rule, as a test: a credential is set, read and deleted, and it is nowhere in anything this app writes. The backend is a dictionary in
/// these tests, because the rule is about what the app does with the secret, not about whether Windows can keep one - and the Windows backend is
/// exercised by the shell on a real machine.
/// </summary>
public sealed class CredentialStoreTests
{
    private sealed class FakeBackend : ICredentialBackend
    {
        public readonly Dictionary<string, string> Secrets = new(StringComparer.Ordinal);
        public bool Write(string target, string account, string secret) { Secrets[target] = secret; return true; }
        public string? Read(string target) => Secrets.TryGetValue(target, out var value) ? value : null;
        public bool Delete(string target) => Secrets.Remove(target);
    }

    [Fact]
    public void ACredentialIsSetReadAndForgotten()
    {
        var backend = new FakeBackend();
        var store = new CredentialStore(backend);

        Assert.True(store.Save("github", "lakshan", "ghp_secret_value"));
        Assert.Equal("ghp_secret_value", store.Load("github"));
        Assert.True(store.Forget("github"));
        Assert.Null(store.Load("github"));
    }

    [Fact]
    public void TheTargetIsNamespacedSoTheWindowsStoreShowsWhatBelongsToTheApp()
    {
        Assert.Equal("Cadence:github", CredentialStore.Target("github"));
        Assert.Equal("Cadence:github", CredentialStore.Target("  github  "));
        Assert.Throws<ArgumentException>(() => CredentialStore.Target("   "));
    }

    [Fact]
    public void AnEmptySecretIsRefusedRatherThanStored()
    {
        var store = new CredentialStore(new FakeBackend());
        Assert.Throws<ArgumentException>(() => store.Save("github", "lakshan", ""));
    }

    [Fact]
    public void TheSecretIsInNoFileTheAppWrites()
    {
        const string secret = "ghp_this_must_not_appear_in_any_file";
        using var home = new TestHome();
        home.Folders.Ensure();

        var store = new CredentialStore(new FakeBackend());
        Assert.True(store.Save("github", "lakshan", secret));

        // Everything the app has written under its own folder, read back as bytes: the config, the store, the log, the backups.
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(home.Folders.Root, "*", SearchOption.AllDirectories))
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); } catch (IOException) { continue; }
            if (Encoding.UTF8.GetString(bytes).Contains(secret, StringComparison.Ordinal)) offenders.Add(file);
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void AMissingCredentialIsAnAnswerRatherThanAnError()
    {
        var store = new CredentialStore(new FakeBackend());
        Assert.Null(store.Load("nothing-saved"));
        Assert.False(store.Forget("nothing-saved"));
    }
}
