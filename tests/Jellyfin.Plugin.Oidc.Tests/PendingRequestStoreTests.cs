using System;
using System.Linq;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class PendingRequestStoreTests
{
    private static readonly string[] Groups = { "media-users" };

    private static PendingRequest Add(
        PendingRequestStore store,
        string subject = "sub-alice",
        string username = "alice",
        Guid? suggested = null,
        string? suggestedName = null) =>
        store.AddOrUpdate(
            "https://issuer.example",
            subject,
            username,
            "alice@example.com",
            true,
            Groups,
            suggested,
            suggestedName);

    [Fact]
    public void Stores_a_request()
    {
        var store = new PendingRequestStore();
        var request = Add(store);

        Assert.NotEqual(Guid.Empty, request.Id);
        Assert.Equal("alice", request.Username);
        Assert.Equal("alice@example.com", request.Email);
        Assert.True(request.EmailVerified);
        Assert.Equal(new[] { "media-users" }, request.Groups);
        Assert.Equal(1, store.Count);
        Assert.Same(request, store.Find(request.Id));
    }

    [Fact]
    public void Stamps_the_creation_time()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(3);
        var store = new PendingRequestStore(clock: () => now);

        var request = Add(store);

        Assert.Equal(now, request.CreatedAt);
    }

    [Fact]
    public void Same_identity_refreshes_its_request_instead_of_adding_one()
    {
        var now = DateTimeOffset.UnixEpoch;
        var store = new PendingRequestStore(clock: () => now);
        var first = Add(store, username: "alice");
        now = now.AddMinutes(5);
        var second = Add(store, username: "alice-renamed");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, store.Count);
        Assert.Equal("alice-renamed", store.All().Single().Username);
        Assert.Equal(first.CreatedAt, second.CreatedAt);
    }

    [Fact]
    public void Different_subjects_are_separate_requests()
    {
        var store = new PendingRequestStore();
        Add(store, subject: "one");
        Add(store, subject: "two");

        Assert.Equal(2, store.Count);
    }

    [Fact]
    public void Capacity_drops_the_oldest_request()
    {
        var now = DateTimeOffset.UnixEpoch;
        var store = new PendingRequestStore(capacity: 3, clock: () => now);

        Add(store, subject: "one");
        now = now.AddSeconds(1);
        Add(store, subject: "two");
        now = now.AddSeconds(1);
        Add(store, subject: "three");
        now = now.AddSeconds(1);
        Add(store, subject: "four");

        var subjects = store.All().Select(request => request.Subject).ToArray();
        Assert.Equal(3, store.Count);
        Assert.DoesNotContain("one", subjects);
        Assert.Contains("four", subjects);
    }

    [Fact]
    public void Control_characters_are_stripped_from_stored_strings()
    {
        var store = new PendingRequestStore();
        var request = store.AddOrUpdate(
            "https://issuer.example",
            "subject\nwith-newline",
            "ali\u202Ece\r\nsecond line",
            "alice@example.com\n",
            false,
            new[] { "media\u2028users\r\n" },
            null,
            null);

        Assert.DoesNotContain('\n', request.Subject);
        Assert.DoesNotContain('\r', request.Username);
        Assert.DoesNotContain('\u202E', request.Username);
        Assert.DoesNotContain('\u2028', request.Groups.Single());
        Assert.Equal("alice@example.com", request.Email);
    }

    [Fact]
    public void Groups_are_cleaned_distinct_and_capped()
    {
        var store = new PendingRequestStore();
        var groups = Enumerable.Range(0, 80).Select(index => "group-" + index).ToArray();
        var request = store.AddOrUpdate(
            "https://issuer.example",
            "subject",
            "alice",
            null,
            true,
            groups,
            null,
            null);

        Assert.Equal(50, request.Groups.Count);
        Assert.Equal(request.Groups.Count, request.Groups.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Rejects_an_empty_issuer_or_subject()
    {
        var store = new PendingRequestStore();

        Assert.Throws<ArgumentException>(() => Add(store, subject: " "));
        Assert.Throws<ArgumentException>(() => store.AddOrUpdate(" ", "sub", "alice", null, true, Groups, null, null));
    }

    [Fact]
    public void Removes_a_request()
    {
        var store = new PendingRequestStore();
        var request = Add(store);

        Assert.True(store.TryRemove(request.Id, out var removed));
        Assert.NotNull(removed);
        Assert.Equal(0, store.Count);
        Assert.False(store.TryRemove(request.Id, out _));
    }

    [Fact]
    public void Remembers_the_suggested_user()
    {
        var userId = Guid.NewGuid();
        var store = new PendingRequestStore();
        var request = Add(store, suggested: userId, suggestedName: "alice");

        Assert.Equal(userId, request.SuggestedUserId);
        Assert.Equal("alice", request.SuggestedUsername);
    }

    [Fact]
    public void Lists_newest_first()
    {
        var now = DateTimeOffset.UnixEpoch;
        var store = new PendingRequestStore(clock: () => now);
        Add(store, subject: "one");
        now = now.AddSeconds(1);
        Add(store, subject: "two");

        Assert.Equal("two", store.All().First().Subject);
    }
}
