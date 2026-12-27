# Changelog

## 0.3.1

- The README and the mod file name the AI tool that was used, as Thunderstore asks for. Nothing in the game changed; it works together with 0.3.0.

## 0.3.0

- Mimics are rarer. The first level of a run always has one (`FirstLevel`). On later levels the game draws it with the same chance as any other big monster. `LevelChance` is gone.
- The first time a mimic sees two players next to each other, it runs away. After that it also attacks when players are together.
- It comes back with the look and the voice of one of the two it ran from.
- A mimic that a player hits drops its disguise at once. What hits do to real players is unchanged.
- Medium and heavy objects and weapons knock the mimic down for a moment, in disguise and as a monster. Light objects do not.
- Everybody near hears the mimic, also the player whose voice it uses. A microphone that picks it up from the loudspeakers does not add new phrases.
- Fixed: when the game took a transformed monster away, its body, movement and sound stayed behind.
- A mimic whose body hangs on an edge, such as the side of the truck's ramp, hops free instead of walking on the spot.
- Rarely (`TruckChance`, 10 %) a disguised mimic waits at the truck at the end of a level.
- A dead mimic leaves two orbs: that of a medium monster and that of a small one, instead of one big one.
- New settings `SpawnRate` and `MonsterDamage`. The host's values count for the whole room.

## 0.2.0

- Eight new monsters: Glove, Gyre, Brood, Sump, Knell, Peel, Tallow and Nestling. There are thirteen now.
- A crouching mimic stands up before it changes, so no part of the teammate is missing.
- Everybody in the room needs this version.

## 0.1.1

- Own icon. Nothing else changed.

## 0.1.0

- First version: the disguised teammate that repeats what the players really said, chosen by situation, also after it has become a monster, and five monsters (Harrow, Stilts, Snapjaw, Lure, Choir).
