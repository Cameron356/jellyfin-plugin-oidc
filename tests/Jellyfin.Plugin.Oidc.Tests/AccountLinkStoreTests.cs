using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class AccountLinkStoreTests : IDisposable
{
    private const string Issuer = "https://id.example.com";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "jf-oidc-links-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_directory, "account-links.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private AccountLinkStore Store(string? path = null) => new(path ?? FilePath);

    [Fact]
    public void Link_can_be_found_again()
    {
        var store = Store();
        var userId = Guid.NewGuid();

        Assert.Equal(AccountLinkResult.Linked, store.Link(Issuer, "sub-alice", userId, "alice"));
        Assert.True(store.TryGet(Issuer, "sub-alice", out var link));
        Assert.Equal(userId, link.UserId);
        Assert.Equal("alice", link.Username);
        Assert.Equal(Issuer, link.Issuer);
        Assert.Equal("sub-alice", link.Subject);
    }

    [Fact]
    public void Links_are_persisted_and_reloaded()
    {
        var userId = Guid.NewGuid();
        var store = Store();
        Assert.True(store.Count == 0);
        store.Link(Issuer, "sub-alice", userId, "alice");

        var reloaded = Store();
        Assert.True(reloaded.TryGet(Issuer, "sub-alice", out var link));
        Assert.Equal(userId, link.UserId);
        Assert.Null(reloaded.LastError);
    }

    [Fact]
    public void Writing_leaves_no_temporary_files_behind()
    {
        var store = Store();
        store.Link(Issuer, "sub-alice", Guid.NewGuid(), "alice");
        store.Link(Issuer, "sub-bob", Guid.NewGuid(), "bob");

        var files = Directory.GetFiles(_directory).Select(Path.GetFileName).ToArray();
        Assert.Contains("account-links.json", files);
        Assert.DoesNotContain(files, name => name is not null && name.Contains(".tmp-", StringComparison.Ordinal));
    }

    [Fact]
    public void One_user_has_only_one_identity_per_issuer()
    {
        var store = Store();
        var userId = Guid.NewGuid();
        store.Link(Issuer, "sub-alice", userId, "alice");

        Assert.Equal(AccountLinkResult.UserLinkedToOtherSubject, store.Link(Issuer, "sub-other", userId, "alice"));
        Assert.True(store.TryGet(Issuer, "sub-alice", out _));
        Assert.False(store.TryGet(Issuer, "sub-other", out _));
    }

    [Fact]
    public void One_identity_is_only_bound_to_one_user()
    {
        var store = Store();
        var first = Guid.NewGuid();
        store.Link(Issuer, "sub-alice", first, "alice");

        Assert.Equal(AccountLinkResult.SubjectLinkedToOtherUser, store.Link(Issuer, "sub-alice", Guid.NewGuid(), "bob"));
        Assert.Equal(AccountLinkResult.AlreadyLinked, store.Link(Issuer, "sub-alice", first, "alice"));
    }

    [Fact]
    public void Issuers_are_independent()
    {
        var store = Store();
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();

        store.Link("https://one.example", "sub-alice", alice, "alice");

        // The same user may be linked once per issuer, and the same subject is
        // a different identity under another issuer.
        Assert.Equal(AccountLinkResult.Linked, store.Link("https://two.example", "sub-alice", bob, "bob"));
        Assert.Equal(AccountLinkResult.Linked, store.Link("https://two.example", "sub-bob", alice, "alice"));
    }

    [Fact]
    public void FindForUser_is_per_issuer()
    {
        var store = Store();
        var alice = Guid.NewGuid();
        store.Link(Issuer, "sub-alice", alice, "alice");

        Assert.NotNull(store.FindForUser(Issuer, alice));
        Assert.Null(store.FindForUser("https://other.example", alice));
        Assert.Null(store.FindForUser(Issuer, Guid.NewGuid()));
    }

    [Fact]
    public void Unlink_removes_only_that_link()
    {
        var store = Store();
        var alice = Guid.NewGuid();
        store.Link(Issuer, "sub-alice", alice, "alice");
        store.Link(Issuer, "sub-bob", Guid.NewGuid(), "bob");

        var removed = store.Unlink(Issuer, "sub-alice");

        Assert.NotNull(removed);
        Assert.Equal(alice, removed!.UserId);
        Assert.False(store.TryGet(Issuer, "sub-alice", out _));
        Assert.True(store.TryGet(Issuer, "sub-bob", out _));
        Assert.Null(store.Unlink(Issuer, "sub-alice"));
        Assert.Equal(1, Store().Count);
    }

    [Fact]
    public void Corrupt_file_is_kept_aside_and_reported()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "{ this is not json");

        var store = Store();

        Assert.Equal(0, store.Count);
        Assert.NotNull(store.LastError);
        Assert.True(File.Exists(FilePath + ".bad"));
    }

    [Fact]
    public void Memory_only_store_works_without_a_path()
    {
        var store = new AccountLinkStore();
        var userId = Guid.NewGuid();

        store.Link(Issuer, "sub-alice", userId, "alice");

        Assert.Equal(1, store.Count);
        Assert.True(store.TryGet(Issuer, "sub-alice", out _));
        Assert.Null(store.LastError);
    }

    [Fact]
    public void Links_are_listed_in_a_stable_order()
    {
        var store = Store();
        store.Link("https://b.example", "s1", Guid.NewGuid(), "zoe");
        store.Link("https://a.example", "s2", Guid.NewGuid(), "amy");

        var all = store.All();

        Assert.Equal(2, all.Count);
        Assert.Equal("https://a.example", all[0].Issuer);
        Assert.Equal("https://b.example", all[1].Issuer);
    }
}
