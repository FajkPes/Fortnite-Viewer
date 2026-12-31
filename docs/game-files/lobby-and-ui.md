# Lobby, Frontend, UI & Localization

> **Version note:** `Season44_BRLobby` and `UI/IngameMap/Vega` are **`v44.10`**-specific (`++Fortnite+Release-44.10`, `UE 6.0.0`). Older backup **`v43.10`** (`Delilah`) uses its own Season 43 lobby/UI plugin and slightly different widget/backplate layout (notice legacy `Season4300` meshes still kept under `Environments/FrontEnd/BackPlates/Meshes/`!).

## 1. Core Frontend & Lobby Maps (`FortniteGame/Content/Maps/`)
| Map / Asset | Purpose |
|---|---|
| `Maps/Frontend.umap` | Entry Frontend map (paired with `Frontend_BuiltData.uasset`). |
| `Maps/UI/Frontend_Lobby_Default.umap` | Primary BR lobby scene (paired with `_BuiltData`). |
| `Maps/UI/Frontend_Lobby_Background.umap` | 3D background stage loaded behind the lobby squad. |
| `Maps/UI/Frontend_Lobby_Layout2.umap` | Alternate squad/UI camera layout map. |
| `Maps/UI/Frontend_BG_Main.umap` | Main shared Frontend background level. |
| `Maps/UI/Frontend_BattlePass.umap` | Battle Pass inspection room/backdrop. |
| `Maps/FrontEnd/Maps/FrontEndStore.umap` | Store / Item Shop backdrop map. |
| `Maps/UI/FrontendBackgroundData` / `FrontendFXData` | Data assets wiring active seasonal lobby background & VFX. |
| `Maps/FrontEnd/BPI_CustomLobbyActorSignal` | Blueprint interface triggering lobby stage events. |
| `Maps/WorldLighting.umap` / `WorldLightingMenu.umap` | Shared menu lighting reference levels. |

## 2. Current Season 44 Lobby Plugin (`FortniteGame/Plugins/Season44_BRLobby/` — `424` files)
> **Path trap:** Direct game plugin under `FortniteGame/Plugins/` — **NOT** under `GameFeatures/`!

| Subfolder / Asset | Files | Contents |
|---|---:|---|
| `Content/` (root) | `14` | **`BP_Season4400Lobby`** (main lobby actor), `SampleBackground`, `M_BackPlateTestS44`, `M_Proc_Cliff_Snow`, `Starfield_04*` lighting LUTs. |
| `Content/InfinityBackplateV8/` | `7` | Active backplate: `M_S44_InfinityBackplateV8`, `MI_S44_InfinityBackplateV8(_Opaque)`, `Functions/` (`MF_S44_AnalyticFlowV8`, `MF_S44_FlowBlendContrastPreserveV8`, `MF_S44_InfinityPlateUV`, `MF_S44_StarSparkleV8`). *(Older iterations `V2`, `V5`, `V6` sit beside it.)* |
| `Content/CurvedFloor/` | `1` | `MF_S44_FloorCurvature` (curves the lobby floor horizon). |
| `Content/FloorTextures/Stone|Slate/` | `18` | 4K PBR ground textures (`Stone_Floor_rmehlnp0_4K_*`, `Slate_Rock_sd4ifdca_4K_Normal`). |
| `Content/FogVolume/` | `11` | `SM_InfinityRibbon_DoubleWidth_1000tri`, `M_VolFog(_Inst)`, `M_JungleFog(_Inst)`, `M_Ribbon(_Inst)`, `M_Lumen8`, `infinity_ribbon_*_512x4096_RGBA`. |
| `Content/Starfields/` | `7` | `4096×4096` seamless starfield color, index, and soft-orb textures. |
| `Content/Winterfest4410/Props/` | `91` | Seasonal Winterfest props (`Gingerbread_Man_Standing`, `SM_Quest_SnowmanFishstick_A`, `S_Snowflake_Ornament_01`, `Prop_Lawn_Ornament_Gnome_02`). |
| `Content/Winterfest4410/Sprites/` | `249` | Animated Winterfest creatures (`Meshes/`, `Skeleton/`, `Animations/` — e.g. `Sprite_Snowman_Creature`, `Sprite_Durr_Creature`). |

