using System.Text.Json.Serialization;

namespace PokeArena.Contracts;

/// <summary><c>meta.json</c>: the data format the files were written in.</summary>
public sealed record SiteMeta(int FormatVersion, DateTimeOffset UpdatedAt)
{
    /// <summary>Bump on every breaking change to a record in this project (ADR-0009).</summary>
    public const int CurrentFormatVersion = 1;
}

/// <summary>A species as the site shows it: text only, no images (ADR-0008).</summary>
/// <param name="Types">German type names, primary type first.</param>
public sealed record SpeciesInfo(int Id, string Name, IReadOnlyList<string> Types);

/// <summary><c>rangliste.json</c>: every trainer, best first (spec §9).</summary>
public sealed record Leaderboard(DateTimeOffset UpdatedAt, int PlayerCount, IReadOnlyList<LeaderboardEntry> Entries);

/// <param name="Distinct">Distinct species owned — the ranking value.</param>
/// <param name="Total">All specimens owned, duplicates included.</param>
/// <param name="Color">Twitch chat colour (<c>#RRGGBB</c>) as picked; null if unknown and in older files.</param>
/// <param name="Rank">Place among the viewers, from 1; 0 for the streamer (<paramref name="IsStreamer"/>).</param>
/// <param name="ProfileImage">The mirrored Twitch profile picture as in <see cref="TrainerPage.ProfileImage"/>; null
/// without one and in older files (feat/leaderboard-profile-colours).</param>
/// <param name="IsStreamer">The channel's own account: listed where its numbers put it, but „außer Konkurrenz“ — no
/// place, no trophy, and the viewers' places count without it (spec §9). False in older files.</param>
public sealed record LeaderboardEntry(
    int Rank,
    string TrainerId,
    string DisplayName,
    int Distinct,
    int Total,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProfileImage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsStreamer = false);

/// <summary>The kind of a fight — in the site JSON and, stored as text, in the bot's database (review 1.0.3, B2).</summary>
public enum BattleKind
{
    Boss,

    /// <summary>Trainer against trainer (spec §6).</summary>
    Pvp,

    /// <summary>Trainer against an NPC (spec §7).</summary>
    Npc,
}

/// <summary>One fight in a list: German headline and result, rendered by the bot.</summary>
public sealed record BattleSummary(long Id, BattleKind Kind, DateTimeOffset FoughtAt, string Headline, string Result);

/// <summary><c>kaempfe.json</c>: the latest fights, newest first.</summary>
public sealed record BattleIndex(DateTimeOffset UpdatedAt, IReadOnlyList<BattleSummary> Battles);

/// <summary>
/// <c>kampf/&lt;id&gt;.json</c>: one fight with its full log. The fight itself never changes; the file is rewritten only
/// when a trainer in it is deleted or on „Alles neu veröffentlichen“.
/// </summary>
/// <param name="Sides">The trainers' side first, then the boss, NPC or challenged trainer.</param>
/// <param name="Lines">German log lines (spec §5) as plain text.</param>
/// <param name="Log">The same lines in parts that name their fighter, so the site can colour them; null in older files.</param>
public sealed record BattlePage(
    long Id,
    BattleKind Kind,
    DateTimeOffset FoughtAt,
    int Seed,
    string Headline,
    string Result,
    IReadOnlyList<BattleSide> Sides,
    IReadOnlyList<string> Lines,
    IReadOnlyList<LogLine>? Log = null);

public sealed record BattleSide(string Name, bool Won, IReadOnlyList<BattleFighter> Fighters);

/// <param name="TrainerId">Owner's Twitch user id; null for bosses and NPCs.</param>
/// <param name="HpLeft">HP at the end of the fight (0 = fainted); null in files written before it existed.</param>
/// <param name="Used">False if a team fight ended before this one was sent in; null in older files.</param>
/// <param name="Color">The owner's Twitch chat colour (<c>#RRGGBB</c>) as picked, not adjusted for contrast; null if unknown.</param>
/// <param name="Damage">Damage this fighter dealt, counting only what arrived (a last hit up to the target's HP left);
/// null in files written before it existed.</param>
public sealed record BattleFighter(
    SpeciesInfo Species,
    string Owner,
    string? TrainerId,
    int MaxHp,
    int? HpLeft = null,
    bool? Used = null,
    string? Color = null,
    int? Damage = null);

/// <summary>One line of the log; its parts joined give the matching entry of <see cref="BattlePage.Lines"/>.</summary>
/// <param name="IsRound">A „Runde N“ heading.</param>
/// <remarks>
/// Defaults are left out of the JSON: a big boss fight has hundreds of parts (review feat/fight-log-colours). Only
/// here — site-wide, „Ignore defaults“ would also drop meaningful zeros such as <c>hpLeft: 0</c>.
/// </remarks>
/// <param name="Hit">For a hit: the target and its HP before and after; null for other lines and in older files.</param>
public sealed record LogLine(
    IReadOnlyList<LogPart> Parts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsRound = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LogHit? Hit = null);

