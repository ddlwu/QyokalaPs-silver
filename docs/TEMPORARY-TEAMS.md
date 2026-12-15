# Story temporary teams

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The prologue world source `100010135`, extension `1`, selects authored team
`13` during quest `10001` steps `1000177` through `1000188`. Its two temporary
character templates are `1011001` and `1011002`. Both train at level 40 for
world level 1. `GenderSame` selects the profile's protagonist and `GenderRevert`
selects the other protagonist. With the current male profile, the first member
is character 1002 and the second is 1001. The template's raw CharacterID is not
used to change the player's chosen gender.

Earlier source `100010146` selects team `12`, template `1009001`, with a
level-20 opposite-gender partner profile. Its inclusive quest interval is
`1000139` through `1000177` in the task's authored ordering. That earlier
perspective is deliberate content, rather than a change to the saved player.
The source, interval, training and gender rules come from the matching tables.
The native replay queued this outgoing source after the removal step had
already advanced to `1000176`. The local handler permits that immediate
successor only before another source becomes active; it cannot replace the
new team 13. This ordering rule is based on observed requests, rather than a
claim that the official server uses this implementation. Team 12 and this
boundary rule are covered offline; their combined transition still needs a
fresh live replay.

`TemporaryTeams.cs` verifies map, source and quest interval before activation.
It publishes `SC_TMP_CHARACTER_ADD_NTF` before returning team references, sends
the matching attribute and temporary-liquid records, reuses transient IDs on
repeated requests, supports member selection and current-team queries, and
retires temporary IDs when returning to the normal team. Owned characters and
the saved normal team are preserved. Unsupported sources still return an
explicit error and diagnostic.

`temporary_characters.json` contains bounded numerical profiles derived from
the matching client. Offline reference execution uses recovered character
level/break scaling, equipment/refinement, motive and outside-attribute
routines. Active talent attribute nodes use the corresponding training talent
definition. Fixed attributes are filled by the client's existing routine.
The accompanying manifest records content and reference hashes. Game scripts,
archives and official account data are excluded from this repository.

On December 14, 2026, private PID 13108 received the two character records and
successful team-13 response from C#. Both portraits appeared in the Airship
map and the previous `System error: 1108` did not recur. This verifies that
specific transition; it does not establish boss spawning, damage, complete
campaign progression, or support for every temporary-team source. Native
container snapshots can retain initialization data for a previous instance;
those snapshots must be rejected when their initialization identity differs.

Tests cover publication ordering, gender selection, reference attributes,
repeat requests, outside-attribute queries, member selection, invalid slots,
source expiry, restoration and preservation of the owned-character database.
The historical predecessor suite passed 610 assertions; current Rust checks are recorded in [RUST-VALIDATION.md](RUST-VALIDATION.md). On reconnect, a completed
start-battle action inside an unfinished encounter, or its WaitBattle step,
uses the earlier `rollback_step_when_fail` checkpoint. Recovery clears only the
encounter interval's action progress and restores that checkpoint. Earlier
completed actions, character ownership and unrelated quests remain intact.
At 17:55 WIB on December 14, 2026, private PID 26504 logged into the same test
save after restart. The server restored step `1000176` to authored checkpoint
`1000177`, cleared 12 encounter actions, and the client requested all four
battle rows and registered field 1000001 again. That validates reconstructing
the encounter after reconnect; successful boss combat is still unverified.
