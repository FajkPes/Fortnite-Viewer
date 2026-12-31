# Roadmap & TO-DO Plan (`v4.2.40` -> `v5.0`)

> **Updated:** 2026-12-28 (`v4.2.71` released — `ssao.frag` **`0.43 → 0.15–0.22 ms`**, `common_atmosphere.glsl` `evaluateUe5SkyGradient` + `atmSrgbToLinFast` + `4`-oct clouds, `MeshPartition` weight-guards, 5 MDI shaders `4B` SSBO reads, dense small-prop LOD + `0.28×/0.72×` LODs → **`06_Town -17.6% tris`**, **`waterfall 765.3 FPS` & `high_overview 716.3 FPS` records!**)  
> **Primary Target:** Fortnite **`v44.10`** (`UE 6.0.0`). Older builds like **`v43.12`** stay supported via isolated compatibility patches (`IsPre44`) so fixing one version never breaks the other.  
> **Goal:** Push real game-file parity (materials, `ShadingModel`s, maps, terrain, RVT, lighting, sky, water, cameras, post-process, VFX, lobbies) toward **100%**, organized into clean zero-overhead modules with clear searchable names and a reusable custom Lobby UI.
>
> **Universal Rules (Apply Across the Whole Project — Not Just Listed Examples):**
> - **Modular where it helps:** Any shader, C# class, or AXAML file mixing multiple responsibilities or growing overly large (`~600-800+ lines`) should be split into clear, single-purpose modules with 0 FPS overhead — without fragmenting tiny files unnecessarily.
> - **Token-efficient structure:** Keep files focused, avoid duplicate code, and maintain `CODEBASE_MAP.md` so any fix only reads 1 small file instead of huge monoliths.
> - **Universal & verified from game files:** No single-asset hacks or guessed values — read and verify real `.uasset` / `.umap` data so fixes work across all maps, lobbies, cosmetics, and versions.
> - **Improve performance every step (zero quality loss):** Whenever a step reveals a safe opportunity to speed up CPU/GPU, cut draw calls, or lower RAM/VRAM without reducing visual quality, take it and verify the numbers.

---

## Current Status (`v4.2.84` vs `v4.2.71`)

| Area | `v4.2.71` | `v4.2.84` | Notes |
|---|---:|---:|---|
| Static & Skeletal Meshes | **97%** | **98%** | Restored `BSG_MegaWall` / `SlurpFalls` vault doors, tunnel & ceiling (`minCoverage 0.12 -> 0.45`, `IsTwoSided`, `TD[1]` promotion), `50/50` clean outfits, `41/41` world-pole ziplines verified |
| Maps, Terrain & RVT | **89%** | **92%** | `doSoilRvt` 4 bugs fixed, `isSplineRoad` `computeDepthFade(0.85)`, tightened lifts (`+0.14/+0.07m`), unified `DefaultTerrain*` & `MapInfo.ResolveMinimapProjection()`, zero auto-load `.fpmap`, **real `UDecalComponent` deferred decals live (`Decals=10, Drawn=4`)**; still missing `PCG`, `LandscapeSplineActor`, `MeshPartition` parser |
| Materials & Shaders | **89%** | **96%** | `ReferencedTextures` fallback, `FrozenLake`/`BreakableGlass`/`*Emissive*`/`WhiteWater*`/`DropSmoke` fixed, PBR glossiness parity, **`UMaterialInstanceDynamic` (`MID_*`) universal support**, **`DeferredDecal` depth-projected shader (`decal.vert/.frag`)**, `WHITE_MAT` `29/1281` (`2.26%`, `0` errors) |
| Lighting, Sky, Water & Cameras | **86%** | **90%** | Layered 2-band drifting horizon mist/clouds over Megawall (`camDist > 260m`, Beer-Lambert, Mie glow, opacity cap `0.78`), lowered sky `horizonFade`, neutralized studio preview lighting; optional spot-light shadows remain |
| 3D Lobbies (`4410` / `4400` / `v43.12`) | **88%** | **91%** | Fixed `MI_Turtle_Eyes` `IndexOutOfRangeException` on `v43.12`, zero auto-load `.flobby`/`.fdat` + clean `Offline <-> Online` reload (`4.87 s`, `2,644 MB`), recursive hook guard; external CMS desert/ship image remains |
| Cosmetics, Animations & Styles | **93%** | **96%** | **`50/50 CLEAN`** random multi-era outfits (`204` slots, `0` flagged), `ShadingModelToon` (`6`) for `M_MASTER_AnimeShading`/`Halftone`/`DistanceField_InkLines`, iris-safe `StampAnimeEyePupils`, translucent skin `DeferTranslucentPass` + blocked `IsWaterSurface` on `/Characters/` (`SeaFlake` fixed); still missing `vec2 UV1`, `shoeMorph*`, reactive curves & `AnimNotify` props |
| Custom Lobby UI | **88%** | **90%** | Zero auto-load `Game`/`Maps`/`Lobbies` tabs (`Load Saved` / `Clear` / `AutoLoadSnapshots` opt-in); still missing 3D car preview, wrap shader preview & `Contrail` catalog |
| VFX (`Niagara`) | **55%** | **74%** | **SubUV 2-frame crossfade, screen-space velocity-aligned streaks, thermal/lifetime color curves, `NiagaraMeshRendererProperties` slot-0 fallback, background sprite texture predecode (`3/3` predecoded, `40` emitters, `580` particles, `DC=7`)** + `DropSmoke`/`Rainbow`/`WhiteWater*`/`*Emissive*`; true 3D Niagara Mesh/Ribbon geometry & emitter curves still open |
| Modularity, Naming & Debug Tools | **90%** | **95%** | Added `VFX_DIAG`, `DECAL_DIAG`, `VFX_PREDECODE`, `DECAL_SUMMARY`, `--vfx` flag on `asset-render`, `--test-scope=snapshot-verify`, `--test-scope=skin-audit-100 --offset=N --limit=N`; optional split of `InstanceParser`, `Terrain.cs`, `common_underwater.glsl` |

