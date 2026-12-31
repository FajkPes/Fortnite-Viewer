# Gameplay, Items, Weapons, Vehicles & DataTables

## Core Content Folders (`FortniteGame/Content/`)
| Folder | Files | Contents |
|---|---:|---|
| `Athena/Items/` | `5,978` | `Consumables(1,572)`, `Gameplay(747)`, `Weapons(708)`, `SpyTech(481)`, `ForagedItems(300)`, `Traps(239)`, `Accolades(217)`. |
| `Gadgets/Assets/` | `5,129` | Active gadgets, projectiles, shields, teleporters. |
| `Weapons/FORT_Melee/` | `3,453` | Melee weapons & pickaxe shared meshes/VFX. |
| `Weapons/WeaponSkins/` | `1,366` | Shared wrap templates (`MI_WeaponWrap_*`). |
| `Weapons/FORT_Rifles/` | `978` | Rifles & assault weapon meshes/textures. |
| `Weapons/FORT_Pistols/` | `716` | Pistols & revolvers. |
| `Weapons/FORT_TRAPS/` | `459` | Placeable traps. |
| `Weapons/FORT_Shotguns/` | `454` | Shotguns. |
| `Weapons/FORT_RocketLaunchers/` | `305` | Launchers. |
| `Weapons/FORT_Sniper/` / `FORT_Crossbows/` | `299` / `297` | Snipers & bows. |
| `Athena/Aircraft/` | `2,617` | Battle Bus variants (`MI_Athena_Bus_*`). |
| `Athena/DrivableVehicles/` | `1,029` | Legacy BR vehicles, turrets, configs (`VID_*`). |
| `Vehicles/FORT_Vehicles_01/` | `654` | Shared vehicle materials (`219`), textures, chassis. |
| `Athena/AI/` | `746` | `Phoebe(274)` bots, `NPCs(178)`, EnvQueries, abilities. |
| `Abilities/Player/` | `245` | GameplayAbilities & GameplayEffects (`GE_*`, `GAT_*`). |
| `Athena/Playlists/` | `527` | Playlist overrides & LTM game data. |
| `Creative/Devices/` | `3,473` | Creative/UEFN devices & macros (`Common(324)`). |
| `Creative/Sets/` & `BuildingActors/` | `3,207` / `1,679` | Prop sets (`PropSets(852)`), city/castle/military sets. |

## Major Gameplay Plugins (`FortniteGame/Plugins/GameFeatures/`)
| Category / Plugin | Files | Notes |
|---|---:|---|
| `Valet` | `1,377` | Drivable cars (`SportsCar(145)`, `Pickup_Truck(122)`, `Semi_Truck(100)`, `EDL(214)`). |
| `VehicleAudio` | `4,013` | `EngineAudio(2,124)`, `Boosts(1,383)`. |
| `WeaponMods` | `854` | Weapon attachments, optics, reticles, DataTables. |
| `SharedWeaponAnims` | `1,929` | `Animation(739)`, `Poses(423)`, `ChooserTables(229)`. |
| `MusterCoreWeapons`, `PaprikaCoreWeapons`, `WildEstateWeapons`, `FirePetalWeaponGameplay`, `TurtlePecanWeaponGameplay` | `1.4k–2.8k` ea. | Seasonal weapon packs (BR chapters). |
| `NPCLibrary` | `5,112` | `NPCs(3,995)`, `Abilities(230)`, `Audio(217)`, `DataTables(91)`. |
| `Lager` | `1,127` | Living-world wildlife/NPC spawners & `DataTables(60)`. |
| `Irwin` | `4,315` | Wildlife AI (`1,010`) & sounds (`3,193`). |
| `CreativeCoreDevices` | `1,074` | UEFN core devices & experience settings. |
| `FNGameplayCues` | `6,118` | Shared GameplayCue SFX/VFX (`Sounds(2,709)`, `Athena(2,611)`, `Effects(405)`). |
| `SpriteLibrary_CH7S3/S4/MS/Ch8S1` | `2.1k–7.2k` ea. | Seasonal Sprite/Augment definitions & UI. |

## DataTables & CurveTables
- **`DT_*` (`2,695` files)** & **`CT_*` (`480` files)** live inside each feature's `DataTables/` folder (e.g. `NPCLibrary/DataTables`, `Lager/DataTables`, `BrightCalm/DataTables`).
- Inspect rows directly without opening Blender/UE:
  ```powershell
  .\scripts\inspect-assets.ps1 -Assets "DT_JunoCaveShells_Rift" -OutName dt_sample.txt
  ```
