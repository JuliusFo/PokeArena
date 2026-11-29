# Flaky live recheck test (2026-11-29, on docs/prepare-1.12.0)

- Found while preparing 1.12.0: `TwitchConnectionTests.A_stream_that_went_live_just_before_the_start_is_found_by_a_recheck`
  failed in about every third Release run of Core.Tests (7 of 20 full runs). Neither the test nor the Twitch code had
  changed since 1.11.0. User decision: „Erst Test fixen“ before the release.
- Cause: the test advanced the clock by `StartRecheckInterval` as soon as the first `GET /streams` was recorded. The
  recheck loop arms its `Task.Delay` only after `RunSessionAsync` has started the session, which can be just after that
  request — a timer armed after the step never fires (same trap as fix/flaky-keepalive-test).
- Fix: both recheck tests (also `A_lagging_check_does_not_override_a_recent_stream_event`, same race, not seen failing)
  advance in 30 s steps until their condition holds (`AdvanceUntilAsync`); the recheck test also asserts that the second
  request found the stream. 25 of 25 full runs green afterwards. Production code unchanged.