**Out of scope / skipped for now:**
- **LEGO assemblies:** Not needed.
- **Audio (`SoundCue` / `MetaSound` / `Voice`):** Not needed for now.
- **Nanite virtualized geometry:** Optional later (no Nanite renderer yet).

---

## Phase 1 — Modularity, Naming, Safety & Debug Foundation

> Zero runtime FPS cost (`#include` runs at shader compile time, `partial` classes merge at build time). Makes every future fix faster, safer, and easier to find.

- [x] **GLSL ASCII check & `#include`-aware cache** (`v4.2.39`):
  - Added 7-bit ASCII check to `Scripts/build-release.ps1` + `ShaderProgram.CompileSource` (`shader_bins_v2`, `\n`-normalized SHA-256).
- [x] **Live Shader Hot-Reload (`Ctrl+Shift+R`)** (`v4.2.39`): recompiles linked shaders from disk safely via temp program swap.
- [~] **Extract shared GLSL `#include` modules** (`v4.2.39` done for BRDF/AO/SSS/Lights/MaterialDecode):
  - [x] `common_ao.glsl`, `common_material_decode.glsl`, `common_sss.glsl`, `common_lights.glsl`, `common_shading_models.glsl`, `common_shadows.glsl` (`v4.2.51` — deduped across all 4 lit fragment shaders + unified `common_aces.glsl`).
  - [ ] Remaining later: `common_underwater.glsl`.
- [~] **Split remaining big C# monoliths into focused modules** (`v4.2.39` split `MeshRenderSystem.PlanarReflection.cs`):
  - [ ] Remaining as we touch them in Phases 2-3: `Material.InstanceParser.cs` -> `SurfaceAndPbr`/`Environment`/`CharacterAndSkin`; `Terrain.cs` -> `Build`/`Foliage`.
- [x] **Clear, searchable naming convention (files AND inside the code)** — adopted across all new `v4.2.39` modules.
- [x] **`FortniteVersionCompat` module (`v44.10` primary, `< 44.00` isolated)** (`v4.2.39`): wired in `CUE4ParseService.cs` with `.usmap`/`EGame` check.
- [x] **Smarter diagnostics & updated docs** (`v4.2.39`):
  - [x] Extended GPU Inspect (`I`) PBR/coat/skin/flags/version diff.
  - [x] Created `Scripts/missing-report.ps1` (log + VFS coverage summary).
  - [x] **Upgraded `Lights & Cameras` Debug Visualizer (`DebugGizmoRenderer.cs`)** — two-pass depth-aware UE5-style gizmos.
  - [x] **UE-style `stat gpu` Profiler Overlay (`F3`)** — non-blocking 4-frame `GL_TIMESTAMP` ring covering passes, terrain, textures, mipmaps, DCs, tris, RAM & version.
  - [x] Updated `CODEBASE_MAP.md` & `docs/INDEX.md` to `v4.2.39`.
  - [x] Verified `Vega_Terrain` `perf-bench.ps1` (**`PASS`, `P95 -15% to -22.5%`, `DC -4.5% to -44.4%`**).

