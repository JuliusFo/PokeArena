# Boss cooldown from the lobby's start (2026-11-29, branch claude/boss-cooldown-calculation-e425c1)

- Built: the boss cooldown counts from the moment `!boss` opened the lobby (`Lobby.OpenedAt`), no longer from the end
  of the fight. `BossCooldownMinutes` (and a `!bosscooldown` value) is now the time between two calls; the 2-minute
  countdown and late-join extensions use up part of it instead of coming on top. A cooldown shorter than the lobby
  (e.g. `!bosscooldown 60 1`) ends with the fight: stored as ending at the fight, the ready announcement follows the
  result at once. `AnnounceReadyAfterCooldownAsync` skips the delay when no time is left — a negative `Task.Delay`
  throws. Which reduction applies is still decided by the moment the fight ends; the failed-lobby retry still counts
  from the lobby's end; a running cooldown still shrinks by new / its own length. Spec §4 and §8, player guide,
  „Neuigkeiten“ line, CHANGELOG. Tests: seven boss tests shifted by the countdown, two new ones (late joins do not
  lengthen the cooldown; a cooldown shorter than the lobby ends with the fight).
- User decisions: the user noticed „30 Minuten Boss-Cooldown … eigentlich sind es dann 32 Minuten+X“ and proposed
  the cooldown be „die Eingestellte Zeit … Minus die Countdown+X Zeit“; on the proposal „ab Lobby-Start zählen“
  (clamped at 0, retry unchanged): „Ja, umsetzen“.
- Addenda: released as 1.12.1 (user decision 2026-11-30: „Mach 1.12.1“), so WP-09 and WP-12 keep 1.13.0 and 1.14.0.
- Code review (2026-11-29): no H or M findings; user decision „Alle, Texte neu“.
  - L1 fixed: the doc comments of `BossSettings.Cooldown` and `Cooldown.Length` still said „after a fight“ (second
    pass: the first fix claimed `Length` > `Until` − fight, false after a shortening — reworded).
  - L2 fixed: chat texts #40 and #41 read as „after the fight“; now „kann der Boss schon alle 15 Minuten gerufen werden
    statt alle 30 Minuten“ and „ab dem nächsten Kampf kann der Boss wieder alle 30 Minuten gerufen werden“.
  - L3 fixed: the „Neuigkeiten“ line promised a boss every 30 minutes; now „kann … gerufen werden“, like the guide.
  - L4 fixed: the shorter-than-the-lobby test advances the clock on every reading, so it fails without the
    negative-delay guard (checked); the late-join test asserts nothing is ready one second before 30:00.
- Pitfalls: `Task.Delay` with a negative span other than −1 ms throws; any timer whose end can already have passed
  needs a guard.
- Deliberately not done: the time between „Der Boss ist wieder bereit“ and the next `!boss` still adds to the cycle —
  it depends on the chat.
