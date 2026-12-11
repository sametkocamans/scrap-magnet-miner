<p align="center">
  <img src="media/icon.jpg" width="128" alt="Scrap: Magnet Miner icon">
</p>

<h1 align="center">Scrap: Magnet Miner</h1>

<p align="center">
  3D arcade-idle tycoon game for iOS and Android<br>
  <b>Unity 6 (URP) · C# · PrimeTween · New Input System</b><br>
  <i>Status: in App Store review</i>
</p>

---

Pull ore with a magnet, stack it on your back, grind it for cash, and grow a small scrap yard into a full mining operation with hired crews, factories and new areas.

<p align="center">
  <img src="media/magnet_mining.jpg" width="49%">
  <img src="media/grinder_crews.jpg" width="49%">
</p>

## Features

- **Core loop:** joystick movement → magnet pulls ore → ore stacks on the player's back → deliver to the Grinder → coins → upgrades and new areas
- **Worker crews** that mine and deliver on their own, including **offline earnings**
- **Upgrade trees** for the player, grinder, drone and crews
- **Combo system** that rewards consecutive deliveries with a coin multiplier
- **Prestige ("Ascend")** that grants a permanent multiplier without resetting progress
- Three unlockable mining areas, factories and crafting
- Daily quests, 25 achievements and an online all-time / weekly leaderboard
- Rewarded ads, in-app purchases and multi-language support

<p align="center">
  <img src="media/upgrades.jpg" width="32%">
  <img src="media/prestige.jpg" width="32%">
  <img src="media/leaderboard.jpg" width="32%">
</p>

## Architecture highlights

- **Service locator instead of singletons.** Systems register themselves in `Awake` and consumers resolve them with `Services.WhenAvailable<T>(callback)`, so there are no `GameObject.Find` calls and no assumptions about initialization order. → [`Core/Services.cs`](Scripts/Core/Services.cs)
- **Event-driven communication.** Gameplay systems talk through a static `GameEvents` hub; every subscription happens in `OnEnable` and is removed in `OnDisable`. → [`Core/GameEvents.cs`](Scripts/Core/GameEvents.cs)
- **One place for multipliers.** Prestige and IAP multipliers are applied in a single method, `EconomyManager.AddCoins`, which keeps the economy predictable and easy to balance. → [`Economy/EconomyManager.cs`](Scripts/Economy/EconomyManager.cs)
- **Designed pacing.** Area prices are derived from a progression model (a continuously playing new player reaches the last gate in about 24 hours). The prestige multiplier is additive (`1 + 0.5N`) after an exponential version was found to break the economy. → [`Progression/PrestigeService.cs`](Scripts/Progression/PrestigeService.cs)
- **Versioned save system.** `JsonUtility`-based save data with debounced writes, instant saves on pause/quit and a migrator that upgrades older save versions step by step. → [`Save/SaveService.cs`](Scripts/Save/SaveService.cs), [`Save/SaveMigrator.cs`](Scripts/Save/SaveMigrator.cs)
- **Worker AI and economy.** Crew members run a small state machine between ore and grinder, and each zone's offline rate is calibrated to the real NPC loop. → [`Workers/WorkerService.cs`](Scripts/Workers/WorkerService.cs), [`Workers/WorkerAgent.cs`](Scripts/Workers/WorkerAgent.cs)
- **Object pooling** for ore to keep allocations and GC spikes down on mobile. → [`Ore/OrePoolService.cs`](Scripts/Ore/OrePoolService.cs)

## About this repository

This repository is a **portfolio showcase**. It contains a selection of the game's C# scripts so the architecture and code style can be reviewed. The full Unity project, art assets and store configuration are kept private.

| Folder | Contents |
|---|---|
| `Scripts/Core` | Service locator, global game events |
| `Scripts/Economy` | Coin economy and multipliers |
| `Scripts/Progression` | Prestige and combo systems |
| `Scripts/Workers` | Crew AI and worker zones |
| `Scripts/Buildings` | Grinder machine |
| `Scripts/Ore` | Ore object pooling |
| `Scripts/Save` | Save service and save-version migration |

## Author

**Samet Kocaman** — Software Engineering student and Unity game developer
[LinkedIn](https://www.linkedin.com/in/sametkocaman) · skocaman637@gmail.com

© 2026 Samet Kocaman. All rights reserved. The code is shared for viewing purposes only.