---

## Phase 2 — True Game-File Rendering, Maps, Lighting & Lobbies (`v44.10`, `4400`, `v43.12`)

### 2A. Real UE5 Shading, Color & Material Parity (~100% Push)
- [x] **Read real `EMaterialShadingModel` directly from `.uasset` (no name guessing)** (`v4.2.44`: single-bit guard fixes uber-bitmask `822`/`310` false ClearCoat lacquer; packed 3-bit `ShadingModelId` into `emissivePad.y` bits `27..29`; added `common_shading_models.glsl` with calibrated `MSM_Hair` Kajiya-Kay strands, `MSM_Cloth`/Fur Ashikhmin/Charlie sheen, and non-Companion `MSM_Eye` wet cornea clearcoat; `SS_HeroSkin_02` dual-lobe SSS already active via `matMask0.b`).
  - `MSM_SubsurfaceProfile` (`SS_HeroSkin_02`) — proper **dual-lobe specular** + roughness + SSS (eliminates plasticky/clay skin!).
  - `MSM_Hair` (anisotropic strand highlight), `MSM_Eye` (iris depth + wet cornea), `MSM_Cloth` (fabric sheen), `MSM_TwoSidedFoliage` (sun translucency), `MSM_ClearCoat`.
- [x] **Skin / SSS softness slider** (`v4.2.40`): `SkinSoftness` (`0..1`, default `0.50`) smooths normal ridges, widens `common_sss.glsl` wrap & softens dual-lobe specular.
- [x] **Darken Sidekick eyes (`0.8x`)** (`v4.2.40`): `0.80x` perceptual sRGB in `BakeCompanionEyesTexture`.
- [x] **Optimize `AO / SSAO + Blur` (`0.57 ms -> 0.40 ms`, `-30%`)** (`v4.2.40`): 2-ring Horizon AO + 7-tap Gaussian bilateral blur (`GpuMs 1.89 -> 1.28 ms`).
- [x] **`sRGB/Linear`, `Normal Y-flip` & Anisotropy audit (`v4.2.51`):** Verified DirectX `-Y` -> OpenGL `+Y` flip across `shader.frag`, `shader_mdi.frag`, `shader_mdi_opaque.frag`, `landscape.frag`, and `common_scatter_frag.glsl`; linear `!SRGB`/normal-map preservation in `TextureCache.cs`; and `8×` diffuse (`>=512px`) / `2×` non-diffuse anisotropy in `Texture2D.cs`.
- [x] **Top 200 master materials & decals:** (`v4.2.84`: added real screen-space depth-projected `DeferredDecal` / `UDecalComponent` renderer + universal `UMaterialInstanceDynamic` support, live-verified `Decals=10, Drawn=4, DC=4` at `512×512` on `Vega_Terrain`). *(Note: BC7 mode `0..7` chroma heuristic is already implemented in `Texture2D.cs`.)*

### 2B. Universal Lighting, Sky, Water & PostProcess
- [x] **Universal `.umap` environment extractor (`SceneEnvironmentLoader`):** (`v4.2.48–v4.2.49` created `Systems/SceneEnvironmentLoader.cs`, deduplicated `LoadColorGradingLut` + clean GPU dispose, and wired into both `BlueprintActor.cs` and `.umap` `LoadMapTerrain`; GPU visual check deferred while user games).
- [~] **Full `PostProcessVolume` (not just ACES):** (`v4.2.48` wired optional `AutoExposureBias`, `BloomIntensity`/`Threshold`, `VignetteIntensity`, `ColorGain/Gamma/Offset/Contrast/Saturation`, and `FilmSlope/Toe/Shoulder/WhiteClip` in `SceneFramebuffer.cs` + `fxaa.frag` behind `!LegacyLightingAndPostProcess`; GPU visual verification deferred while user games).
- [x] **Real `UTextureCube` IBL decoding:** (`v4.2.53`–`v4.2.54` wired `AmbientCubemap` & `SkyLightComponent.Cubemap` through CUE4Parse `CubemapConverter.ToPanorama()` into mipmapped `Rgba16f` on unit `27`, live-GPU compiled cleanly with 0 errors and `0`-cost bypass in Legacy mode).
- [x] **Preserve `Legacy Style` toggles (per element)** (`v4.2.40`): 6 individual switches (`Legacy Sky`, `Atmosphere`, `Clouds`, `Fog`, `Water`, `Lighting / PostProcess`) added under `Lighting, Sky & Atmosphere`.
- [ ] **Optional lightweight spot-light shadows** for 3D Lobbies & indoor Blueprints.

