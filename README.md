# Radio Control Mod

Radio Control Mod receives short frame-based input programs through JumpKingHttpCommandBroker and plays them back in Jump King.

## Broker Target

`radio_control`

Single-button menu-style input uses a separate target:

`menu_control`

| Command | Button |
| --- | --- |
| `up` | Up |
| `down` | Down |
| `space` | Jump and confirm |
| `confirm` | Confirm |
| `jump` | Jump |
| `esc` | Pause and cancel |
| `pause` | Pause |
| `cancel` | Cancel |

Each command produces one pressed-button input and can be used at any point.

## Command Format

Numbers are frame counts. Spaces and commas separate commands. Commands can also be written consecutively when their boundaries are unambiguous.

| Command | Meaning |
| --- | --- |
| `j35` | Hold jump for 35 frames |
| `jr35` | Hold jump + right for 35 frames |
| `jl35` | Hold jump + left for 35 frames |
| `r10` | Hold right for 10 frames |
| `l10` | Hold left for 10 frames |
| `w60` | Wait for 60 frames |
| `o` | Press Snake |
| `p` | Press Boots |

`j`, `jr`, `jl`, `r`, `l`, and `w` without a number use 35 frames.
`o` and `p` do not accept a frame count.

Only `j` combines with an immediately following `l` or `r`. For example, `jrl` is parsed as `jr` followed by `l`, while `j r l` is parsed as three separate commands.

Example:

```text
jr35 w10 l5 w2 j20
jr35w10l5w2j20
```

### Why the default is 35

A full jump charges for 36 frames, and each step is followed by one frame with
every input released, so `j` holds for 35 and the release frame completes the
charge. The game auto-fires the moment the charge is full, so no release timing
is needed.

**That exactness is what makes a splat come up short.** A splatted player stays
down until any input arrives, and the frame that input lands on is spent leaving
the splat — the jump node does not run at all that frame. So `j` from a splat
charges 35 frames instead of 36:

| From | Charged frames | Strength | Height |
| --- | --- | --- | --- |
| Normal ground | 36 | 1.00 | 148.6 px |
| A splat | 35 | 0.972 | 140.5 px |

Eight pixels — one block — which is enough to miss a ledge that a person clears
by holding the button a moment longer. A person never notices, because they hold
past the cap and the game fires at full strength on the next frame.

**Use `j36` (or `jl36` / `jr36`) when starting from a splat.** It is 1.00 from
either state: on normal ground it simply fires one frame earlier.

The base-game behaviour behind this is written up in `jump-king-internals` under
`docs/splat-and-charge.md`.

> **Only the default is exempt from jump variance.** `JumpFrameLaplaceAlpha`
> is applied to any jump with an explicit frame count, so with variance enabled
> `j36` becomes 36 give or take — and the splat jump goes back to occasionally
> falling short. Keep `JumpFrameLaplaceAlpha` at `0.0` when frame-exact jumps
> matter.

## Processing Pipeline

A received command passes through five phases before it becomes game input.

| Phase | Responsibility | Example |
| --- | --- | --- |
| 1. Command reception | `BrokerCommandClient` dequeues one parameter dictionary and reads `command` | `jr35, l20` |
| 2. Lexical analysis | `RadioCommandLexer` splits the string into command tokens without executing them | `jr35` / `l20` |
| 3. Semantic validation | `RadioCommandParser` applies defaults and validates command, frame, and program limits | right jump for 35F / left for 20F |
| 4. Execution plan generation | Valid tokens are converted into `RadioStep` objects containing only the required input flags and frame count | `Jump + Right, 35F` |
| 5. Frame execution | `RadioProgram` applies each step, releases all inputs for one frame, and then advances to the next step | input 35F / release 1F / input 20F / release 1F |

The lexer only determines command boundaries. For example, `jr` is one token, while `j,r` becomes two tokens: `j` and `r`. Validation and game-input behavior belong to the later phases.

## Limits

| Limit | Value |
| --- | --- |
| Commands per message | 32 |
| Jump frames per command | 300 |
| Move frames per command | 300 |
| Wait frames per command | 300 |
| Total frames per message | 1200 |

If any command is invalid, the whole message is rejected.

## HTTP Example

```text
http://127.0.0.1:8081/command?target=radio_control&command=jr35%20w10%20l5
```

The HTTP server is provided by JumpKingHttpCommandBroker.

The optional `user` parameter is used for player routing:

```text
http://127.0.0.1:8081/command?target=radio_control&user=alice&command=jr35
http://127.0.0.1:8081/command?target=radio_control&user=nancy&command=jl35
```

Older requests without `user` continue to control Player 1 in single-player mode.

Menu example:

```text
http://127.0.0.1:8081/command?target=menu_control&command=down
http://127.0.0.1:8081/command?target=menu_control&command=space
http://127.0.0.1:8081/command?target=menu_control&command=confirm
http://127.0.0.1:8081/command?target=menu_control&command=jump
http://127.0.0.1:8081/command?target=menu_control&command=esc
http://127.0.0.1:8081/command?target=menu_control&command=pause
http://127.0.0.1:8081/command?target=menu_control&command=cancel
http://127.0.0.1:8081/command?target=menu_control&command=restart
http://127.0.0.1:8081/command?target=menu_control&command=skip_ending
```

