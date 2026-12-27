# BorrowMimic

A mod for R.E.P.O. A new enemy walks around as one of your teammates: same colours, cosmetics, flashlight and name.
When it talks, you hear what that teammate really said earlier in this match, at a moment that fits. Nothing is synthesized.
Then the teammate opens up into one of several monsters and hunts you.

![Lure climbs out of a teammate](https://raw.githubusercontent.com/furkansariboga/BorrowMimic/main/media/lure.jpg)

**Status: early version (0.3.1).** It was tested on one computer in the real game, with a stand-in player and recorded voices.
Two people have played version 0.2.0 together. Not tested yet: larger groups, this version between several computers, and a Mac. Please report what goes wrong.

It needs no speech model, no download and no graphics card. Two sister mods with the same monsters are on GitHub only, for people who install mods by hand:

- [BorrowMimic-Whisper](https://github.com/furkansariboga/BorrowMimic-Whisper): this mod with a speech recognizer, so the mimic understands what you say to it.
- [EchoMimic](https://github.com/furkansariboga/EchoMimic): the mimic makes new sentences with a copied voice.

**Install only one of the three.**

## The monsters

Each mimic becomes one of these by chance. All thirteen are original work. Their sources, with pictures and seven unused concepts, are in [mimic-monsters](https://github.com/furkansariboga/mimic-monsters).

| Monster | What it does |
|---|---|
| **Harrow** | Opens up into a gunner and fires bursts from 3 to 10 metres. |
| **Stilts** | Rises on long legs and stabs from above. |
| **Snapjaw** | Splits into one large mouth and bites. |
| **Lure** | Climbs out of the open head and keeps the empty teammate on its tail as bait. |
| **Choir** | A heap of everyone it has copied, walking on six hands. |
| **Glove** | The teammate was a finger puppet. A huge hand walks on its fingertips below it. |
| **Gyre** | The spine grows into a wheel that rolls around the teammate's head. |
| **Brood** | A hollow shell, carried by small creatures that rebuild the teammate wrongly. |
| **Sump** | The teammate leaks and sinks, and something without legs stands up out of the pool. |
| **Knell** | A bell of bone and skin on three thin legs. The teammate hangs inside and is the clapper. |
| **Peel** | The smile goes all the way round and down, until the body is one long spring. |
| **Tallow** | Burns down like a candle, very slowly, and still talks. |
| **Nestling** | Opens like a nesting doll. There is one more inside, and one more. |

## How the voice works

1. **Recording.** While you play a level, your game cuts what you say into phrases of up to 7 seconds. It uses the microphone sound the game itself transmits.
   Noisy phrases are left out, and so is everything dead players say.
2. **The situation.** With each phrase it notes what happened in the 4 seconds before, meanwhile, and in the 4 seconds after: being hurt, a monster and which one,
   something valuable picked up, carried or broken and what it was, a teammate who arrived, left, died or is low on health, being alone, somebody talking, running, crouching, light off,
   the truck, an extraction point. It also notes whether you shouted, and who was close enough to hear you.
3. **Choosing.** When a mimic wants to say something, the host compares its situation with those of all phrases of the player it looks like, and takes one of the best.
   - What you shouted when something hit you comes back when somebody hits the mimic. What you said about one kind of monster comes back near that kind.
   - When you talk to it, it says something short that was once said in reply.
   - Out of sight it calls with words that were said alone, best those that somebody answered.
   - **When nothing fits, it keeps quiet.**
   - It does not use a phrase within 45 seconds, repeats none within 10 minutes, and avoids phrases that somebody near has heard in the last 5 minutes.
4. **Playing.** Everybody near hears it, also the player it belongs to. What a microphone picks up while a mimic is talking is not kept as a new phrase.

There is no speech recognition and no language model. The mimic does not understand words, so it cannot follow orders, and now and then an answer is odd.
At the start of a match it has little to say. It says more the more you talk.

## How the mimic behaves

- **Disguise.** It copies a player who is far away or dead. If that player comes close, it walks off and takes another look when nobody can see it.
- **Groups.** The first time a mimic sees two players next to each other, it runs away. After that it comes back and no longer minds the others:
  it also attacks when you are together. It comes back with the look and the voice of one of the two it ran from.
- **Finding out.** Hit somebody you do not trust with a weapon, a shot or a thrown object. A mimic drops its disguise at once, without the usual warning.
  Something of medium or heavy weight also knocks it down for a moment, in disguise and as a monster.
  What a hit does to a real friend is up to the game. The mod does not change it.
- **At the truck.** Rarely (`TruckChance`, 10 %) a disguised mimic waits at the truck when everything is collected, as if it wanted to go home, too.
- **Orbs.** A dead mimic was a monster and a robot, so it leaves two of the game's orbs: that of a medium monster and that of a small one.
- **Acting.** It keeps a player company, carries light valuables, jumps, rarely crouches, now and then crawls under a table, hides from monsters and
  switches its flashlight. It asks one player to come along or goes ahead and calls. These are fixed rules.
- **Calling unseen.** Now and then it calls from behind a wall or a door, or beyond the fog, with its light off. It attacks when one player comes to the voice alone, or anybody after it has run from a group once.
- **Last words.** It transforms after 20 seconds next to a player (`TransformAfter`). Before that it stands still for some seconds while its voice sinks and crackles.
  That is the time to run.
- **After that.** The monster goes on with the same voice, and more often, as it has nothing to hide: that player's screams while it hunts and strikes, and what they said
  when they were lost or hurt while it walks around and lures you. Sometimes the voice sounds right, sometimes it does not. Here any phrase is better than silence.
- **Body.** The mod builds the mimic's body from one of the game's own enemies as it is installed on your PC. No game files are included here.

## Install

**Everybody in the room** installs BorrowMimic with a mod manager. It brings BepInExPack and [REPOLib](https://thunderstore.io/c/repo/p/Zehs/REPOLib/) along.
All players need the same version. The first time, a question in the main menu asks whether the mimic may use your voice.

Settings are in `BepInEx/config/asilfurkan.BorrowMimic.cfg`. The host's values count for the whole room. The most important ones:

| Setting | Default | What it does |
|---|---|---|
| `FirstLevel` | on | The first level of a run always has a mimic. |
| `SpawnRate` | 100 % | How often a mimic comes otherwise, compared with any other big monster. It does not matter which of the thirteen it will become. |
| `TruckChance` | 10 % | How often a disguised mimic waits at the truck at the end of a level. |
| `MonsterDamage` | 100 % | Damage of the monster to players. |
| `Health` | 350 | Health of the mimic. |
| `TransformAfter` | 20 s | How long it stays next to players in disguise before it transforms. |

`ShareMyVoice`, `TalkIntervalMin`, `TalkIntervalMax` and `VoiceVolume` are not shared: each player has their own, and the host's intervals count for the mimic.

### Mac (Apple silicon, CrossOver)

1. Install BorrowMimic with r2modman inside the CrossOver bottle, as on Windows. It is the same package.
2. In CrossOver select the bottle, open *Wine Configuration*, tab *Libraries*, type `winhttp`, press *Add*, then *Apply*. Without this the game starts without any mods.
3. *System Settings > Privacy & Security > Microphone*: allow CrossOver.

Joining and hosting work the same way as on Windows. This has not been tried on a real Mac yet.

## Privacy

Your voice is personal. Tell the people you play with that this mod records them.

- Only your own microphone is used, only in a level, and only while the game itself would transmit it.
- Before you have answered the question in the main menu, nothing is recorded. `ShareMyVoice = false` keeps your voice out, also in the middle of a match:
  then everybody's game drops what it has of you.
- Phrases go to the players in your room through the game's own network connection, and nowhere else. A phrase is sent once, about 3 KB for each second.
  Players who join later get the earlier ones from the host.
- They stay in memory and are never written to disk. They are dropped when the match ends, when you leave, or when the player they belong to leaves.

## Build

    dotnet build src -c Release -o dist/build -p:RepoLibDll=<path to REPOLib.dll>
    dotnet run --project tests/Choice

Needs the .NET 8 SDK. Set `REPO_GAME_DIR` if the game is not in the default Steam folder. The second line tests the rules that choose a phrase.

## Licence

Copyright (C) 2026 asilfurkan

BorrowMimic is free software under the [GNU GPL, version 3](https://github.com/furkansariboga/BorrowMimic/blob/main/LICENSE) or later, with a permission to use it together with the game
([additional terms](https://github.com/furkansariboga/BorrowMimic/blob/main/ADDITIONAL-TERMS.md)). You may read, change and share it. Whoever shares a changed version must publish its source under the
same licence, keep the author's name and use another name for it.

- The monsters in `forms` (models, movements, textures and sounds) are original work, generated by [our own scripts](https://github.com/furkansariboga/mimic-monsters), and are under the same licence.
- The repository contains no game files, no files from other mods and no recordings of people.
- The idea of repeating real recordings at fitting moments is known from other games. No code, files or names of them are used.
- **AI disclosure:** the code, this text, the models, textures and sounds were made with the help of generative AI: Claude Code by Anthropic.
- Thanks to REPOLib by Zehs, BepInEx and HarmonyX.