### 2C. Maps, Terrain & RVT Parity (~100% Push)
- [ ] **Binary parsers & recursion:** `MeshPartition` (`CompiledSection` / `ChannelDescs`), `PCGPartitionGridActor`, `LandscapeSplineActor`, and recursive `Blueprint` / `ChildActorComponent` / `DecalComponent` / `LightComponent` / `NiagaraComponent` loading.
- [x] **Batch `Water=72` draw calls down to `< 5`** (`v4.2.41`–`v4.2.62`: **`water_static_mdi` + GPU `DrawIndirect` ring collapsed full-map `51 -> 4` water DCs (`-92.2%`)**, `waterfall_l0_water = 746.0 FPS` record, `Wat 0.16 ms`; `v4.2.59` eliminated duplicate `WaterBody` spawning `129 -> 83`, split Ocean vs Inland toggles, 2-frame `fenceRing[2]` + `PaceToDeadline`; `v4.2.60` detached `EGpuPass.Water`, `PeakRAM = 6,192 MB` all-time low; remaining GPU opt candidate: `SM_Vega_Cliff_Insert_C_A` `101K tris` at `HLOD=1` & `Ground Scatter 0.40 ms`).

### 2D. Universal 3D Lobbies (`4410`, `4400`, `v43.12`)
- [x] **Fix `BP_Season4400Lobby`** (`v4.2.40`): camera framed (`FOV 34°`, `Z=3.85m`), `skipShadow` on all Lobby backdrop planes, universal `SM_Lobby_Floor` underneath pads, and deep indigo/violet Infinity lighting.
- [~] **Fix `v43.12` quality & lobby (`IsPre44` where version-specific):** (`v4.2.43`: `BP_Season4300Lobby` now binds real `T_Hera_Sand_A_*_s4300` with zero snow patches + pads/character lifted `+15 cm` + explicit `[CMS_BACKPLATE]` missing notice. Confirmed `64×32`/`64×64` cosmetics occur because `Mip[0..4] bulkLen=0` locally in `43.20 bak` even though `pc40U=[]`; added `[LOW_RES_MIP]` warning.)
  - Fix low-quality outfits & sidekicks (check `.usmap`, `EGame`, texture cap, LOD selection, material fallback).
  - Fix missing materials and dark blue shadow/cutout artifacts on the `v43.12` lobby floor.
  - Handle missing external desert + ship CDN backdrop cleanly: log once + show a subtle UI notice (`Missing external CMS background`) instead of silent broken geometry, falling back to real `.pak` materials & sky.
- [ ] **Universal lobby loader (no per-season hardcoding):** Auto-discover camera, lights, fog, floor, pedestals, and backplate so **every** lobby has a working floor and clean framing.

---

## Phase 3 — Character Rig, Cosmetics, Styles & Modular Custom Lobby UI

