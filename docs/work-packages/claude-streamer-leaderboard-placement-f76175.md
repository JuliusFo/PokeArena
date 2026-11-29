# Streamer „außer Konkurrenz“ on the leaderboard (2026-11-29, branch claude/streamer-leaderboard-placement-f76175)

- User request: the streamer catches along in every boss fight and so always leads the leaderboard, which takes the
  tension out of it — without throwing the streamer off the list. Four ideas offered (in place „außer Konkurrenz“, an
  own row outside the top 3, a „Zuschauer / Alle“ switch, the streamer as a target to beat); the user picked
  „Variante 1“ (in place) from an inline mockup and said „Ja, umsetzen“.
- Built:
  - Contracts: `LeaderboardEntry.IsStreamer` (left out when false, so older readers and files are unaffected; no
    format version bump). The streamer's `Rank` is 0.
  - Core: single-row table `StreamerChannel` (migration `StreamerChannel`) with the channel's Twitch user id — the
    configuration holds only the login, and the leaderboard is also rendered before Twitch connects (after an update,
    by a picture change, „Alles neu veröffentlichen“). `StreamerChannelWatcher` (hosted service) stores the id in the
    live database whenever `TwitchConnection` reports `Connected` and queues `rangliste.json` in the same transaction
    when the id is new or changed. `SiteGenerator.LeaderboardAsync` keeps the sort, gives the streamer rank 0 and
    counts the viewers' ranks without them; `OverlayAsync` lists the top five viewers without the streamer (the
    overlay's rank column is 1.6 em wide, and it is the streamer's own picture).
  - Web: `Home.razor` shows a „Streamer“ badge (chip colours) plus visually hidden „, außer Konkurrenz“ in place of
    the rank, no trophy, row class `streamer` (4 px bar in `--chip-text` on the left edge), and adds „Der Streamer
    spielt außer Konkurrenz.“ to the note above the table when the file has a streamer row. Sample data: Ben is the
    streamer, between rank 1 and 2.
- Deviation from the mockup: the mockup tinted the whole row. Names in chat colours are darkened to 4.5 : 1 on white
  exactly (`Tint`), so any row tint drops some below AA — the row gets a bar on its left edge instead.
- Tests: `SiteGeneratorTests` (streamer first with rank 0 and viewers 1, 2; a streamer behind viewers keeps the
  position; overlay without the streamer; `isStreamer` only in the streamer's JSON entry), `StreamerChannelWatcherTests`
  (new id stored and queued, same id queues nothing, another id replaces it, one transaction with the outbox, the
  service stores on `Connected` and waits otherwise), `HomeTests` (badge, no trophy, trophies for viewers 1–3,
  hidden text, note only with a streamer row).
- Checked in the preview: sample data light, dark and at 375 px (no horizontal scroll).
- User decision („Nein, so lassen“): the statistics page's rankings (boss participations and others) keep the
  streamer as a normal trainer.
- Code review (2026-11-29): „Alle beheben“; second pass „Beide beheben“.
  - M: the streamer's trainer page said „Platz 0 in der Rangliste“ (`Trainer.razor` reads `LeaderboardEntry.Rank`
    too) — fixed, it says „außer Konkurrenz in der Rangliste“; bUnit test fails without the fix. Spec ¹⁰ names it
    (second pass).
  - L: a failed store of the channel id waited for the next Twitch state change, possibly days — fixed, the watcher
    retries after `RetryDelay` (1 min, `TimeProvider`); test with a failing outbox trigger.
  - L: the overlay in the dry run read the streamer from the sandbox, which never has the row — fixed,
    `SiteGenerator.StreamerIdAsync` on `OpenLive()` in `OverlayServer`, `OverlayAsync` takes the id; integration test
    in `OverlayServerTests` (second pass, fails without the live read).
  - L: the `OpenLive()` users listed in Core `CLAUDE.md`, `GameDatabase.OpenLive` and the review checklist missed the
    watcher — fixed.
  - L: the overlay rule (top five viewers) was written up as settled — marked „Proposal (not confirmed)“ in spec,
    CHANGELOG and roadmap.
  - L: `Queue_and_channel_are_one_transaction` proved only one atomic save — renamed to
    `A_failed_queue_insert_leaves_no_channel_behind`.
  - Dismissed: a tab opened before the site deploy shows the streamer as „0“ until it is reloaded — accepted, the site
    deploys with the tag before the bot updates.
