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
- Addenda: version 1.13.0 for this change, which pushes WP-09 and WP-12 up by one (proposal, not confirmed). Chat
  texts unchanged: „nach dem nächsten Kampf braucht der Boss wieder 30 Minuten“ (`!bosscooldown aus`) still reads
  right as „30 Minuten von Ruf zu Ruf“ (proposal, not confirmed).
- Pitfalls: `Task.Delay` with a negative span other than −1 ms throws; any timer whose end can already have passed
  needs a guard.
- Deliberately not done: the time between „Der Boss ist wieder bereit“ and the next `!boss` still adds to the cycle —
  it depends on the chat.
