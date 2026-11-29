using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PokeArena.Contracts;
using PokeArena.Core.Chat;
using PokeArena.Core.Data;
using PokeArena.Core.Publishing;
using PokeArena.Core.Tests.Fakes;
using PokeArena.Core.Twitch;

namespace PokeArena.Core.Tests.Publishing;

public class StreamerChannelWatcherTests : IDisposable
{
    private readonly GameFixture _game = new();
    private readonly FakeTwitch _twitch = new();
    private readonly StreamerChannelWatcher _watcher;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public StreamerChannelWatcherTests()
    {
        _watcher = new StreamerChannelWatcher(_game.Database, _twitch, _twitch, _game.Time, NullLogger<StreamerChannelWatcher>.Instance);
    }

    [Fact]
    public async Task A_new_channel_is_stored_and_queues_the_leaderboard()
    {
        Assert.True(await _watcher.RememberAsync("100", _ct));

        Assert.Equal("100", await StoredAsync());
        Assert.Equal([SitePaths.Leaderboard], await QueuedAsync());
    }

    [Fact]
    public async Task The_same_channel_again_queues_nothing()
    {
        await _watcher.RememberAsync("100", _ct);
        await ClearQueueAsync();

        Assert.False(await _watcher.RememberAsync("100", _ct));

        Assert.Empty(await QueuedAsync());
    }

    [Fact]
    public async Task Another_channel_replaces_the_stored_one()
    {
        await _watcher.RememberAsync("100", _ct);
        await ClearQueueAsync();

        Assert.True(await _watcher.RememberAsync("200", _ct));

        Assert.Equal("200", await StoredAsync());
        Assert.Equal([SitePaths.Leaderboard], await QueuedAsync());
    }

    [Fact]
    public async Task A_failed_queue_insert_leaves_no_channel_behind()
    {
        _game.FailOutboxInserts();

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => _watcher.RememberAsync("100", _ct));

        Assert.Null(await StoredAsync());
    }

    [Fact]
    public async Task The_service_stores_the_channel_once_Twitch_connects()
    {
        await _watcher.StartAsync(_ct);
        try
        {
            _twitch.ConnectTo("100");

            await Eventually.TrueAsync(() => StoredAsync().GetAwaiter().GetResult() == "100");
        }
        finally
        {
            await _watcher.StopAsync(_ct);
        }
    }

    [Fact]
    public async Task The_service_tries_again_after_a_failed_store_without_a_new_connection()
    {
        _game.FailOutboxInserts();
        await _watcher.StartAsync(_ct);
        try
        {
            _twitch.ConnectTo("100");
            await Eventually.TrueAsync(() => _game.Time.ActiveTimers > 0, "the retry pause is armed");
            await using (var db = _game.OpenLive())
            {
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER test_fail_outbox;", _ct);
            }

            _game.Time.Advance(StreamerChannelWatcher.RetryDelay);

            await Eventually.TrueAsync(() => StoredAsync().GetAwaiter().GetResult() == "100");
        }
        finally
        {
            await _watcher.StopAsync(_ct);
        }
    }

    [Fact]
    public async Task The_service_waits_while_Twitch_is_not_connected()
    {
        await _watcher.StartAsync(_ct);
        try
        {
            _twitch.Raise();
            await Task.Delay(50, _ct);

            Assert.Null(await StoredAsync());
        }
        finally
        {
            await _watcher.StopAsync(_ct);
        }
    }

    private async Task<string?> StoredAsync()
    {
        await using var db = _game.OpenLive();
        return await db.StreamerChannels.Select(c => c.TwitchUserId).FirstOrDefaultAsync(_ct);
    }

    private async Task<List<string>> QueuedAsync()
    {
        await using var db = _game.OpenLive();
        return await db.PublishQueue.Select(i => i.Path).ToListAsync(_ct);
    }

    private async Task ClearQueueAsync()
    {
        await using var db = _game.OpenLive();
        await db.PublishQueue.ExecuteDeleteAsync(_ct);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _game.Dispose();
    }

    private sealed class FakeTwitch : ITwitchConnection, IChatTargetSource
    {
        public TwitchConnectionState State { get; private set; } = new(TwitchStatus.Disconnected);

        public ChatTarget? Target { get; private set; }

        public string Channel => "shiyofurball";

        public event Action? StateChanged;

        public void ConnectTo(string broadcasterId)
        {
            Target = new ChatTarget(broadcasterId, "shiyofurball", "999", "bot");
            State = new TwitchConnectionState(TwitchStatus.Connected);
            Raise();
        }

        public void Raise() => StateChanged?.Invoke();

        public Task BeginLoginAsync() => Task.CompletedTask;

        public void CancelLogin()
        {
        }

        public void Connect()
        {
        }

        public Task DisconnectAsync() => Task.CompletedTask;

        public Task SignOutAsync() => Task.CompletedTask;
    }
}