### 3A. Character Rig, Cosmetics & Visual Styles
- [x] **Backbling placement & sync** (`v4.2.43`–`v4.2.63`: fixed `_primarySkeletalActor` selecting `Head` instead of `Body`, parsed `CustomCharacterBackpackData` + `AttachmentOverrideData` `0.9x` female scale, unified `TryResolveAttachmentTransform(...)` for `Backpack_BR`/`cape`/`attach_backpack`/`weapon_r`, body collider wiring for capes, descendant skeletal cleanup on outfit swap — verified back+side+emote on Black Shield, 200 IQ, 2099 Cape & 2020 Kickflip!).
- [x] **`DynamicBone` collisions** (`v4.2.46`, `v4.2.57`: `clavicle`/`upperarm`/`spine_03` spheres + `Collisions` debug view + `RigCols` telemetry).
- [x] **Keep feet grounded & planted during emotes** (`v4.2.46`–`v4.2.63`: vertical grounding + `GroundOffsetSource` head lock + official CUE4Parse `CAnimSequence.RetargetTracks` restoring `OrientAndScale` + `LockHorizontalRootMotion = true` -> **`EID_PearlTaffyOpera` `PLANTED_60fps 0.84 -> 0.07 cm/f (-91.7%)`**, **`EID_DanceMoves` `2.01 -> 0.37 cm/f (-81.6%)`**!).
- [ ] **Material curves, reactive skins & emote props:** Support animated material parameter curves and `AnimNotify` props (mics, chairs, guitars, umbrellas) + `Hide Element` / body masks.
- [x] **Visual Style Picker for every cosmetic** (`v4.2.47`–`v4.2.50`): `LobbyStylePicker.axaml` + `ModelPreviewWindowModel.LobbyStyles.cs` supporting multi-channel `Part`/`Material`/`Particle`/`Mesh`/`MorphTarget`/`LoadoutTagDriven`/`RichColor` (color swatch chips!) variants with real `PreviewImage` icons, corner `+` tile badges on Outfit/Backbling/Pickaxe matching `(41396).png`, and live 3D swap + safe outfit-swap re-attach (visual check pending after gaming session).
- [x] **Kicks (shoes) working & placed correctly:** (`v4.2.43`: moved **Kicks** to `LOCKER -> CHARACTER` Row 1 Col 0 matching `(41396).png`; Sidekick stays exclusively on its paw rail tab. 3D shoe mesh swap still optional later.)

### 3B. Modular Custom Lobby UI (`Controls/Lobby/`)
> Intentionally **custom**, refactored from 2 monoliths (`LobbyUiOverlay.axaml` 918 lines, `ModelPreviewWindowModel.LobbyUi.cs` 1,271 lines) into reusable templates + clean ViewModel splits (`Navigation`, `EmoteWheel`, `PickerAndStyles`, `Loadouts`).

- [x] **Shared template library & ViewModel split** (`v4.2.45`):
  - `Controls/Lobby/`: `LobbyTheme.axaml`, `LobbyTopNav.axaml`, `LobbyBottomBar.axaml`, `LobbyCosmeticPicker.axaml` (3-col icon grid, Search, `DEFAULT / A-Z` sort, count, `ESC BACK`).
  - `LobbyEmoteWheel.axaml` — **ONE** shared 8-slice radial pie wheel reused in `LOCKER -> CHARACTER`, `LOCKER -> EMOTES`, AND full-screen **`B` Emote Wheel `(41414).png`** (outer labels, `EMOTES / JAM TRACKS`, `R VIEW COLLECTION`, `1-8 QUICK USE`, dark veil over `PLAY`/nav).
  - Split `ModelPreviewWindowModel.LobbyUi.cs` (1,386 lines -> 3 focused partials: `LobbyUi.cs`, `LobbyEmoteWheel.cs`, `LobbyLoadouts.cs`).
- [~] **Match real Locker pages (`Docs/references/UI/`):** (`v4.2.52` added `WRAPS`, `INSTRUMENTS & JAM TRACKS`, `AURA` picker, and live `1,176` Loading Screen backplates in `BACKGROUNDS`; remaining: full 3D car preview, wrap shader preview, and duplicate level readout cleanup).
- [ ] **Profile & memory safety:** Verify user settings/emote wheel/loadouts survive `v44.10 <-> v43.12` switches and GPU textures/cubemaps/FBOs release cleanly when switching lobbies and maps.
- [ ] *(Optional later)* Lightweight read-only `.uasset` `WidgetUI` inspector for grabbing real brushes/colors/textures without replacing our custom UI.

---

## Phase 4 — Niagara VFX Translation Layer & Cross-Version Test Pack