`restart` works during play, not only in menus, and abandons the current run the
same way the restart shortcut on the controller does. Two things follow from
that. The base game ignores it until the save has won at least once, so on a
fresh save it does nothing. And this target carries no `user`, so anyone who can
reach the broker can end the run — the same as the existing `esc` and `pause`
commands, but with more to lose.

It also works once a run is over — the ending and the results screen — where the
in-game shortcut no longer applies. There it takes the game's own route instead:
the title screen starts a new run directly when `m_restart_state` is set, which
is what the pause menu's Restart sets, so the command sets that and dismisses the
results.

`skip_ending` skips the end credits. The game skips them when pause is held for
more than sixty consecutive frames, so one command holds it for seventy-five
rather than needing the sender to repeat it. It holds the pad's *held* state,
which is what the credits check reads; the pause menu toggles off the *pressed*
state, so this does not open it.

## Settings

`eski4869.RadioControlMod.Settings.xml` is generated next to the mod.

```xml
<RadioControlPreferences>
  <IsEnabled>true</IsEnabled>
  <IsDebugEnabled>false</IsDebugEnabled>
  <JumpFrameLaplaceAlpha>0.1</JumpFrameLaplaceAlpha>
</RadioControlPreferences>
```

`JumpFrameLaplaceAlpha` controls jump-frame variance for `j`, `jr`, and `jl`.
**Only the default 35 stays exact** — the exemption is written as "the frame
count equals the default", so writing `j35` out in full is exempt too, while any
other count is not. `0.0` disables variance entirely, which is what frame-exact
work such as a splat jump (`j36`, see [Command Format](#command-format)) needs.

`Radio Control` and `Radio Debug` can be toggled from the main menu or pause menu.
When EskiUI is installed, Radio Control sends status and error notifications through
its shared notification UI. It does not register any EskiUI commands.

## Local multiplayer integration

Radio Control resolves `user` through an `IPlayerResolver`. Its built-in resolver
returns the normal Player 1 entity. When Local Multiplayer Mod is installed, that
resolver is replaced by its optional `ResolvePlayer(string user)` API.

After resolution, Radio Control has no Player 1 through Player 4 branches. The
resolved `PlayerEntity` receives the parsed `RadioProgram`, and virtual input is
merged into that entity's `InputComponent` result. Multiplayer mode,
user allow lists, player creation, and cameras remain owned by Local Multiplayer
Mod.

Giant Boots and the Snake Ring are the exception. `InputComponent.State` carries
no such fields: the base game reads those toggles off the single physical pad and
applies them to a global skin list, so only the primary player had a path. Those
presses now go to Local Multiplayer Mod's `ToggleItem`, which owns per-player item
state. The primary player still goes through the pad so the base game's own toggle
path runs unchanged. The API is optional, so this does nothing when Local
Multiplayer Mod is absent.

## Tests

The tests cover lexer command boundaries, semantic validation, generated input flags, and frame-by-frame execution without loading Jump King.

[Test case matrix](TEST_CASES.md)

```text
dotnet test RadioControlMod.Tests/RadioControlMod.Tests.csproj
```

## TAS demo while nobody drives (experimental, branch `idle-tas-demo`)

When no radio command has been accepted for a while (15 minutes by default),
the king is put at the level's start and a TAS movie plays, frame by frame,
starting over just before the babe so the ending never triggers. The next
command the radio accepts stops it; ordinary chat does not, since only
commands that parse reach the radio. The king stays where the demo left him
(`resume=stay`, the default), or goes back to where he stood when the demo
began (`resume=restore`).

A menu command (`menu_control`: restart, space, esc and the rest) stops the
demo at once and then takes effect; while the demo plays it writes the whole
pad, which would otherwise wipe the press. A radio program stops the demo and
then waits until the king can use it, so that a `j` does jump:

- while the demo's king charges on the ground, the demo plays on until that
  jump goes (at most 36 frames, 72 in water): stopping mid-charge would let
  go of jump and fire whatever charge he has;
- then the demo stops, and the program waits for the king to land and stand
  two frames, and to get past the half second of a splat that ignores keys.
  The game keeps a jump press only while it is held, so a program started in
  the air would spend its jump there. After ten seconds it starts anyway.

Turning Radio Control off stops the demo too. A gold "TAS demo" label shows
while it plays.

The command `tas` (sent to the `radio_control` target; a leading `!` is
fine) starts the demo now, without the idle wait, or stops it if it plays;
`tas on` and `tas off` say which. A start waits until the king stands still,
as the idle start does. `tas_users=` in the settings file limits who may send
it (names, comma separated; empty lets anyone).

The movie for Japan Tour is built into the DLL (`demo/japan-tour.movie.txt`),
so on Japan Tour the demo needs nothing placed, and on any other level it never
starts. `eski4869.RadioControlMod.IdleDemo.txt`, in the game's
`Content/JKMods` (where a Workshop update leaves it alone) or next to the DLL,
changes it: `demo=off` turns it off, and the other keys, all optional, are in
`eski4869.RadioControlMod.IdleDemo.example.txt`. A movie comes from the TAS
tools in jump-king-mod-workspace (`tools/tas`), is exact from a new game's
state, and plays only on the level whose title the settings name; a movie of
another level comes with its own `level`, `start` and `loop`. The demo starts only while the king stands still out of water
with no command queued, so nothing from before carries into the movie. The
attempt's clock is not reset, which matters only on screens with a swinging
wind; the movie for Japan Tour has none.
