<div align="center">

# Fajkpes 3D Viewer (Custom Fortnite Porting Edition)

**v4.3.4** — A standalone, high-performance **3D World Partition Map, Lobby, Outfit & Asset Viewer** built on top of [**Fortnite Porting**](https://github.com/h4lfheart/FortnitePorting) by [**h4lfheart**](https://github.com/h4lfheart/FortnitePorting).

[![Based on Fortnite Porting](https://img.shields.io/badge/Based%20on-Fortnite%20Porting-blueviolet?logo=github)](https://github.com/h4lfheart/FortnitePorting)
[![License: GPLv3](https://img.shields.io/badge/License-GPLv3-blue)](LICENSE)
[![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows)](https://github.com/FajkPes/Fortnite-Viewer/releases)
[![Renderer: OpenGL 4.6 MDI + Rust AVX2](https://img.shields.io/badge/Renderer-OpenGL%204.6%20MDI%20%2B%20Rust%20AVX2-green)](src/FortnitePorting.Rendering)
[![UE Runtime: None](https://img.shields.io/badge/Unreal%20Engine%20Runtime-None%20(100%25%20Custom)-orange)](#100-custom-rendering-engine-zero-unreal-engine-runtime)

</div>

---

> [!IMPORTANT]
> **Disclaimer — Viewer Only (No Gameplay & No Game Files):**  
> **Fajkpes 3D Viewer is strictly a viewing and preservation tool — it is not a game and cannot be used to play Fortnite.** There is **no real gameplay**, **no multiplayer**, and **no networking or matchmaking**. You **cannot** control a character as a player or enter Battle Royale or any game mode as a player. The application only displays **assets, maps, 3D lobbies, a simulated lobby UI, and cosmetic combinations** for browsing and **season/map/lobby preservation**. **No gameplay code exists and none is planned**, as the author has no intention of copying or recreating the game itself.  
> **No Fortnite game files are included.** You must have Fortnite downloaded locally and connect its game files directory in the app; the viewer will automatically detect the game version and attempt to open it.  
> **Known rendering issues:** Some skins and assets still render broken or incomplete — especially **cel-shaded / anime skins** and materials using animated shaders.

---

## Overview

**Fajkpes 3D Viewer** turns Fortnite Porting into a real-time 3D engine capable of streaming and rendering entire Fortnite **World Partition islands**, **live 3D Lobby stages**, **characters**, **sidekicks**, **vehicles**, **VFX**, and **custom offline snapshots** at hundreds of FPS — all inside a lightweight desktop app with **no Unreal Engine installed**.

### 100% Custom Rendering Engine (Zero Unreal Engine Runtime)

- This viewer **does not embed, link, or ship any Unreal Engine code, DLLs, or runtime**.
- Asset deserialization (`.pak` / `.utoc` / `.ucas` / `.uasset`) uses open-source [**CUE4Parse**](https://github.com/FabianFG/CUE4Parse) paired with custom C# material, blueprint, spline, terrain, and animation parsers.
- Rendering, culling, physics, shadows, post-processing, and custom UI views are built using a **custom OpenGL 4.6 (GLSL) + Native Rust AVX2+FMA** pipeline on top of open-source **Avalonia** and the **Fortnite Porting** application base. *(A handful of standard mathematical shading formulas — exponential height/local fog integrals, `EnvBRDFApprox`, and two-sided foliage translucency — are adapted into GLSL to match how Fortnite's cooked assets are authored.)*

---

## Supported Game Versions & Maps

> **Note:** No game files are bundled with this viewer. Point the app to your own local Fortnite installation — it automatically reads the installed version and attempts to load it. The builds below are the primary verified versions; other versions may load partially or require updates.

| Fortnite Build | Engine Format | Supported Maps | Supported 3D Lobbies | Notes |
|---|---|---|---|---|
| **v44.10** *(Primary)* | `UE 6.0.0` | **Chapter 8 — `Vega_Terrain`** | `BP_Season4410Lobby` *(Winterfest)*, `BP_Season4400Lobby` *(Infinity)* | Full World Partition + `EDL`, biome snow/cherry/slurp, MegaWall, decals, VFX |
| **v43.12** | `UE 6.0.0` | **Chapter 7 Miniseason — `Delilah`** | `BP_Season4300Lobby` *(Tropical Beach)* | Full-res `StreamOnDemand` cosmetics, desert sand, `Cubemap_S8_Day` IBL |
| **Offline Mode** *(Self-exported snapshots)* | `.fpmap` / `.flobby` / `.fdat` | Your own exported `.fpmap` islands | Your own exported `.flobby` stages | First load from your local Fortnite install, export compact snapshots for preservation, then reopen anytime via `EFortniteVersion.None` / **Start Offline** |

---

## What You Can Open & Explore

- **World Partition Maps:** Full terrain heightmaps & weightmaps, roads/splines, caves (`LandscapeVisibility`), HLOD0/HLOD1 switching, persistent macro walls/monuments, octahedral tree impostors, real cooked ground scatter (wheat, wildflowers, pebbles, fallen leaves), 3D grass, oceans, lakes, rivers, waterfalls, Slurp water, deferred decals, and Niagara VFX sprites.
- **3D Lobby Stages & Unified 7-Tab UI:** Live borderless transparent overlay (`120 FPS`, `1.0×–2.5×` vector scaling across `720p–4K`) with `PLAY`, `SEASON`, `LOCKER` (`CHARACTER`, `EMOTES`, `WRAPS`, `VEHICLES`, `INSTRUMENTS & JAM TRACKS`, `BACKGROUNDS` incl. **1,176 real loading screens**, `AURA`), virtualized pickers (zero `.Take(30)` limit; `None (X)` quick clear), visual **Style Picker** (multi-channel & `RichColor` swatches), `B` Emote Wheel, `EMOTE ↔ STOP EMOTE`, and `Save .flobby` / `Save .fdat`.
- **Characters & Cosmetics:** Outfits (with edit styles & hat/helmet morphs), Backblings/Capes (socket-attached), Pickaxes, **3D Kicks (shoes)**, Gliders, **Sidekicks** (`CosmeticCompanions` w/ 5-shell GPU fur, color re-baking & floppy ears), and 2,000+ Emotes with official `OrientAndScale` retargeting, foot grounding, and horizontal pedestal pinning.
- **Vehicles, Props, Audio & Raw Assets:** Cars with lit interiors, smoked glass & RGB brake/headlight masks; static/skeletal meshes; textures (full BCn mipmaps); material chains; standalone `NiagaraSystem` VFX; and sounds/music.

---

## Key Rendering & Technical Features

### High-Performance Architecture
- **OpenGL 4.6 Multi-Draw Indirect (MDI) + Bindless Textures** (`GL_ARB_bindless_texture` with automatic fallback) + hardware **`invariant` Z-Prepass** (~`1.0×` opaque overdraw).
- **Native Rust AVX2+FMA Culler** (`fortnite_viewer_native.dll`) for frustum culling, smart small-prop culling, HLOD & impostor size culling, and 3-tier distance LOD selection.
- **Hardware-Locked Smooth Frame Pacing:** 3-frame async fence ring (`fenceRing[3]`), Windows high-resolution waitable timer, DWM `qpcVBlank` phase-lock, and Win32 Raw Mouse Input (`WM_INPUT`) for jitter-free `1000–8000 Hz` camera look.
- **Hardware-Aware & SSD-Friendly:** Works on NVIDIA and AMD OpenGL 4.6 GPUs, adapts cache/texture limits automatically on `≤ 18 GB` RAM PCs, uses atomic temp-rename writes, and caches compiled shaders with automatic pruning (`shader_bins_v2`).

### Modern Lighting, Materials & Atmosphere
- **Linear HDR `RGBA16F` Pipeline:** Deferred **ACES** filmic tonemapping, 4-level **Dual-Kawase HDR Bloom**, anamorphic glare streaks, radial God Rays, vignette, and real cooked **`T_LUT_Vibrant02`** 256×16 trilinear `texelFetch` color grading.
- **Physically Based Shading:** Exact `EnvBRDFApprox` split-sum specular, real cooked **`UTextureCube` HDR IBL**, subsurface scattering (`SS_HeroSkin_02`) with configurable **`Skin / SSS Softness`**, ClearCoat, anisotropic `MSM_Hair` + cap isolation, `MSM_Cloth`/Fur sheen, `Character Glossiness` toggle, and **planar mirror reflections** on lobby pedestals.
- **Dedicated Cel-Shaded / Anime Shader:** Authentic sRGB-calibrated shading for `M_AnimeShader_2023`, `M_MASTER_AnimeShading`, `M_AnimeShader_JadeTowelGloss`, `M_AnimeShader_EmissiveTimestamp`, `M_PrawnTwine_Head_Base`, and more — with `1024 px` `DFL_Map` line-art compositing, `Color_Shaded_Map` support, hue-preserving sRGB pre-scaling (pale skin tones stay porcelain, zero orange shift or neon bloom halos), and configurable **inverted-hull ink outlines** (`Toon Outline Thickness` & `Toon Shadow Contrast`).
- **Shadows & Ambient Occlusion:** Hero-centered **`PCF9`** directional sun shadows (quantized cascade, `~3 mm` texels, zero breathing jitter), continuous `C¹` lighting across Asset Viewer/Lobbies/Worlds, deterministic zero-noise screen-space **Contact Shadows**, and half-res depth-bilateral **SSAO** with per-type toggles (solid, trees, grass, crops).
- **Water, Sky & Granular Fog Controls:** SSR ocean/rivers/lakes/pools + glowing Slurp water, HLOD flattened river restoration, **universal underwater overlay** (depth fog, radial vignette, Voronoi seabed caustics & Snell's Window), full `00:00–24:00` **Time-of-Day** & Weather presets, smooth `Fog Density` ramp (`0.00x–3.50x`, zero `0.01x` cliff pop), independent **Valley/Horizon Mist**, **Ground Mist**, **Far Horizon Haze**, **Wall Cloud Mist**, `Fog Start Offset`, `Fog Max Opacity`, and unified **`evaluateLowCloudSea`** rendering.
- **Animation & Physics:** `DynamicBoneSolver` for hair, capes & floppy ears, `FacialPoseEvaluator` with natural blinking & resting lobby smile, and pose timeline scrubbing.

### Custom Offline Snapshots (`.fpmap` / `.flobby` / `.fdat`) & `Game` Tab
First connect your own local Fortnite game files and load a scene — the viewer can then export it into **compact, Zstd-compressed archives** for long-term preservation and safekeeping. Once exported, you can reopen those snapshots anytime without keeping the full game installation around (or hybrid-combine them with live VFS):
- **`.fpmap`** — Full or geometry-only island snapshot (geometries, textures, terrain LODs, weightmaps, water, atmosphere, LUT, `2048×2048` minimap, exact world matrices). **`Vega_Terrain` ≈ `1.08 GB`, loads in `8.4 s` vs `65.8 s` live (`7.8×` faster)!**
- **`.flobby`** — Standalone 3D Lobby stage snapshot (`~14 MB`, loads in **`~194 ms`**).
- **`.fdat`** — Incrementally updatable, SHA-256 deduplicated Locker pack storing only equipped/loaded outfits, sidekicks, kicks, emotes, icons & baked idles (`~13–19 MB`).
- **Zero Auto-Load by Default:** Snapshots are never auto-loaded unless you click **Import**, **Load Saved**, or enable `AutoLoadSnapshots`. Use the **`Game`** tab to pair `.flobby` + `.fdat` + `.fpmap` and click **`PLAY`** to drop straight into the island!

---

## View Modes & Debug Tools

| Mode | Purpose |
|---|---|
| `Lit (PBR)` | Full linear HDR PBR, shadows, AO, bloom, fog, water & atmosphere |
| `Unlit (Albedo)` | Raw base color textures without lighting |
| `Solid (Clay)` | Neutral clay geometry inspection |
| `Wireframe` | Culled or unculled triangle wireframe |
| `Normals` | World-space normal visualization |
| `UV Checker` | Texture coordinate & stretching checker |
| `Specular / PBR Masks` | Packed `R/G/B` specular, metallic, roughness masks |
| `Overdraw Heatmap` | Fragment overdraw counter (`1×` green → `4×+` red/white) |
| `LOD Levels` | Color-coded mesh LOD & HLOD tiers |
| `Texture Mipmaps` | Live sampled mip level diagnostic |
| `VFX Debug` | Highlights VFX materials & bounding boxes |
| `Terrain LODs` | 5-level terrain quadtree LOD view |
| `Ocean / Water LODs` | Highlights water surfaces |
| `Fog & Clouds` | Highlights fog/cloud-sea meshes |
| `Poly / Vertex Density` | Triangle density heatmap |
| `WPO Distance` | Active (green) vs distance-culled (red) wind animation |
| `Lights & Cameras` | Cooked UE light & camera frustum gizmos |
| `Collisions` | Body physics colliders & grass exclusion OBBs |

### Built-In Quality-of-Life & Diagnostic Tools
- **Inspect Mode (`I`):** Pixel-exact `5×5` GPU ID picking (`R32i`) with hover/selection outlines, full texture/material probe, **Hide Object**, **Restore All**, and **`Reset Obj`**.
- **Interactive Drag (`M`):** Move characters, sidekicks, or static world props live (static props temporarily promote to dynamic while dragging).
- **Non-Blocking `STAT GPU [ADV]` (`F3` / `Shift+F3`):** Always-decoupled 3-state profiler overlay (`Off / Basic / Adv`) with per-pass GPU timings, automatic bottleneck hints, camera smoothness %, VRAM usage (NVIDIA/AMD), and GC pauses.
- **Live Shader Hot-Reload (`Ctrl+Shift+R`)** & **7-bit ASCII GLSL safety check**.
- **CLI Automation & Self-Tests:** `--test-scope=asset-render` (incl. `--fog`, `--extra-angles`, `--res`, `--maximize`, alpha dumps), `perf-bench`, `watch-tour`, `skin-audit-100`, `dump-props`, and loopback-only `--live-debug`.

### Quick Keyboard Shortcuts
| Shortcut | Action |
|---|---|
| `W` `A` `S` `D` / `Q` `E` | Fly camera (auto-locked while `Lobby UI` is visible) |
| `Scroll` | Adjust camera move speed |
| `F` / `T` / `Z` / `G` | Frame object / Toggle Textures / Wireframe / Floor Grid |
| `I` / `M` / `R` | Inspect mode / Drag mode / Reset camera |
| `B` | Open / close live Lobby Emote Wheel |
| `F3` / `Shift+F3` | Cycle `STAT GPU` (`Off / Basic / Adv`) |
| `Ctrl+Shift+R` | Live GLSL shader hot-reload |
| `Backspace` *(over slider)* | Reset slider to default value |

---

## Measured Performance (`Vega_Terrain`, `2204×1268`, RTX 3070)

| Benchmark / Metric | Result | Notes |
|---|---|---|
| `dense_town_fence` (`v4.3.0`) | **`327.3 FPS`** (`GPU 2.83 ms`, `62` DC) | Linear HDR + Dual-Kawase Bloom + Contact Shadows |
| `waterfall_l0_water` (`v4.3.0`) | **`334.5 FPS`** (`1% 236.2`, `GPU 2.95 ms`, `46` DC) | SSR + refraction + batched static/local water |
| `farm_wheat_close` (`v4.3.0`) | **`250.6 FPS`** (`GPU 3.99 ms`, `110` DC) | Dense 3D wheat scatter + grass + shadows |
| `high_overview_hlod` (`v4.3.0`) | **`324.5 FPS`** (`GPU 2.99 ms`, `51` DC) | Full island HLOD + cloud sea |
| `sky_only` (`v4.3.0`) | **`645.9 FPS`** (`12` DC, `33.1K` tris) | World-AABB & giant-mesh culling |
| Steady RAM (`v4.3.0`) | **`6,258 MB`** (`PeakRAM` `6,356 MB` in `v4.2.85`) | `FailedTex=0`, `DiskW=41 MB` full load + bench |
| Live Cold Load (`v4.2.73`) | **`41.7 s`** *(was `82.8 s`, `-49.6%`)* | Full `1,906` cells (`218K` meshes) |
| Offline `.fpmap` Load (`v4.2.74`) | **`8.4 s`** *(`7.8×` faster)* | `1.08 GB` Zstd snapshot *(exported from local game files)* |

---

## Asset Loading Coverage & Current Status

Estimated parity figures taken from the project's internal audit table ([`docs/PLAN_TOMORROW.md`](docs/PLAN_TOMORROW.md), `v4.2.84`, plus `v4.3.4` cel-shaded skin audit in [`CHANGELOG.md`](CHANGELOG.md)):

| Area | Coverage | Status & Known Gaps |
|---|---:|---|
| **Static & Skeletal Meshes** | **98%** | Vault doors, tunnels, `41/41` world-pole ziplines verified |
| **Materials & Shaders** | **96%** | `WHITE_MAT` `29/1281` (`2.26%`, `0` errors), `UMaterialInstanceDynamic` & `DeferredDecal` live |
| **Cosmetics, Animations & Styles** | **96%** | `50/50` clean multi-era outfits (`204` slots); `v4.3.4` 12-skin cel audit **`11/12`** spotless *(missing `vec2 UV1`, `shoeMorph*`, reactive curves, `AnimNotify` props, multi-atlas flipbook faces)* |
| **Modularity, Naming & Debug Tools** | **95%** | `VFX_DIAG`, `DECAL_DIAG`, `STAT GPU`, `skin-audit-100`, `snapshot-verify` |
| **Maps, Terrain & RVT** | **92%** | Real `UDecalComponent` deferred decals live; missing `PCG`, `LandscapeSplineActor` & `MeshPartition` parser |
| **3D Lobbies (`4410` / `4400` / `v43.12`)** | **91%** | External CMS desert/ship backdrop image missing locally |
| **Lighting, Sky, Water & Cameras** | **90%** | Linear HDR, Dual-Kawase bloom, `PCF9` shadows, SSR water; optional spot-light shadows remain |
| **Custom Lobby UI** | **90%** | Missing 3D car preview, wrap shader preview & `Contrail` catalog |
| **VFX (`Niagara`)** | **74%** | SubUV 2-frame crossfade, streaks & lifetime curves work; true 3D Niagara Mesh/Ribbon geometry & emitter curves still open |

*(Out of scope for now: LEGO assemblies, `SoundCue`/`MetaSound`/`Voice` runtime graphs, and Nanite virtualized geometry.)*

### Areas Still Needing Major Improvement
This project is still under active development and needs significant work in several areas:
- **Characters:** Better handling of complex outfits, dynamic accessories, and edge-case cosmetics (e.g. multi-atlas flipbook-face skins).
- **General Rendering:** Further refinement of lighting, shadows, reflections, materials, and visual parity across scenes and game versions.
- **Animated Shaders & Cel / Toon Shaders:** Especially skins and materials that rely on custom animated shaders, dynamic material transitions, or specialized cel-shading / anime-style pipelines.

---

## Running & Building

- **Requirements:** Windows x64, OpenGL 4.6 GPU (NVIDIA or AMD), and a local Fortnite installation (`v44.10` / `v43.12` verified) to load scenes live and export compact snapshots — or previously self-exported `.fpmap`/`.flobby`/`.fdat` snapshots.
- **Run Release Build:**
  `FortnitePorting.exe` from the [GitHub Releases](https://github.com/FajkPes/Fortnite-Viewer/releases) ZIP *(or after building: `src/FortnitePorting/bin/Release/net10.0/win-x64/FortnitePorting.exe`)*.
- **Build from Source:** Requires [.NET 10 SDK](https://dotnet.microsoft.com/download) (and [Rust](https://rustup.rs/) only if rebuilding `src/FortnitePorting.NativeRust`):
  ```sh
  dotnet build src/FortnitePorting/FortnitePorting.csproj -c Release
  ```
- **Note on Submodules:** `external/CUE4Parse` points to the companion fork [**FajkPes/CUE4Parse**](https://github.com/FajkPes/CUE4Parse) (`ba6a5576`), so clone with `git clone --recurse-submodules`.

### Documentation
- [**CHANGELOG.md**](CHANGELOG.md) — Full per-version release history (`v4.3.4` and earlier)
- [**docs/PROJECT_MEMORY.md**](docs/PROJECT_MEMORY.md) — Verified technical findings & asset quirks
- [**docs/PERF_HISTORY.md**](docs/PERF_HISTORY.md) — Versioned benchmark history
- [**docs/CODEBASE_MAP.md**](docs/CODEBASE_MAP.md) · [**docs/INDEX.md**](docs/INDEX.md) · [**docs/game-files/INDEX.md**](docs/game-files/INDEX.md)

---

## Credits & Upstream Attribution

This project is a fork/derivative of [**Fortnite Porting**](https://github.com/h4lfheart/FortnitePorting), created and maintained by [**h4lfheart**](https://github.com/h4lfheart/FortnitePorting) and the Fortnite Porting contributors.

- **Original Project & Author:** **h4lfheart** — [Fortnite Porting](https://github.com/h4lfheart/FortnitePorting)
- **Unreal Asset Parsing:** [**CUE4Parse**](https://github.com/FabianFG/CUE4Parse) by FabianFG, Asval, and contributors
- **Original Fortnite Porting Contributors:**
  - **Chippy** — Material system and export feature development
  - **Ghost** — RADA and BINKA audio decoders and asset deserialization fixes
  - **Asval** — Inspiration for Fortnite Porting and primary contributor to CUE4Parse
  - **GMatrix** — AES key and mapping infrastructure through UEDB
  - **Marcel** — Unreal Engine and UEFormat plugins, world export features
  - **MountainFlash** — Early automation inspiration
  - **RedHaze** — Pose Asset processing and UEFormat pose export groundwork

Distributed under the [**GNU General Public License v3.0**](LICENSE), in accordance with upstream Fortnite Porting.  
*This is an independent community project and is not affiliated with, endorsed by, or sponsored by Epic Games. Fortnite and related marks are trademarks of Epic Games.*

---

### Project Credits

- **Idea, reviewer and the one who is commanding the AI:** FajkPes

Btw, even with AI this took like a month to get working properly. I think it was like 500+ prompts and lots of little tweaking of the materials and lighting, and especially the colors/biomes and the rendering of the trees (that was painfully slow).
- **Coding:** 100% AI-generated using Google Antigravity *(Models: Neon High (40%), Helium Extra High (60%) approximately)*

*A huge thank you to [**h4lfheart**](https://github.com/h4lfheart/FortnitePorting), the original author of Fortnite Porting, and all its contributors. Apologies for using Fortnite Porting as the base for this project — it simply felt like a great foundation and starting point for building this viewer.*
