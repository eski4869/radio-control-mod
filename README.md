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
`35` frames stays exact.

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
