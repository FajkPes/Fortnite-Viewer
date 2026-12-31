# Fortnite Game-Files Atlas (`pak-catalog` Snapshot)

## Tracked Fortnite Builds & Version Differences
| Build | Branch / Engine | Map / Season | Status | Key Differences |
|---|---|---|---|---|
| **`v44.10`** *(active)* | `++Fortnite+Release-44.10` · `UE 6.0.0` · `CL 61568780` | `Vega_Terrain` (Ch8) / `Season44_BRLobby` | Live scan (`3,069,085` files, `1,331` plugins) | Full `Vega_Map` + `Vega` + `BrightCalm/EDL`, `VegaVista`, `ContinentalClouds_v2`, `Winterfest4410`, cooked MetaSound/SoundWave (`.bnk = 0`). |
| **`v43.10`** *(older backup)* | Older release branch & engine generation | **`Delilah`** (`Scene.ActiveIsDelilahMap`) | Backup profile on user disk | Different map plugins, older Lobby/UI structure, and older VFX/Niagara layout. Always check active profile paths before assuming `v44.10` locations exist! |

> **Live VFS Stats (`v44.10`)** (generated `2026-12-25` by `scripts/update-pak-catalog.ps1`):
> - **Total VFS files:** `3,069,085` (`MountedVfs=164`, `UnloadedVfs=147`)
> - **`.uasset`:** `2,042,580` · **`.umap`:** `46,846` · **`.ubulk`:** `745,978` · **`.locres`:** `23,893`
> - **GameFeature plugins:** `1,331` (`2,454,443` files — **80%** of the entire game!)
> - **Interactive Browser & Instant AI Search:** launch `Start VfsExplorer.bat` or run `scripts/vfs-query.ps1` (reads compressed zero-data `vfs_index.txt.gz`, 0 disk writes!).

## Domain Files (Read Only What You Need)
| File | Covers |
|---|---|
| **[asset-relationships.md](asset-relationships.md)** | **Visual map + cheat-sheet:** Map/Lobby graphs, Actor→Material→Texture chain, suffixes, naming rules, UE5 parity roadmap. |
| **[maps-and-world.md](maps-and-world.md)** | World Partition `.umap` cells, HLODs, `ALandscapeProxy` vs `MeshPartition`, background/Vista, clouds, trees, `WaterBody`, `TODM`. |
| **[cosmetics-and-characters.md](cosmetics-and-characters.md)** | Outfits, `CharacterParts`, Backpacks, Hats, Capes, Shoes/Kicks, Companions, VehicleCosmetics, Animations & Emotes. |
| **[lobby-and-ui.md](lobby-and-ui.md)** | Frontend/Lobby maps (`Season44_BRLobby`), `UI/`, `Athena/UI`, `Athena/HUD`, `FortUILibrary`, ItemShop, LoadingScreens, `.locres`. |
| **[gameplay-items-weapons.md](gameplay-items-weapons.md)** | Weapons, Consumables, Traps, Gadgets, Vehicles/Valet, Creative/UEFN, AI/NPCs, Abilities, `DataTables` & `CurveTables`. |
| **[vfx-materials-audio.md](vfx-materials-audio.md)** | Niagara (`NS_`/`NE_`), `Effects/Fort_Effects`, master materials, `MaterialFunctions`, `ImpostorBaker`, Sounds & MetaSounds. |
| **[gamefeatures-plugins.md](gamefeatures-plugins.md)** | How `/PluginName/...` maps to `FortniteGame/Plugins/GameFeatures/*` + top plugins across all 14 categories. |