/// <summary>
/// A hit's target, <c>Sides[Side].Fighters[Fighter]</c> of the page, with its HP just before and after the hit (the
/// fight page draws them as a bar, claude/hp-balken-kampf-log-mockup-de3cfe). <paramref name="Before"/> minus <paramref name="After"/>
/// is what arrived — less than <paramref name="Damage"/> when a hit is more than the target had left.
/// </summary>
/// <param name="Damage">
/// The hit's full damage (claude/kampflog-hp-balken-feedback-808390); null in older files, whose sentence keeps the
/// number. When set, the page shows it next to the bar instead of in the sentence — the full hit, so an overkill
/// shows (user decision 2026-11-27).
/// </param>
public sealed record LogHit(
    int Side,
    int Fighter,
    int Before,
    int After,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Damage = null);

/// <summary>
/// Text, optionally part of one fighter's label („Pikachu (Ash, HP 24)“): <c>Sides[Side].Fighters[Fighter]</c> of the
/// page.
/// </summary>
/// <param name="IsOwner">The owner within the label („Ash“, „Boss“).</param>
/// <param name="IsSpecies">The species within the label („Pikachu“); false in older files.</param>
/// <param name="IsCritical">„Volltreffer!“; false in older files.</param>
/// <param name="IsTargetHp">A hit target's HP („, HP 88 → 30“), left out where the page draws <see cref="LogLine.Hit"/>;
/// false in older files.</param>
/// <param name="TextWithBar">
/// The text where the page draws <see cref="LogLine.Hit"/> with its damage: „ trifft “ for „ hat “, „.“ for
/// „ 20 Schaden zugefügt.“; null = <paramref name="Text"/> (and in older files).
/// </param>
/// <param name="IsHp">
/// An attacker's HP („24“ of „Pikachu (Ash, HP 24)“), coloured in the page's text view
/// (claude/kampflog-design-options-cb7042); false in older files, whose number sits inside the label's last part.
/// </param>
/// <param name="IsDamage">A hit's damage („ 20 Schaden zugefügt.“), worded by the page's text view; false in older files.</param>
public sealed record LogPart(
    string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Side = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Fighter = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsOwner = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsSpecies = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsCritical = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsTargetHp = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TextWithBar = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsHp = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsDamage = false);

/// <summary><c>trainer/&lt;twitch-id&gt;.json</c>: one trainer's collection and history.</summary>
/// <param name="ProfileImage">
/// The mirrored Twitch profile picture (<see cref="SitePaths.ProfileImage"/>, relative to the data host); null without
/// one and in older files.
/// </param>
/// <param name="Color">Twitch chat colour (<c>#RRGGBB</c>) as picked; null if unknown and in older files.</param>
/// <param name="Seen">
/// Ids of the species the trainer has seen in their fights but does not own now, ascending; null in older files.
/// Names, types and base values come from <see cref="SpeciesList"/>.
/// </param>
/// <param name="Sightings">
/// Every species the trainer has seen in their fights, owned or not, with the first and the latest such fight;
/// ascending by id, null in older files (claude/pokedex-details-layout-76a090).
/// </param>
public sealed record TrainerPage(
    string TrainerId,
    string DisplayName,
    DateTimeOffset RegisteredAt,
    DateTimeOffset UpdatedAt,
    int Distinct,
    int Total,
    int Tokens,
    int Battles,
    int Wins,
    IReadOnlyList<PokedexEntry> Pokedex,
    IReadOnlyList<AchievementInfo> Achievements,
    IReadOnlyList<BadgeInfo> Badges,
    IReadOnlyList<BattleSummary> RecentBattles,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProfileImage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Seen = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SightingInfo>? Sightings = null);

/// <param name="HasStarter">One of the specimens is the protected starter.</param>
/// <param name="Specimens">
/// How the trainer got each specimen of the species, oldest first; null in older files
/// (claude/pokedex-details-layout-76a090).
/// </param>
public sealed record PokedexEntry(
    SpeciesInfo Species,
    int Count,
    bool HasStarter,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SpecimenInfo>? Specimens = null);

/// <summary>How a trainer got a specimen they own now.</summary>
public enum SpecimenSource
{
    Starter,

    /// <summary>Caught by surviving a boss fight (spec §4).</summary>
    Boss,

    /// <summary>Reward for the first win against an NPC (spec §7).</summary>
    Npc,

    /// <summary>Won from another trainer in a PvP fight (spec §6) — whatever its origin before.</summary>
    Pvp,
}

