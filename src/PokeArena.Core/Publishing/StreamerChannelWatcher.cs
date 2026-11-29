using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PokeArena.Contracts;
using PokeArena.Core.Chat;
using PokeArena.Core.Data;
using PokeArena.Core.Twitch;

namespace PokeArena.Core.Publishing;

/// <summary>
/// Remembers the channel's Twitch user id in the live database whenever Twitch connects (<see cref="StreamerChannel"/>),
/// so the leaderboard can list the streamer „außer Konkurrenz“ (spec §9) — also when it is rendered before the next
/// connection. A new id (first start, another channel) queues the leaderboard; the same id again changes nothing.
/// The dry run's sandbox is never touched: only the live database is published.
/// </summary>
public sealed class StreamerChannelWatcher(
    GameDatabase database,
    ITwitchConnection twitch,
    IChatTargetSource targets,
    TimeProvider time,
    ILogger<StreamerChannelWatcher> log) : BackgroundService
{
    /// <summary>
    /// Pause before the next try after storing failed (SQLite busy, disk): on a stable connection the next state change
    /// can be days away (review claude/streamer-leaderboard-placement-f76175).
    /// </summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _changed = new(0);
    private string? _remembered;

    /// <summary>Stores <paramref name="broadcasterId"/>; public for tests, the service calls it on every connection.</summary>
    /// <returns>Whether the id was new and the leaderboard was queued.</returns>
    public async Task<bool> RememberAsync(string broadcasterId, CancellationToken ct)
    {
        await using var db = database.OpenLive();

        // One transaction for read, queue and save: the publish worker must not delete a queue row in between
        // (review 1.8.1, A3).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await db.StreamerChannels.FindAsync([StreamerChannel.SingleId], ct);
        if (row?.TwitchUserId == broadcasterId)
        {
            return false;
        }

        if (row is null)
        {
            db.StreamerChannels.Add(new StreamerChannel { TwitchUserId = broadcasterId });
        }
        else
        {
            row.TwitchUserId = broadcasterId;
        }

        await SiteOutbox.EnqueueAsync(db, [SitePaths.Leaderboard], time.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        log.LogInformation("Streamer channel {ChannelId} remembered, leaderboard queued", broadcasterId);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        twitch.StateChanged += OnStateChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (twitch.State.Status == TwitchStatus.Connected
                    && targets.Target is { } target
                    && target.BroadcasterId != _remembered)
                {
                    try
                    {
                        await RememberAsync(target.BroadcasterId, stoppingToken);
                        _remembered = target.BroadcasterId;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        // Tried again after a pause; until then the leaderboard keeps the last known streamer. State
                        // changes meanwhile count up the semaphore and only cost a few cheap loop rounds later.
                        log.LogWarning(ex, "Remembering the streamer channel failed, retrying in {Delay}", RetryDelay);
                        await Task.Delay(RetryDelay, time, stoppingToken);
                        continue;
                    }
                }

                await _changed.WaitAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // App shutting down.
        }
        finally
        {
            twitch.StateChanged -= OnStateChanged;
        }
    }

    private void OnStateChanged() => _changed.Release();

    public override void Dispose()
    {
        _changed.Dispose();
        base.Dispose();
    }
}
