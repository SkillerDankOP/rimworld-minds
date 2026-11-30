You stop giving orders. Your colonists plan the day, build what the colony lacks, pick their own fights and think back on what happened. You are the storyteller now, and your hand reaches in only when you choose.

> **Still in active development.** This mod is new, so bugs can slip through. If something breaks, a comment saying what happened (with your Player.log from the RimWorld Logs folder) helps most. Replies can take a little while, thanks for your patience.

## Features
- **Colonists decide**: every colony decision comes from a named colonist with its reasons. They take up idle work, plan rooms and storage, prepare for heat and cold, and keep food coming.
- **Combat on their own terms**: a learned policy picks cover, aim and retreat for each colonist, shaped by traits, mood and who is fighting beside them.
- **Your Hand**: pick the storyteller Your Hand, then use the hand button at the bottom of the screen to step in. A cooldown and a daily budget keep it a nudge, not a remote control. With any other storyteller you keep full control until you turn on Storyteller mode in the settings.
- **The Mind tab**: open it on any colonist to see what it remembers, wants and plans.
- **Chronicle**: a button that lists what the colony reflected on, newest first.
- **Your rules stay yours**: the settings show every bottom-bar tab as visible, read-only or hidden, and lock gizmos and bills. Work priorities you set by hand always win.

## Memories and speech (optional)
- Nightly reflections, opinions and floating conversation text come from a language model you run yourself, on any OpenAI-compatible server (llama.cpp, LM Studio, Ollama and others).
- Set the endpoint and model in the mod settings; "Look up served models" lists what your server offers.
- Without a model, colonists still plan, build and fight. The mod notes once in the log that no model answered and asks again later.
- Nothing leaves your PC unless you point the endpoint at a cloud service yourself.

## Requirements
- RimWorld 1.7 and [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077).
- Load it after Harmony, and after Combat Extended if you use it.

## Notes
- Safe to add to an existing save. To remove it, turn off Storyteller mode first and save once.
- Not for multiplayer: it switches itself off next to the Multiplayer mod, because every client would decide differently.
- Other mods can add social and compatibility entries by shipping their own Minds/social.json or Minds/compat.json.

## More mods by SkillerDankOP
- [Mod Fixes](https://steamcommunity.com/sharedfiles/filedetails/?id=3848549353)
- [Performance Helper](https://steamcommunity.com/sharedfiles/filedetails/?id=3848549396)

## Source and issues
[github.com/SkillerDankOP/rimworld-minds](https://github.com/SkillerDankOP/rimworld-minds)

## Building
- .NET 10 SDK and RimWorld 1.7 with Harmony. `dotnet build Source/WaylithMinds.csproj -c Release` writes the assembly to Mod/1.7/Assemblies; pass `-p:RimWorldDir=...` and `-p:HarmonyDir=...` if your game or Harmony live elsewhere.
- `dotnet test Tests -c Release` runs the unit tests; they load the game's assemblies, so they run locally, not in CI.
- `python tools/check.py` checks the Defs, the JSON data and the contract bindings; CI runs it on every push.

## Repository layout
- `Mod/`: the mod folder as it ships (About, 1.7 Defs and Languages, Minds data, contracts and models).
- `Source/`: the C# mod assembly.
- `Tests/`: unit tests for the contracts, models and planners.
- `tools/check.py`: the CI check.

## Steam Workshop
[Minds](https://steamcommunity.com/sharedfiles/filedetails/?id=3848547369)