## 3. Shared Frontend Environments (`FortniteGame/Content/Environments/FrontEnd/` — `450` files)
- `Blueprints/ItemPreview/` (`48` + `RocketPass(15)`, `Materials(10)`, `VaultWorldTransitions(7)`, `CharIntro(2)`): `ItemOnPawnPreview_CharIntro` handles outfit/emote preview staging.
- `BackPlates/` (`Materials(25)`, `Textures(21)`, `Meshes(6)` + `Meshes/Season4300(3)`, `Textures/Delulu(6)`, `UITakeovers(4)`): `SM_FrontendBackPlate_Floor`, `M_BackPlate_Floor`, `M_LobbyFogCard_Season5/6`.
- `Sequences/`: `LS_Camera_Lobby_NewBR_Creative_Activation_44` (lobby camera sequence).
- `FX/` (`19` + `Cozy(14)` + `Cozy/Meshes(16)`): `NS_Cozy_Fuse`, `NS_Upward_Air`, `P_FE_Smoke`, `M_LobbyFlares`.
- `Misc/`: `HalloweenLobbyLUT`, `ScreenSpaceGradient`, `M_UnlitBackground`.
- Also check `GameFeatures/WinterfestFrontend/` (`1,132` files) and `GameFeatures/OfferCatalog/` (`15,470` Item Shop display assets).

## 4. Core UI & HUD Directories
| Location | Files | Notes |
|---|---:|---|
| `FortniteGame/Plugins/FortUILibrary/` | `2,882` | Shared CommonUI widget library, icons, styles. |
| `FortniteGame/Plugins/GameFeatures/FortniteCoreUI/` | `2,267` | Core UI (`UI(1,082)`, `Frontend(366)`, `HUD(254)`, `Athena(155)`). |
| `FortniteGame/Plugins/GameFeatures/QuestDisplayData/` | `9,273` | Quest UI icons & definitions (Battle Pass, Companions, Reload, Creative). |
| `FortniteGame/Content/UI/Foundation/` | `2,347` | Foundation `Textures(1,755)`, `Materials(113)`, `Items(66)`, `Environment(52)`, `Modals(46)`. |
| `FortniteGame/Content/Athena/HUD/` | `2,450` | `Bacchus(300)` (mobile), `LTM(264)`, `Art(253)`, `Materials(234)`, `Atlas(164)`, `Inventory(100)`, `MiniMap(79)`, `reticles(56)`. |
| `FortniteGame/Content/Athena/UI/` | `1,362` | `InGame(891)`, `Frontend(148)`, `Challenges(141)`. |
| `FortniteGame/Content/UI/FrontEnd/` | `589` | `ItemShop(67)`, top/bottom bars, hero loadout, inspect. |
| `FortniteGame/Content/UI/InGame/HUD/` | `98` | Shared in-game HUD widgets. |
| `FortniteGame/Content/UI/IngameMap/Vega/` | `25` | Current Chapter 8 minimap / POI map assets. |
| `FortniteGame/Content/FrontEnd/Store/` | `151` | Store pinata / card textures & shaders. |
| `FortniteGame/Content/Sounds/Fort_UI_Sounds/` | `1,401` | UI clicks, tabs, level-up, shop SFX (`FrontEnd(538)`). |

## 5. Localization (`.locres` — `23,893` files!)
- Game strings live in `.locres` files across `Content/Localization/` and plugin `L10N/<lang>/` folders (e.g. `SaveTheWorld/L10N(254,150)`, `CosmeticCompanions/L10N(7,368)`, `SquareClubMapContent/L10N(7,704)`).
- Localized texture overrides (posters/signs) live under `FortniteGame/Content/L10N/<lang>/...` (e.g. `es`, `pt-BR`).

## Quick Search Commands
```powershell
.\scripts\vfs-query.ps1 -Tree "FortniteGame/Plugins/Season44_BRLobby" -Depth 3
.\scripts\vfs-query.ps1 -Tree "FortniteGame/Content/Maps" -Depth 3
.\scripts\vfs-query.ps1 -Search "LoadingScreen" -Class ui -Limit 30
```