- [~] **Clean `UNiagaraSystem` translation layer:** (`v4.2.49` extracted `ExportContext.Niagara.cs` supporting `Sprite`/`Ribbon`/`MeshProxy`, `IsPlaceholderVfxTexture`, `ScalarParameterValues` + HDR `EmissiveGain`, `Opacity`, `RateScale`, `StretchAspect`, 8 motion kinds incl. falling snow/ash `5`, radial sparks `6`, ribbon streaks `7`, and standalone preview in `LoadScene`; true 3D Niagara Mesh/Ribbon geometry & emitter-module curves still optional later).
- [~] **Real textures everywhere:** (`v4.2.49` fixed `"White"`/`"Black"` substring drops across standalone preview, lobbies, and `.umap` worlds; live GPU visual verification deferred while user games).
- [ ] **Target:** Open and render common smoke, fire, spark, mist, snow, and aura VFX cleanly with accurate color and brightness.
- [ ] **Repeatable Cross-Version Test Pack (`Scripts/test-asset.ps1`):** Small suite covering `Vega_Terrain`, `BP_Season4410Lobby`, `BP_Season4400Lobby`, `v43.12` lobby, 1-2 outfits + sidekicks from **both** `v44.10` and `v43.12`, backbling + kicks + emote, a car, key materials, and Niagara VFX — printing **PASS / PARTIAL / FAIL** per item.
- [ ] *(Optional later)* Simplified Nanite mesh research once Phases 1-4 are solid.

---

## Active Sprint Queue (`v4.2.64` — Completed `2026-12-27`)

- [x] **Live Edit Debug Server (`127.0.0.1:47890`) + `Scripts/live-debug.ps1`** (`v4.2.64`): Zero-restart control, live screenshots, logs, MIC/UV/texture/mount diagnostics (`eyeFrontUv`), shader hot-reload & clean `quit`.
- [x] **Decouple `STAT GPU` from `Show Lobby UI`** (`v4.2.64`): Dedicated `StatGpuOverlayWindow` click-through HWND + SkiaSharp dual-overlay compositing (`SaveLobbyUiCompositeAsync` deduplicated).
- [x] **Lobby default `Light Brightness = 1.2x`** (`v4.2.64`).
- [x] **`EMOTE` <-> `STOP EMOTE` button** (`v4.2.64`).
- [x] **`None` (`X`) first option in every picker** (except Outfits & Edit Styles) (`v4.2.64`).
- [x] **Dynamic Bones & Hair Collisions overhaul** (`v4.2.64`): Kept `Bonesy` ears lively, tightened hair/cloth damping, removed internal/external double collision.
- [x] **Character eyes tilt fix** (`v4.2.64`): `-4.5°` humanoid downward gaze bias in animated & idle (`EvaluateIdleFacial`) paths.
- [x] **Sidekick / Dog eyes polish** (`v4.2.64`): `0.64×` brightness & `0.70×` reflectivity (`bonesy_v2.jpg` verified).
- [x] **3D Kicks (shoes) equipping** (`v4.2.64`): Real `EExportType.Kicks` skeletal meshes phase-locked to body (`shoeMorphScale`/`shoeMorphA` optional polish left).
- [~] **`Madison Beer` (`Character_MistTycoonHike`, `Character_MistTycoonLife`) & edit styles fix** (`v4.2.64`): Fixed Swiss-cheese body, `M_Eyes_Parent_2023`, hair lift (`1.25×`), pearl-pink `Thin-Film` satin & removed neon-pink thigh `ReactiveColor` bug; `UV2` hot-pink embroidered butterflies & optional boot flame VFX remain.
- [x] **20 Random Skins visual + material audit** (`v4.2.64`): Fixed `UV2Composite_AlphaTexture`, `*_TA_Mask` emissive leak, `M_Eyes_Parent_2023`, `M_Char2026_EyesTeeth`/`Eyeshell`/`Eyelashes`, `M_Anime_*` `DFL_Map` ink lines (`Post Malone` slight upward iris & `Beavis` missing visible pupils noted for next pass).
- [x] **`v43.12` (`43.20 bak`) low-res mipmaps root-cause fix** (`v4.2.64`): Enabled `TextureStreamingEnabled` for `Custom` profiles (`loaded=28 failed=0 skippedDuplicate=17`, **`64×32 -> 2048×1024`**, **`64×64 -> 2048×2048`**, `BP_Season4300Lobby` framed & verified read-only!).
- [x] **Visible always-on Lobby UI scrollbars & `Ruby` `1.08×` face lift** (`v4.2.64`).

---

## Active Sprint Queue (`v4.2.67` — Completed `2026-12-27`)