/// <summary>One specimen a trainer owns, for the Pokédex box.</summary>
/// <param name="Since">When the trainer got it: the fight that brought it, for the starter the registration.</param>
/// <param name="BattleId">That fight; null for the starter and if the bot cannot find it.</param>
/// <param name="From">The NPC's name (<see cref="SpecimenSource.Npc"/>) or the former owner's name as the fight's log has
/// it, the name at the time (<see cref="SpecimenSource.Pvp"/>, „[gelöscht]“ if deleted); null otherwise.</param>
/// <param name="FromTrainerId">The former owner's Twitch user id; null unless <see cref="SpecimenSource.Pvp"/> and still there.</param>
public sealed record SpecimenInfo(
    SpecimenSource Source,
    DateTimeOffset Since,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? BattleId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? From = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FromTrainerId = null);

/// <summary>A species a trainer has seen in their fights: the first and the latest of them.</summary>
public sealed record SightingInfo(int SpeciesId, DateTimeOffset First, long FirstBattleId, DateTimeOffset Last, long LastBattleId);

/// <param name="Threshold">Distinct species needed („AV 15“).</param>
public sealed record AchievementInfo(int Threshold, string NpcName, DateTimeOffset UnlockedAt);

public sealed record BadgeInfo(string NpcName, DateTimeOffset WonAt, long BattleId);

/// <summary>
/// <c>statistik.json</c>: rankings beyond the leaderboard (feat/statistics-page). Every list holds at most ten rows
/// with a value above zero; equal values share a rank.
/// </summary>
/// <param name="BossParticipations">Boss fights taken part in.</param>
/// <param name="PvpFights">PvP fights only — boss fights have their own list, NPC fights do not count.</param>
/// <param name="BadLuck">„Unglücksraben“: the longest run of boss fights without a catch.</param>
/// <param name="SingleOwnedCount">All species exactly one trainer owns; <paramref name="SingleOwned"/> lists ten of them.</param>
/// <param name="SingleOwned">Rarest first (legendary, rare, common), then by dex number.</param>
/// <param name="Rivals">Trainer pairs with the most PvP fights against each other.</param>
/// <param name="BossesSeen">Boss species by how often they appeared.</param>
/// <param name="BossesEscaped">Boss species by how often they escaped.</param>
public sealed record Statistics(
    DateTimeOffset UpdatedAt,
    CommunityTotals Community,
    IReadOnlyList<TrainerCount> BossParticipations,
    IReadOnlyList<PvpRecord> PvpFights,
    IReadOnlyList<BadLuckStreak> BadLuck,
    int SingleOwnedCount,
    IReadOnlyList<SingleOwned> SingleOwned,
    IReadOnlyList<Rivalry> Rivals,
    IReadOnlyList<BossTally> BossesSeen,
    IReadOnlyList<BossTally> BossesEscaped);

/// <summary>The head of the statistics page: what the community has together.</summary>
/// <param name="Species">Distinct species owned by anyone.</param>
/// <param name="SpeciesTotal">All species of the game (151).</param>
/// <param name="Catches">Boss catches: survivors of a won boss fight.</param>
public sealed record CommunityTotals(int Species, int SpeciesTotal, int Trainers, int Battles, int Catches);

/// <param name="Color">Twitch chat colour (<c>#RRGGBB</c>) as picked; null if unknown.</param>
public sealed record TrainerRef(string TrainerId, string DisplayName, string? Color = null);

public sealed record TrainerCount(int Rank, TrainerRef Trainer, int Count);

public sealed record PvpRecord(int Rank, TrainerRef Trainer, int Fights, int Wins);

/// <param name="Running">The streak is the trainer's current one: their last boss fight was no catch either.</param>
public sealed record BadLuckStreak(int Rank, TrainerRef Trainer, int Length, bool Running);

public sealed record SingleOwned(SpeciesInfo Species, TrainerRef Owner);

/// <param name="First">The one with more wins; on a tie the Twitch user id that sorts first ordinally („10“ before „9“).</param>
public sealed record Rivalry(int Rank, TrainerRef First, TrainerRef Second, int Fights, int FirstWins, int SecondWins);

/// <param name="Count">Appearances in <see cref="Statistics.BossesSeen"/>, escapes in <see cref="Statistics.BossesEscaped"/>.</param>
public sealed record BossTally(int Rank, SpeciesInfo Species, int Count);

/// <summary>What the local OBS overlay shows: the latest fight and the top of the leaderboard.</summary>
public sealed record OverlayState(BattleSummary? LatestBattle, IReadOnlyList<LeaderboardEntry> Top);

/// <summary>
/// <c>arten.json</c>: every species with its base values, for the Pokédex on the trainer pages. Written from the base
/// data, so it changes only with a release of the bot; it holds every name — the site shows only the ones a trainer
/// caught or saw.
/// </summary>
public sealed record SpeciesList(IReadOnlyList<SpeciesData> Species);

/// <summary>One species with its Gen-1 base values (ADR-0005), as the bot fights with them.</summary>
/// <param name="Types">German type names, primary type first.</param>
/// <param name="Spez">The Gen-1 value Special.</param>
public sealed record SpeciesData(int Id, string Name, IReadOnlyList<string> Types, int Hp, int Atk, int Def, int Spez);
