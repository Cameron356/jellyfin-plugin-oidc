using System;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class LoginStateStoreTests
{
    private static LoginStateEntry Entry(DateTimeOffset expires) => new()
    {
        State = new AuthorizeState { State = "state", CodeVerifier = "verifier", StartUrl = "https://example/authorize" },
        Nonce = "nonce",
        ReturnUrl = "/web/index.html",
        ExpiresAt = expires,
    };

    [Fact]
    public void Handle_can_only_be_taken_once()
    {
        var store = new LoginStateStore();
        var handle = store.Add(Entry(DateTimeOffset.UtcNow.AddMinutes(5)));

        Assert.True(store.TryTake(handle, out var first));
        Assert.Equal("state", first.State.State);
        Assert.False(store.TryTake(handle, out _));
    }

    [Fact]
    public void Expired_entries_are_not_returned()
    {
        var now = DateTimeOffset.UtcNow;
        var store = new LoginStateStore(TimeSpan.FromMinutes(1), () => now);
        var handle = store.Add(Entry(now.AddMinutes(2)));

        Assert.True(store.TryGet(handle, out _));
        now = now.AddMinutes(3);
        Assert.False(store.TryGet(handle, out _));
    }

    [Fact]
    public void Unknown_handle_is_not_returned()
    {
        var store = new LoginStateStore();

        Assert.False(store.TryGet("nope", out _));
        Assert.False(store.TryTake(null, out _));
    }

    [Fact]
    public void Callback_query_can_be_attached()
    {
        var store = new LoginStateStore();
        var handle = store.Add(Entry(DateTimeOffset.UtcNow.AddMinutes(5)));

        Assert.True(store.TryGet(handle!, out var entry));
        entry.CallbackQuery = "code=abc&state=state";

        Assert.True(store.TryTake(handle, out var taken));
        Assert.Equal("code=abc&state=state", taken.CallbackQuery);
    }

    [Fact]
    public void Refuses_new_flows_when_the_store_is_full()
    {
        var store = new LoginStateStore(maxEntries: 2);

        Assert.NotNull(store.Add(Entry(DateTimeOffset.UtcNow.AddMinutes(5))));
        Assert.NotNull(store.Add(Entry(DateTimeOffset.UtcNow.AddMinutes(5))));
        Assert.Null(store.Add(Entry(DateTimeOffset.UtcNow.AddMinutes(5))));
        Assert.Equal(2, store.Count);
        Assert.Equal(2, store.MaxEntries);
    }

    [Fact]
    public void Expired_flows_free_room_again()
    {
        var now = DateTimeOffset.UtcNow;
        var store = new LoginStateStore(TimeSpan.FromMinutes(1), () => now, maxEntries: 1);
        Assert.NotNull(store.Add(Entry(now.AddMinutes(1))));
        Assert.Null(store.Add(Entry(now.AddMinutes(1))));

        now = now.AddMinutes(2);
        Assert.NotNull(store.Add(Entry(now.AddMinutes(1))));
    }
}
