# Goat Society 3D

A remake of Goat Society in Godot 4.6 (C#): stylised 3D, lockstep multiplayer and five asymmetric tribes. The original Python game in the folder above is untouched.

## Play

On Windows, double-click `play.bat` in the folder above. It builds the game the first time, which needs the tools below plus Godot's export templates. After changing code or art, run `play.bat rebuild`.

To work on it, open `remake/Game` in **Godot 4.6.2 (.NET edition)** and press F5, or from this folder:

```
dotnet build Game
godot --path Game
```

To make a standalone Windows copy (it lands in `remake/build`, which git ignores): `godot --headless --path Game --export-release Windows ../build/GoatSociety.exe`. Share the whole `build` folder, not just the `.exe`.

The first run needs one import: `godot --headless --path Game --import`. You need the .NET 8 SDK or newer.

| Tribe | Style | Trait |
|---|---|---|
| Goats | Nimble all-rounders | Cross rocky crags that block everyone else |
| Cows | Few, huge, stubborn | Regenerate out of combat, carry 50% more |
| Sheep | Strength in numbers | Fight better when packed together |
| Pigs | Rich and muddy | Buildings spread mud that slows enemies, 10% more gold |
| Chickens | Fast and fragile | Hop over walls, fighters hatch in pairs |

Every tribe has its own worker, melee, ranged, heavy (with an activated ability), siege and special unit, plus one unique technology. Heavies beat ranged, ranged beats melee, melee beats heavies.

**Modes:** Standard (destroy the Town Halls), King of the Hill (hold the middle for three minutes; opens at 5:00), Survival (co-op waves). 1–6 players, any mix of people and AI, with teams.

### Controls

| | |
|---|---|
| Left click / drag | Select. Double-click or Ctrl+click selects that type on screen, Shift adds |
| Right click | Move, attack, gather, build/repair, set rally point |
| Q W E R / A S D F / Z X C V | The command card, by position |
| A, S, D, F | Attack-move, stop, hold ground, patrol |
| W | Heavy unit's ability |
| Shift | Queue orders, keep placing, or train five |
| Ctrl+0–9, then 0–9 | Set and recall groups (twice to jump there) |
| F1 / F3 | Next idle worker / whole army |
| F2 | Report a bug |
| Space / Home | Last alert / Town Hall |
| Arrows, screen edge, middle-drag | Move camera |
| Wheel / Ctrl+wheel | Zoom / rotate |
| Enter / Esc / F5 | Chat / menu / quick save |

## Multiplayer

One player hosts; others pick the game from the LAN list or type the host's address. Over the internet the host forwards **UDP 45679** (LAN discovery uses UDP 45678). Windows may ask to allow the game through the firewall the first time.

- Every machine runs the same simulation and only commands are sent, so large armies cost no extra bandwidth.
- The host assigns each command to the player who sent it, so nobody can order another player's units.
- If someone drops, an AI takes over after 20 seconds. They can rejoin the same address and get their herd back.
- Copies of the game are compared every 5 seconds and repaired if they ever differ.
- If the host leaves, the match ends. A saved multiplayer game reloads as single player, with AI in the empty seats.
- As in any lockstep game, a modified client could reveal the map to itself.

Steam is not included yet. `Sim/Net.cs` talks to the network only through `ITransport` (send, poll, kick, close); `Game/src/Enet.cs` is the current implementation and a Steam one would sit beside it.

## Bug reports

F2 anywhere opens a window with a screenshot to draw on. Reports go to `S:/0 Game Design/Goat Society/Bug reports`, or the studio's online inbox from elsewhere. The game pauses only in offline play, so reporting never stalls a network match.

Reports from a match include `game.sav`, its whole command history. To stand at the moment it was sent: `play.bat --load="C:\path\to\game.sav" --slot=0` (the slot is in the report). It needs a build with the same rules version. The module in `Game/addons/bug_reporter` is a copy, so change it in the bug-reporter project and run its `install.ps1` again; what this game adds is in `Game/src/BugReports.cs`.

## Layout

| Folder | What it is |
|---|---|
| `Sim/` | All game rules, AI and network sessions. Plain C#, no Godot, integers only, so every PC gets identical results |
| `Game/` | The Godot client: drawing, input, menus, sound |
| `Balance/` | Command-line tests and AI-vs-AI balance measurements |
| `Art/` | Blender and Python scripts that generate every model and sound |

All unit, building and tech numbers are in `Sim/Defs.cs`. **Raise `Data.Version` whenever rules change**: it stops mismatched versions playing together, and old saves are refused.

## Test and balance

```
cd Balance
dotnet run -c Release -- test            # rules, saves and networking on simulated bad links
dotnet run -c Release -- tribes 14       # every tribe pairing, Standard
dotnet run -c Release -- tribes 14 koth  # the same, King of the Hill
dotnet run -c Release -- mirror 60 koth  # same tribe both sides: are start positions fair?
dotnet run -c Release -- survival 4
dotnet run -c Release -- duel            # equal-cost unit match-ups
python tune.py "Bull Guard" hp=210 -- "Pecker" gold=52
```

Set `SEEDS=50000` to measure on maps the numbers were not tuned on, and `HILL=24,36,0,28,0` to try hill bonuses. King of the Hill gives some tribes less damage taken near the hill, because holding ground suits some far better than others; the lobby shows it.

The client can also check itself: `godot --path Game -- --scene=input` plays with real mouse and keyboard events. For a network check, run one copy with `-- --scene=host --at=75` and another with `-- --scene=join --at=70`; both print the same `at800` value when they agree.

## Rebuild the art

```
blender -b --factory-startup -P Art/build_models.py -- Game/assets/models
python Art/build_sounds.py Game/assets/sounds
```

Run the Godot import again afterwards.

## Results

AI-vs-AI win rates, 24 games per pairing on maps not used for tuning (each figure is good to about ±10 points):

| | Goats | Cows | Sheep | Pigs | Chickens | Typical length |
|---|---|---|---|---|---|---|
| Standard | 55% | 47% | 53% | 43% | 53% | 7 min |
| King of the Hill | 43% | 52% | 58% | 47% | 50% | 8 min |

Single match-ups range from about 30% to 70%, and roughly 4% of Standard AI games stall for 30 minutes. Survival, median wave reached by one Normal AI: Goats 30, Cows 30, Pigs 25, Sheep 22, Chickens 21, so small-unit tribes find it harder.

These numbers say the tribes are even in the hands of the same AI. People play differently, so expect to adjust after real matches.