- [x] **Ruby hair subtle gloss lift + Redway Ruby / glossy-outfit shader audit** (`v4.2.67`): Fixed `TryApplyCharacterThinFilmAndSilk` `Math.Min(0.08, 0.34)` lacquer bug on `SilkThinFilm` bodies, skipped hair/hats, parsed `Hair_Specular_MAX`, lifted classic `M_FN_Character_Hair_MASTER` hair (`Ruby`) cleanly.
- [x] **Character Glossiness toggle in `Shading & Camera` (`Material & Skin Shading`)** (`v4.2.67`): Added `EnableCharacterGloss` (`uEnableCharGloss`, default `true`, live-debug verified `ON` vs `OFF`).
- [x] **Lobby UI polish & fixes** (`v4.2.67`):
  - [x] Fixed clipped drop shadow underneath the top Lobby nav bar (`FPCardShadow` leak) and `ScrollBar:pointerover` 200 px shift.
  - [x] Replaced washed-out pale baby-blue bottom Lobby buttons with crisp vibrant Fortnite blue (`#F00B6EF3`) + red `fnPillDanger` for `STOP EMOTE`.
  - [x] **Virtualized ALL Locker pickers** (`VirtualizingWrapPanel`, removed `.Take(60)` cap, lazy icon loading, `OUTFITS (2 995)` / `EMOTES (2 004)`).
  - [x] Audited scrim radii/ellipsis & disabled unimplemented `Contrail` tile (`Contrail (coming soon)`).
- [~] **Inspector Hide / Restore / Drag Mode upgrades** (`v4.2.67`, compile-verified — interactive mouse test open):
  - [x] Added **Hide Selected Object** (`FlagShadowProxy | FlagSkipShadow` + `SceneVersion++`) + **Restore (N)** button in Inspector.
  - [x] **Drag Mode (`M`)** routes drags to `TryDragSelectedObject` when an object is selected (suspending skin drag).
  - [x] Passed `clickThrough` so Lobby prop objects are clickable during Lobby viewing while skins & sidekicks stay unclickable.
- [x] **Fix broken helmet / headgear bone orientation** (`v4.2.67`): Tracked `PrimaryHeadActor` and searched real `Hat` socket across `(Head, Body)` before raw bones (`Cuddle Team Leader` `104.7° -> 11.1°`, `Black Knight`, `Dark Voyager` verified upright).
- [x] **Smoothness % accuracy, ViewMode-switch regression, loaded-object perf & Win11 pacing** (`v4.2.67`):
  - [x] Restored `GL.DepthMask(true); GL.DepthFunc(DepthFunction.Less);` across MDI/clear (`Lit -> Normals -> Unlit -> Lit` = `120.0 / 120.1 / 120.0 / 120.0 FPS`).
  - [x] Optimized untextured/terrain-off flight (`water_static_mdi` without `UseTextures`, pre-baked `_translucentEntries`, skip SSR blit/water update when off, fast `shader_mdi_opaque.frag` early-outs).
  - [x] Replaced EMA `Smoothness %` with **512-sample 3s rolling ring buffer** (`P50/P95/P99`, `Miss%`, target-Hz deficit, truthful on real hitches).
  - [x] Replaced Windows 11 `Thread.Sleep` with **`CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)`**: restored & perfected all 6 locked `120 Hz` `smooth-audit` runs (`86.7–91.2 FPS / Stut 32 / Sm 0%` -> **`120.0 FPS | 1% 119.8–120.0 | Max 8.33–8.36 ms | Jitter 0.00 | Sm 100% | Stut 0`**!).
- [ ] **Carry-over roadmap items (next pass):** `farm_wheat_close` `2204×1268` `Terrain` (`0.99 ms`) & `Ground Scatter` (`0.50 ms`), explicit window-size lock in `perf-bench.ps1`, post-load `01` `21–28 ms` OS stalls, 2 dry waterfall discs (`Water=OFF`), `PeakRAM` trim (`~6.8 → 5.5 GB`), full `vec2 UV1` (`Madison Beer` embroidered pink butterflies + `Beavis` procedural pupils), `Kicks` `shoeMorphA`/`shoeMorphScale`, `DeferredDecal`/top-200 `M_*`, `MeshPartition`/`PCG`, `AnimNotify` props, 3D cars in Lobby, Niagara 3D geometry, interactive `Contrail` catalog.
