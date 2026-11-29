using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PokeArena.Contracts;
using PokeArena.Core.Data;
using PokeArena.Core.Game;
using PokeArena.Core.Game.Battles;
using PokeArena.Core.Publishing;
using PokeArena.Core.Tests.Fakes;

namespace PokeArena.Core.Tests.Publishing;

public class SiteGeneratorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 18, 0, 0, TimeSpan.Zero);

    private readonly GameFixture _game = new();
    private readonly SiteGenerator _generator = new(GameFixture.Species, GameFixture.Npcs);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_leaderboard_ranks_distinct_species_then_all_specimens()
    {
        await AddTrainerAsync("1", "Few", (1, 0), (2, 0));
        await AddTrainerAsync("2", "Many", (1, 0), (2, 0), (3, 0));
        await AddTrainerAsync("3", "Duplicates", (1, 0), (2, 0), (2, 0));

        var leaderboard = await LeaderboardAsync();

        Assert.Equal(
            [new LeaderboardEntry(1, "2", "Many", 3, 3), new LeaderboardEntry(2, "3", "Duplicates", 2, 3), new LeaderboardEntry(3, "1", "Few", 2, 2)],
            leaderboard.Entries);
        Assert.Equal(3, leaderboard.PlayerCount);
    }

    [Fact]
    public async Task The_streamer_keeps_their_position_without_a_rank_and_the_viewers_rank_without_them()
    {
        await AddTrainerAsync("1", "Viewer", (1, 0), (2, 0));
        await AddTrainerAsync("2", "Streamer", (1, 0), (2, 0), (3, 0));
        await AddTrainerAsync("3", "Other", (1, 0));
        await RememberStreamerAsync("2");

        var leaderboard = await LeaderboardAsync();

        Assert.Equal(
            [
                new LeaderboardEntry(0, "2", "Streamer", 3, 3, IsStreamer: true),
                new LeaderboardEntry(1, "1", "Viewer", 2, 2),
                new LeaderboardEntry(2, "3", "Other", 1, 1),
            ],
            leaderboard.Entries);
        Assert.Equal(3, leaderboard.PlayerCount);
    }

    [Fact]
    public async Task A_streamer_behind_viewers_keeps_their_position_too()
    {
        await AddTrainerAsync("1", "Viewer", (1, 0), (2, 0));
        await AddTrainerAsync("2", "Streamer", (1, 0));
        await AddTrainerAsync("3", "Last", (1, 1));
        await RememberStreamerAsync("2");

        var leaderboard = await LeaderboardAsync();

        Assert.Equal([1, 0, 2], leaderboard.Entries.Select(e => e.Rank));
        Assert.Equal(["1", "2", "3"], leaderboard.Entries.Select(e => e.TrainerId));
    }

    [Fact]
    public async Task The_overlay_shows_the_top_viewers_without_the_streamer()
    {
        for (var i = 1; i <= SiteGenerator.OverlayTopSize + 1; i++)
        {
            await AddTrainerAsync(i.ToString(), "T" + i, [.. Enumerable.Range(1, 10 - i).Select(s => (s, 0))]);
        }

        // No row in this database, as in the dry run's sandbox: the id comes from the live database by parameter.
        await using var db = _game.OpenLive();
        var overlay = await _generator.OverlayAsync(db, "1", Start, _ct);

        Assert.Equal(["2", "3", "4", "5", "6"], overlay.Top.Select(e => e.TrainerId));
        Assert.Equal([1, 2, 3, 4, 5], overlay.Top.Select(e => e.Rank));
    }

    [Fact]
    public async Task The_streamer_id_is_read_from_the_stored_channel()
    {
        await using (var empty = _game.OpenLive())
        {
            Assert.Null(await SiteGenerator.StreamerIdAsync(empty, _ct));
        }

        await RememberStreamerAsync("7");

        await using var db = _game.OpenLive();
        Assert.Equal("7", await SiteGenerator.StreamerIdAsync(db, _ct));
    }

    [Fact]
    public async Task The_streamer_flag_is_left_out_of_viewers_entries_in_the_file()
    {
        await AddTrainerAsync("1", "Viewer", (1, 0));
        await AddTrainerAsync("2", "Streamer", (1, 0), (2, 0));
        await RememberStreamerAsync("2");

        await using var db = _game.OpenLive();
        var file = await _generator.RenderAsync(db, SitePaths.Leaderboard, Start, _ct);
        var entries = JsonDocument.Parse(file!.Content).RootElement.GetProperty("entries");

        Assert.True(entries[0].GetProperty("isStreamer").GetBoolean());
        Assert.False(entries[1].TryGetProperty("isStreamer", out _));
    }

    [Fact]
    public async Task Leaderboard_and_trainer_page_carry_chat_colour_and_profile_picture()
    {
        await AddTrainerAsync("1", "Ash", (1, 0));
        await AddTrainerAsync("2", "Misty", (1, 0), (2, 0));
        await using (var db = _game.OpenLive())
        {
            (await db.Trainers.FindAsync(["1"], _ct))!.ChatColor = "#1E90FF";
            db.ProfileImages.Add(new TrainerProfileImage
            {
                TrainerId = "1", Content = [1], ContentType = SitePaths.Jpeg, SourceUrl = "https://static-cdn.jtvnw.net/a.jpeg", CheckedAt = Start,
            });
            await db.SaveChangesAsync(_ct);
        }

        var leaderboard = await LeaderboardAsync();

        Assert.Equal(
            [new LeaderboardEntry(1, "2", "Misty", 2, 2), new LeaderboardEntry(2, "1", "Ash", 1, 1, "#1E90FF", "profilbild/1.jpg")],
            leaderboard.Entries);
        var ash = await TrainerPageAsync("1");
        Assert.Equal(("#1E90FF", "profilbild/1.jpg"), (ash.Color, ash.ProfileImage));
        var misty = await TrainerPageAsync("2");
        Assert.Equal((null, null), (misty.Color, misty.ProfileImage));
    }

    [Fact]
    public async Task A_picture_in_an_unknown_format_counts_as_none_instead_of_breaking_the_leaderboard()
    {
        await AddTrainerAsync("1", "Ash", (1, 0));
        await using (var db = _game.OpenLive())
        {
            db.ProfileImages.Add(new TrainerProfileImage
            {
                TrainerId = "1", Content = [1], ContentType = "image/gif", SourceUrl = "https://static-cdn.jtvnw.net/a.gif", CheckedAt = Start,
            });
            await db.SaveChangesAsync(_ct);
        }

        Assert.Null((await LeaderboardAsync()).Entries.Single().ProfileImage);
        Assert.Null((await TrainerPageAsync("1")).ProfileImage);
    }

    [Fact]
    public async Task The_leaderboard_file_leaves_out_unknown_colours_and_pictures()
    {
        await AddTrainerAsync("1", "Ash", (1, 0));

        await using var db = _game.OpenLive();
        var file = await _generator.RenderAsync(db, SitePaths.Leaderboard, Start, _ct);

        // A few hundred rows: nulls would only add bytes.
        var json = System.Text.Encoding.UTF8.GetString(file!.Content);
        Assert.DoesNotContain("color", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("profileImage", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_overlay_shows_the_top_five_of_the_leaderboard()
    {
        for (var i = 1; i <= 7; i++)
        {
            // Trainer i owns i distinct species, so the order is 7, 6, 5 …
            await AddTrainerAsync(i.ToString(System.Globalization.CultureInfo.InvariantCulture), $"T{i}", [.. Enumerable.Range(1, i).Select(s => (s, 0))]);
        }

        await using var db = _game.OpenLive();
        var overlay = await _generator.OverlayAsync(db, null, Start, _ct);

        Assert.Equal(["T7", "T6", "T5", "T4", "T3"], overlay.Top.Select(e => e.DisplayName));
        Assert.Null(overlay.LatestBattle);
    }

    [Fact]
    public async Task Ties_go_to_whoever_completed_their_current_species_first()
    {
        // Early had species 3 first, but lost it and won it back at minute 30: their set is complete since then.
        await AddTrainerAsync("1", "Early", (1, 0), (2, 1), (3, 30));
        await AddTrainerAsync("2", "Steady", (1, 0), (2, 5), (3, 10));

        var leaderboard = await LeaderboardAsync();

        Assert.Equal(["Steady", "Early"], leaderboard.Entries.Select(e => e.DisplayName));
    }

    [Fact]
    public async Task A_duplicate_bought_later_does_not_move_the_attainment()
    {
        await AddTrainerAsync("1", "A", (1, 0), (2, 20), (2, 40));
        await AddTrainerAsync("2", "B", (1, 0), (2, 30), (1, 35));

        var leaderboard = await LeaderboardAsync();

        Assert.Equal(["A", "B"], leaderboard.Entries.Select(e => e.DisplayName));
    }

    [Fact]
    public async Task A_team_fight_page_shows_hp_left_fainted_and_not_sent_in()
    {
        // Ash's Pikachu beats Misty's only Karpador after one hit taken; Ash's Raupy never enters.
        var log = new BattleLog(
            [new LogFighter(0, 25, 70, "1", "Ash"), new LogFighter(0, 10, 90, "1", "Ash"), new LogFighter(1, 129, 40, "2", "Misty")],
            [
                new BattleEvent(BattleEventKind.SentOut, 1, Fighter: 0),
                new BattleEvent(BattleEventKind.SentOut, 1, Fighter: 2),
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 2, FighterHp: 40, Target: 0, TargetHp: 52, Damage: 18),
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 0, FighterHp: 52, Target: 2, TargetHp: 0, Damage: 45),
                new BattleEvent(BattleEventKind.Fainted, 1, Fighter: 2),
            ]);

        var page = await BattlePageAsync(new Battle { Kind = BattleKind.Pvp, FoughtAt = Start, Outcome = BattleOutcome.ChallengerWon, LogJson = log.ToJson() });

        Assert.Equal(
            [("Pikachu", (int?)52, (bool?)true), ("Raupy", 90, false), ("Karpador", 0, true)],
            page.Sides.SelectMany(s => s.Fighters).Select(f => (f.Species.Name, f.HpLeft, f.Used)));
        Assert.Equal([new LogPart("Misty", 1, 0, IsOwner: true), new LogPart(" schickt Karpador in den Kampf.")], page.Log![2].Parts);
    }

    [Fact]
    public async Task In_a_boss_fight_everyone_takes_part_from_the_start()
    {
        var log = new BattleLog(
            [new LogFighter(0, 25, 70, "1", "Ash"), new LogFighter(0, 10, 90, "2", "Misty"), new LogFighter(1, 59, 400, null, "Boss")],
            [
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 0, FighterHp: 70, Target: 2, TargetHp: 380, Damage: 20),
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 2, FighterHp: 380, Target: 0, TargetHp: 0, Damage: 90),
                new BattleEvent(BattleEventKind.Fainted, 1, Fighter: 0),
            ]);

        var page = await BattlePageAsync(new Battle
        {
            Kind = BattleKind.Boss, FoughtAt = Start, BossSpeciesId = 59, Outcome = BattleOutcome.BossEscaped, LogJson = log.ToJson(),
        });

        Assert.Equal(
            [("Pikachu", (int?)0, (bool?)true), ("Raupy", 90, true), ("Arkani", 380, true)],
            page.Sides.SelectMany(s => s.Fighters).Select(f => (f.Species.Name, f.HpLeft, f.Used)));
        // The boss's 90 on Pikachu's 70 HP counts as 70 (feat/damage-meter).
        Assert.Equal([20, 0, 70], page.Sides.SelectMany(s => s.Fighters).Select(f => f.Damage));
    }

    [Fact]
    public async Task A_fight_page_names_each_fighter_in_the_log_and_carries_the_chat_colours()
    {
        await AddTrainerAsync("1", "Ash");
        await AddTrainerAsync("2", "Misty");
        await using (var db = _game.OpenLive())
        {
            (await db.Trainers.FindAsync(["2"], _ct))!.ChatColor = "#1E90FF";
            await db.SaveChangesAsync(_ct);
        }

        // Fighters out of side order: the boss is log index 1, but the second side on the page.
        var log = new BattleLog(
            [new LogFighter(0, 25, 70, "1", "Ash"), new LogFighter(1, 59, 400, null, "Boss"), new LogFighter(0, 10, 90, "2", "Misty")],
            [
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 2, FighterHp: 90, Target: 1, TargetHp: 380, Damage: 20),
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 1, FighterHp: 380, Target: 0, TargetHp: 0, Damage: 90),
                new BattleEvent(BattleEventKind.Fainted, 1, Fighter: 0),
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 1, FighterHp: 380, Target: 2, TargetHp: 50, Damage: 40),
            ]);

        var page = await BattlePageAsync(new Battle
        {
            Kind = BattleKind.Boss, FoughtAt = Start, BossSpeciesId = 59, Outcome = BattleOutcome.BossEscaped, LogJson = log.ToJson(),
        });

        Assert.Equal([null, "#1E90FF", null], page.Sides.SelectMany(s => s.Fighters).Select(f => f.Color));
        Assert.NotNull(page.Log);
        Assert.Equal(page.Lines, page.Log.Select(l => string.Concat(l.Parts.Select(p => p.Text))));
        Assert.Equal([true, false, false, false, false], page.Log.Select(l => l.IsRound));
        Assert.Equal(
            [
                new LogPart("Raupy", 0, 1, IsSpecies: true), new LogPart(" (", 0, 1), new LogPart("Misty", 0, 1, IsOwner: true), new LogPart(", HP ", 0, 1), new LogPart("90", 0, 1, IsHp: true), new LogPart(")", 0, 1),
                new LogPart(" hat ", TextWithBar: " trifft "),
                new LogPart("Arkani", 1, 0, IsSpecies: true), new LogPart(" (", 1, 0), new LogPart("Boss", 1, 0, IsOwner: true),
                new LogPart(", HP 400 → 380", 1, 0, IsTargetHp: true), new LogPart(")", 1, 0), new LogPart(" 20 Schaden zugefügt.", TextWithBar: ".", IsDamage: true),
            ],
            page.Log[1].Parts);
        // Hits name their target by its place on the page: the boss (log index 1) is side 1, Pikachu side 0 fighter 0,
        // Misty's Raupy (log index 2) side 0 fighter 1 – a fixed fighter index would draw it against Pikachu (review
        // 1.8.1, C6).
        Assert.Equal([null, new LogHit(1, 0, 400, 380, 20), new LogHit(0, 0, 70, 0, 90), null, new LogHit(0, 1, 90, 50, 40)], page.Log.Select(l => l.Hit));
        Assert.Equal(
            [new LogPart("Pikachu", 0, 0, IsSpecies: true), new LogPart(" (", 0, 0), new LogPart("Ash", 0, 0, IsOwner: true), new LogPart(")", 0, 0), new LogPart(" wurde besiegt.")],
            page.Log[3].Parts);
    }

    [Fact]
    public async Task Log_parts_leave_their_defaults_out_but_meaningful_zeros_stay()
    {
        var log = new BattleLog(
            [new LogFighter(0, 25, 70, "1", "Ash"), new LogFighter(1, 59, 400, null, "Boss")],
            [
                new BattleEvent(BattleEventKind.Attack, 1, Fighter: 1, FighterHp: 400, Target: 0, TargetHp: 0, Damage: 90),
                new BattleEvent(BattleEventKind.Fainted, 1, Fighter: 0),
            ]);
        await using var db = _game.OpenLive();
        var battle = new Battle { Kind = BattleKind.Boss, FoughtAt = Start, BossSpeciesId = 59, Outcome = BattleOutcome.BossEscaped, LogJson = log.ToJson() };
        db.Battles.Add(battle);
        await db.SaveChangesAsync(_ct);

        var json = System.Text.Encoding.UTF8.GetString((await _generator.RenderAsync(db, SitePaths.Battle(battle.Id), Start, _ct))!.Content);

        Assert.Contains("""{"text":" hat ","textWithBar":" trifft "}""", json);
        Assert.Contains("""gt.","textWithBar":".","isDamage":true}""", json);
        Assert.Contains("""{"text":"400","side":1,"fighter":0,"isHp":true}""", json);
        Assert.DoesNotContain("\"isHp\":false", json);
        Assert.DoesNotContain("\"isDamage\":false", json);
        Assert.DoesNotContain("\"textWithBar\":null", json);
        Assert.Contains("""{"text":"Pikachu","side":0,"fighter":0,"isSpecies":true}""", json);
        Assert.Contains("""{"text":" (","side":0,"fighter":0}""", json);
        Assert.Contains("""{"text":"Ash","side":0,"fighter":0,"isOwner":true}""", json);
        Assert.DoesNotContain("\"isRound\":false", json);
        Assert.DoesNotContain("\"isTargetHp\":false", json);
        Assert.DoesNotContain("\"hit\":null", json);
        Assert.Contains("""0","side":0,"fighter":0,"isTargetHp":true}""", json);
        Assert.Contains("\"hit\":{\"side\":0,\"fighter\":0,\"before\":70,\"after\":0,\"damage\":90}", json);
        Assert.Contains("\"hpLeft\":0", json);
        Assert.Contains("\"won\":false", json);
    }

    [Fact]
    public async Task The_trainer_page_lists_species_seen_with_their_first_and_latest_fight()
    {
        await AddTrainerAsync("1", "Ash", (25, 0));
        await AddTrainerAsync("2", "Misty", (7, 0));
        var log = new BattleLog(
            [new LogFighter(0, 25, 70, "1", "Ash"), new LogFighter(1, 7, 44, "2", "Misty"), new LogFighter(1, 129, 40, "2", "Misty")],
            []);
        var later = new BattleLog([new LogFighter(0, 25, 70, "1", "Ash"), new LogFighter(1, 59, 400, null, "Boss")], []);
        long first, second;
        await using (var db = _game.OpenLive())
        {
            first = await SightedFightAsync(db, Start, log, "1", "2");

            // A second fight with Pikachu adds no row twice (a trainer named twice neither), it only becomes the latest.
            second = await SightedFightAsync(db, Start.AddHours(1), later, "1", "1");
            Assert.Equal(7, await db.SeenSpecies.CountAsync(_ct));
        }

        var ash = await TrainerPageAsync("1");
        Assert.Equal([7, 59, 129], ash.Seen);
        Assert.Equal(
            [
                new SightingInfo(7, Start, first, Start, first),
                new SightingInfo(25, Start, first, Start.AddHours(1), second),
                new SightingInfo(59, Start.AddHours(1), second, Start.AddHours(1), second),
                new SightingInfo(129, Start, first, Start, first),
            ],
            ash.Sightings);
        Assert.Equal([25, 129], (await TrainerPageAsync("2")).Seen);
    }

    [Fact]
    public async Task Sightings_need_the_saved_battle()
    {
        await using var db = _game.OpenLive();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Sightings.RecordAsync(db, ["1"], new Battle { LogJson = "{}" }, new BattleLog([], []), _ct));
    }

    [Fact]
    public async Task The_pokedex_tells_how_the_trainer_got_each_specimen()
    {
        await AddTrainerAsync("1", "Ash");
        await AddTrainerAsync("2", "Misty");
        await AddTrainerAsync("3", "Rocko");
        Specimen Own(int species, SpecimenOrigin origin, int caughtHour, int acquiredHour, bool starter = false) => new()
        {
            TrainerId = "1", SpeciesId = species, Origin = origin, IsStarter = starter,
            CaughtAt = Start.AddHours(caughtHour), AcquiredAt = Start.AddHours(acquiredHour),
        };

        var starter = Own(25, SpecimenOrigin.Starter, 0, 0, starter: true);
        var caught = Own(59, SpecimenOrigin.Boss, 1, 1);
        var reward = Own(129, SpecimenOrigin.Npc, 2, 2);
        var wonTwice = Own(25, SpecimenOrigin.Boss, 0, 3); // Misty's catch: won from Rocko, lost to Misty, won back
        var fromDeleted = Own(4, SpecimenOrigin.Boss, 0, 4);
        var simulated = Own(10, SpecimenOrigin.Boss, 5, 5); // a dry-run trainer's specimen: no fight behind it
        long bossFight, npcFight, wonBack, deletedFight;
        await using (var db = _game.OpenLive())
        {
            db.Specimens.AddRange(starter, caught, reward, wonTwice, fromDeleted, simulated);
            await db.SaveChangesAsync(_ct);

            var ash = new LogFighter(0, 25, 70, "1", "Ash");
            Battle Fight(
                BattleKind kind, double hour, int? boss, string? npc, Specimen? loot, (string Trainer, bool Won)[] participants,
                BattleLog? log = null, BattleOutcome outcome = BattleOutcome.ChallengerWon) => new()
            {
                Kind = kind, FoughtAt = Start.AddHours(hour), BossSpeciesId = boss, NpcId = npc, LootSpecimenId = loot?.Id,
                Outcome = outcome,
                LogJson = (log ?? new BattleLog([ash, new LogFighter(1, 7, 44, null, "Gegner")], [])).ToJson(),
                Participants = [.. participants.Select(p => new BattleParticipant { TrainerId = p.Trainer, Won = p.Won })],
            };
            Battle[] battles =
            [
                // Arkani escaped an hour earlier: not the catch.
                Fight(BattleKind.Boss, 0.5, 59, null, null, [("1", false)]),
                Fight(BattleKind.Boss, 1, 59, null, null, [("1", true)]),
                Fight(BattleKind.Npc, 2, null, "eich", reward, [("1", true)]),
                Fight(BattleKind.Pvp, 2.5, null, null, wonTwice, [("1", true), ("3", false)], new BattleLog([ash, new LogFighter(1, 7, 44, "3", "Rocko")], [])),
                // Misty challenged Ash and lost: the loser is side 0 here.
                Fight(
                    BattleKind.Pvp, 3, null, null, wonTwice, [("1", true), ("2", false)],
                    new BattleLog([new LogFighter(0, 7, 44, "2", "Misty"), ash with { Side = 1 }], []), BattleOutcome.OpponentWon),
                // The loser was deleted: participant row gone, log anonymised.
                Fight(
                    BattleKind.Pvp, 4, null, null, fromDeleted, [("1", true)],
                    new BattleLog([ash, new LogFighter(1, 7, 44, null, BattleLog.DeletedOwner)], [])),
            ];
            db.Battles.AddRange(battles);

            // Misty renamed after the fight: the page keeps the name of the fight, like the fight page (review).
            (await db.Trainers.FindAsync(["2"], _ct))!.DisplayName = "Misty2";
            await db.SaveChangesAsync(_ct);
            (bossFight, npcFight, wonBack, deletedFight) = (battles[1].Id, battles[2].Id, battles[4].Id, battles[5].Id);
        }

        var page = await TrainerPageAsync("1");

        Assert.Equal(
            [
                (4, new SpecimenInfo(SpecimenSource.Pvp, Start.AddHours(4), deletedFight, BattleLog.DeletedOwner)),
                (10, new SpecimenInfo(SpecimenSource.Boss, Start.AddHours(5))),
                (25, new SpecimenInfo(SpecimenSource.Starter, Start)),
                (25, new SpecimenInfo(SpecimenSource.Pvp, Start.AddHours(3), wonBack, "Misty", "2")),
                (59, new SpecimenInfo(SpecimenSource.Boss, Start.AddHours(1), bossFight)),
                (129, new SpecimenInfo(SpecimenSource.Npc, Start.AddHours(2), npcFight, "Eich")),
            ],
            page.Pokedex.SelectMany(e => e.Specimens!.Select(s => (e.Species.Id, s))));
    }

    private async Task<long> SightedFightAsync(PokeArenaDb db, DateTimeOffset at, BattleLog log, params string[] trainers)
    {
        var battle = new Battle
        {
            Kind = BattleKind.Boss, FoughtAt = at, Outcome = BattleOutcome.BossEscaped, LogJson = log.ToJson(),
            Participants = [.. trainers.Distinct().Select(t => new BattleParticipant { TrainerId = t })],
        };
        db.Battles.Add(battle);
        await db.SaveChangesAsync(_ct);
        await Sightings.RecordAsync(db, trainers, battle, log, _ct);
        await db.SaveChangesAsync(_ct);
        return battle.Id;
    }

    [Fact]
    public async Task The_species_file_holds_every_species_with_its_base_values_and_is_cached_a_day()
    {
        await using var db = _game.OpenLive();
        var file = await _generator.RenderAsync(db, SitePaths.Species, Start, _ct);

        Assert.Equal(SiteGenerator.BattleCache, file!.CacheControl);
        var list = JsonSerializer.Deserialize(file.Content, SiteJson.Default.SpeciesList)!;
        Assert.Equal(Enumerable.Range(1, 151), list.Species.Select(s => s.Id));
        var bisasam = GameFixture.Species.Get(1);
        var data = list.Species[0];
        Assert.Equal(
            (bisasam.Name, bisasam.Hp, bisasam.Atk, bisasam.Def, bisasam.Spez),
            (data.Name, data.Hp, data.Atk, data.Def, data.Spez));
        Assert.Equal(bisasam.Types, data.Types);
    }

    [Fact]
    public async Task Unknown_paths_are_rejected() =>
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await using var db = _game.OpenLive();
            await _generator.RenderAsync(db, "anderes.json", Start, _ct);
        });

    [Fact]
    public void Site_paths_round_trip()
    {
        Assert.Equal("trainer/123.json", SitePaths.Trainer("123"));
        Assert.Equal("123", SitePaths.TrainerIdOf("trainer/123.json"));
        Assert.Equal(42, SitePaths.BattleIdOf(SitePaths.Battle(42)));
        Assert.Null(SitePaths.BattleIdOf("kampf/x.json"));
        Assert.Null(SitePaths.TrainerIdOf(SitePaths.Leaderboard));
    }

    private async Task<BattlePage> BattlePageAsync(Battle battle)
    {
        await using var db = _game.OpenLive();
        db.Battles.Add(battle);
        await db.SaveChangesAsync(_ct);
        var file = await _generator.RenderAsync(db, SitePaths.Battle(battle.Id), Start, _ct);
        return JsonSerializer.Deserialize(file!.Content, SiteJson.Default.BattlePage)!;
    }

    private async Task<TrainerPage> TrainerPageAsync(string trainerId)
    {
        await using var db = _game.OpenLive();
        var file = await _generator.RenderAsync(db, SitePaths.Trainer(trainerId), Start, _ct);
        return JsonSerializer.Deserialize(file!.Content, SiteJson.Default.TrainerPage)!;
    }

    private async Task<Leaderboard> LeaderboardAsync()
    {
        await using var db = _game.OpenLive();
        return await _generator.LeaderboardAsync(db, Start, _ct);
    }

    private async Task RememberStreamerAsync(string id)
    {
        await using var db = _game.OpenLive();
        db.StreamerChannels.Add(new StreamerChannel { TwitchUserId = id });
        await db.SaveChangesAsync(_ct);
    }

    /// <param name="specimens">Species id and the minute after <see cref="Start"/> the trainer got it.</param>
    private async Task AddTrainerAsync(string id, string name, params (int Species, int Minute)[] specimens)
    {
        await using var db = _game.OpenLive();
        db.Trainers.Add(new Trainer
        {
            TwitchUserId = id,
            DisplayName = name,
            Login = name.ToLowerInvariant(),
            Specimens = [.. specimens.Select(s => new Specimen { TrainerId = id, SpeciesId = s.Species, AcquiredAt = Start.AddMinutes(s.Minute) })],
        });
        await db.SaveChangesAsync(_ct);
    }

    public void Dispose() => _game.Dispose();
}