## Top Mount Roots
| VFS Mount Root | Files | Notes |
|---|---:|---|
| `FortniteGame/Plugins/GameFeatures` | `2,454,443` | 1,331 modular plugins (maps, cosmetics, LEGO, weapons, UI, events). |
| `FortniteGame/Content` | `379,380` | Core game assets (shared envs, characters, UI, audio, effects). |
| `FortniteGame/VKTemplates` | `197,851` | UEFN/Creative starter templates & demo assets. |
| `Engine/Content` | `15,340` | Unreal Engine defaults, fonts, grid, base shaders. |
| `Engine/Plugins/Experimental` | `3,757` | Experimental UE plugins. |
| `FortniteGame/Plugins/FortUILibrary` | `2,882` | Shared UI widgets/styles/icons. |
| `Engine/Plugins/FX` | `1,853` | Niagara core engine modules & materials. |
| `Engine/Plugins/Runtime` | `1,797` | Engine runtime plugins. |
| `FortniteGame/Plugins/ContentLibraries` | `871` | Shared content libraries. |
| `FortniteGame/Plugins/FortWater` | `699` | Water shader/mesh system plugin. |
| `FortniteGame/Plugins/Season44_BRLobby` | `424` | Current Battle Royale lobby stage/assets. |
| `FortniteGame/Plugins/FortMetasound` | `184` | MetaSound graph utilities. |

## Asset Prefix Cheat-Sheet (Live VFS Counts)
| Prefix | Count | Meaning / Typical Class |
|---|---:|---|
| `T_` | `284,263` | `UTexture2D` (Diffuse `_D`, Normal `_N`, Specular/SMR/ORM `_S`/`_ORM`, Mask `_M`). |
| `MI_` | `84,955` | `UMaterialInstanceConstant` (overrides parent switches/vectors/textures). |
| `SM_` | `66,725` | `UStaticMesh` (props, walls, rocks, trees, HLODs, scatter). |
| `M_` | `66,208` | `UMaterial` master shader (e.g. `M_4Layer`, `M_Apollo_Tree_Master`). |
| `BP_` | `55,609` | `UBlueprintGeneratedClass` (actors, buildings, traps, vehicles, props). |
| `Pickaxe_` | `22,978` | Pickaxe items, audio, VFX, definitions. |
| `NS_` | `19,357` | `UNiagaraSystem` particle effect system. |
| `TD_` | `15,292` | `UBuildingTextureData` (wall/floor material & tint override presets). |
| `SC_` | `11,984` | `USoundCue` audio cue graph. |
| `WID_` | `8,911` | `UFortWeaponItemDefinition` (weapons & consumables). |
| `MF_` | `6,915` | `UMaterialFunction` (shared shader subgraphs). |
| `Glider_` | `4,800` | Glider assets, audio, definitions. |
| `DA_` | `4,499` | `UDataAsset` (configuration, variation groups, playlists). |
| `WBP_` | `4,323` | `UWidgetBlueprintGeneratedClass` (UMG UI widgets). |
| `SK_` | `4,075` | `USkeletalMesh` (characters, weapons, vehicles, animals). |
| `PA_` | `3,930` | `UPhysicsAsset` (ragdoll/cloth/physics bodies). |
| `Character_` | `2,951` | Modern Outfit item definitions (`AthenaCharacterItemDefinition`). |
| `DT_` | `2,695` | `UDataTable` (row-keyed game config tables). |
| `EID_` | `2,562` | Emote definitions & sounds (`AthenaDanceItemDefinition`). |
| `CID_` | `2,271` | Legacy Outfit/Hero definitions. |
| `AS_` / `AM_` | `1,942` / `1,820` | `UAnimSequence` / `UAnimMontage`. |
| `Wrap_` | `1,305` | Weapon wrap textures/materials. |
| `BID_` | `1,278` | Back bling item definitions. |
| `UI_` | `1,013` | UI audio cues & HUD assets. |
| `BGA_` / `BSG_` | `819` / `759` | Building Gameplay Actors / Building Static Geometry (`MegaWall`, monuments). |
| `CT_` | `480` | `UCurveTable` (balance/scaling curves). |
| `LSID_` | `463` | Loading screen definitions. |
| `MPC_` | `180` | `UMaterialParameterCollection` (global shader params). |
| `Contrail_` | `174` | Skydiving contrails. |
| `LGT_` | `78` | `ULandscapeGrassType` (real terrain scatter definitions). |
| `NE_` | `55` | `UNiagaraEmitter` (reusable emitter template). |
| `SKEL_` | `14` | Baked skeleton assets. |
