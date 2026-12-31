# Cosmetics, Characters & Animations

## Primary Cosmetics Plugin: `BRCosmetics` (`660,769` files!)
Path: `FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/`
| Subfolder | Files | Contents |
|---|---:|---|
| `Characters/` | `262,254` | Outfit meshes, materials, textures, `CharacterParts` (Head, Body, Hat, FaceAcc). |
| `Sounds/` | `85,379` | Emote music, glider audio, pickaxe swings, lobby SFX. |
| `Weapons/` | `78,092` | Pickaxes (`FORT_Melee`) and Weapon Wraps (`WeaponSkins/Wraps/`). |
| `Accessories/` | `67,099` | Back Blings, Capes, Hats, Contrails. |
| `Animation/` | `55,468` | Emote `UAnimSequence` / `UAnimMontage`, lobby poses, facial anims. |
| `Athena/Items/Cosmetics/` | — | Definitions (`LSID_*` LoadingScreens, `Contrail_*`, `CID_*`, `Character_*`, `BID_*`, `EID_*`). |

## Other Dedicated Cosmetic Plugins
| Plugin | Files | Contents |
|---|---:|---|
| `VehicleCosmetics/` | `47,699` | Car `Bodies(16,668)`, `Wheels(13,182)`, `Mutable(10,377)`, `UI(4,569)`, `Boosts(1,398)`. |
| `CosmeticCompanions/` | `41,133` | Sidekick / Companion pets (`Assets(31,163)`, `FX(1,110)`, `UI(1,094)`). |
| `CosmeticShoes/` | `8,141` | Kicks / Shoes (`Assets(8,132)`, `LockerCategoryConfig`). |
| `DefaultCosmeticsAthena/` | `781` | Default BR skins (`Characters(717)`). |
| `BeanstalkLevel_Composition/` | `790` | Fall Guys "Bean" cosmetic setup assets. |
| `MetaHumanUEFN/` | `876` | Shared MetaHuman Female (`414`) / Male (`413`) rigs & face controls. |

## Core Shared Character & Animation Folders (`FortniteGame/Content/`)
| Folder | Files | Contents |
|---|---:|---|
| `Characters/Player/` | `22,199` | Base Male (`5,983`) / Female (`5,149`) skeletons, body meshes, `BlendMasks`, `AnimationBlueprints`. |
| `Animation/Game/` | `10,080` | `MainPlayer(7,217)`, `MainPlayerFN(1,726)`, `Pets(713)`, `Enemies(113)`, `Vehicles(110)`. |
| `Accessories/FORT_Backpacks/` | `2,467` | Legacy & STW backpacks (`SK_*`). |
| `Animation/Props/` | `1,699` | Animated emote/gadget props (tablets, juggling balls, etc.). |
| `Accessories/Hats/` | `1,039` | Legacy hats & head accessories. |
| `Characters/Enemies/` | `557` | Husks, Flingers, Deimos, Cattus rigs. |
| `Characters/CharacterColorSwatches/` | `203` | Skin (`128`), TeamIdentification (`55`), hair & misc color swatches. |
| `Accessories/FORT_Capes/` | `187` | Capes & cloth physics assets. |
| `Athena/Heroes/` | `165` | Hero parts & morph data assets (`Character_*_MatDA`). |

## Naming Rules & Lookup Tips
- **Modern Outfits:** `Character_<Codename>` (`2,951` files in VFS, e.g. `Athena/Items/Cosmetics/Characters/Character_CasualCherie.uasset`).
- **Legacy Outfits:** `CID_<ID>_Athena_Commando_...` (`2,271` total incl. STW heroes).
- **CharacterParts:** Male/Female Head, Body, Hat, FaceAcc assembled via `CP_*` assets + `BodySockets` (`ModelPreviewWindowModel.CharacterAndAnimation.cs`).
- **Physics & Ragdolls:** `PA_*` (`3,930` assets) paired with `SK_*` (`4,075`).

## Quick Search Commands
```powershell
.\scripts\find-asset.ps1 -Plugin "BRCosmetics" -Query "HolidayTree" -Class material
.\scripts\find-asset.ps1 -Plugin "VehicleCosmetics" -Path "FortniteGame/Plugins/GameFeatures/VehicleCosmetics/Content/Bodies" -Depth 1
.\scripts\find-asset.ps1 -Query "Character_" -Class cosmetic -Limit 40
```
