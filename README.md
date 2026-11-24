<div align="center">

# Fajkpes 3D Viewer (Custom Fortnite Porting Edition)

A heavily customized, high-performance **3D Model & World Partition Map Viewer** built on top of [**Fortnite Porting**](https://github.com/h4lfheart/FortnitePorting) by [**h4lfheart**](https://github.com/h4lfheart).

[![Upstream](https://img.shields.io/badge/Based%20on-Fortnite%20Porting-blueviolet?logo=github)](https://github.com/h4lfheart/FortnitePorting)
[![License](https://img.shields.io/badge/License-GPLv3-blue)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows)](../../releases)
[![OpenGL](https://img.shields.io/badge/Renderer-OpenGL%204.6%20MDI%20%2B%20Rust%20AVX2-green)](src/FortnitePorting.Rendering)

</div>

---

## Credits & Upstream Attribution

This project is a fork/derivative of [**Fortnite Porting**](https://github.com/h4lfheart/FortnitePorting), created and maintained by [**h4lfheart**](https://github.com/h4lfheart) and the Fortnite Porting contributors.

- **Original Project & Author:** [**h4lfheart**](https://github.com/h4lfheart) — [Fortnite Porting](https://github.com/h4lfheart/FortnitePorting) ([fortniteporting.app](https://fortniteporting.app) | [Discord](https://discord.gg/fortniteporting))
- **Unreal Asset Parsing:** [**CUE4Parse**](https://github.com/FabianFG/CUE4Parse) by FabianFG, Asval, and contributors
- **Original Fortnite Porting Contributors:**
  - [Chippy](https://github.com/Bmarquez1997) — Material system and export feature development
  - [Ghost](https://github.com/GhostScissors) — RADA and BINKA audio decoders and asset deserialization fixes
  - [Asval](https://github.com/4sval) — Inspiration for Fortnite Porting and primary contributor to CUE4Parse
  - [GMatrix](https://github.com/GMatrixGames) — AES key and mapping infrastructure through UEDB
  - [Marcel](https://github.com/Ka1serM) — Unreal Engine and UEFormat plugins, world export features
  - [MountainFlash](https://github.com/MinshuG) — Early automation inspiration
  - [RedHaze](https://github.com/RedHaze) — Pose Asset processing and UEFormat pose export groundwork

Distributed under the [**GNU General Public License v3.0**](LICENSE), in accordance with upstream Fortnite Porting.  
*This is an independent community project and is not affiliated with, endorsed by, or sponsored by Epic Games. Fortnite and related marks are trademarks of Epic Games.*

---

## What Makes **Fajkpes 3D Viewer** Special?

In addition to everything standard Fortnite Porting can do, this custom edition adds a built-in **real-time OpenGL 4.6 + Rust AVX2 3D World & Model Viewer** capable of exploring full Fortnite World Partition islands interactively at high framerates:

### High-Performance Rendering Engine
- **OpenGL 4.6 Multi-Draw Indirect (MDI) + Bindless Textures (`GL_ARB_bindless_texture`)** with automatic fallback for maximum GPU compatibility (NVIDIA & AMD).
- **Native Rust AVX2+FMA Culling & Batching Engine** (`src/FortnitePorting.NativeRust` -> `fortnite_viewer_native.dll`) for ultra-fast frustum culling, Smart Small-Prop Culling, and 3-tier distance LOD selection.
- **Hardware Z-Prepass (`invariant gl_Position`)** for Terrain and Opaque MDI geometry — reduces opaque fragment overdraw to `1.0x` and boosts city throughput past **1,200+ FPS** uncapped.
- **Zero-Judder Frame Pacing:** 1-frame in-flight GPU sync fence (`GLSync`), native monitor VSync quantization, and zero-disk-bloat memory management.
- **Direct GPU BCn Block-Compressed Texture Uploads** with full mipmap chains, `8x` anisotropic filtering, and aggressive distance + small-object mip bias.

### World Partition 3D Terrain, Water & Atmosphere
- **Full 3D Landscape & Weightmap Reconstruction** (Grass, Gravel/Roads, Sand/Desert, Mud, BiomeA Cherry Blossom, BiomeC Teal, Volcanic BlackSands, and `T_Delilah_BiomeMask`).
- **Four Terrain Shading Modes:**
  - *Procedural UE5* — Analytical C² Simplex + Fortnite-style painterly polygonal Voronoi patches + UE5 Height-Lerp blending (zero pixelation, zero tiling).
  - *Real Game Textures (UE5 Files)* — Authentic game diffuse textures (`T_Hermes_MossyGround_01_D`, `T_Hera_Scree_A_D`, `T_Hera_Sand_A_D`, `T_Delilah_Forest_CherryBlossoms_D`, `RockDiffuse_v01`, Grassland & Desert Cliffs) with finite-difference world-space micro-normals.
  - *Weightmaps + Minimap Match* & *Minimap Projection*.
- **Live Terrain & Biome Sliders:** Blend Sharpness (Cel Contrast), Brightness, Saturation, **Sand / Desert Saturation**, per-layer Weights & Brightness, Cliff Slope Strength, Cherry & Teal Biome controls, and GPU **RVT Terrain Blending** on cliffs, rocks, grass, and landmarks.
- **Real-Time Ocean & Cave Water:** Screen-Space Reflections (SSR), depth-based water absorption, shoreline depth foam, and multi-scale anti-moiré distance wave normals.
- **2-Cascade Directional Sun Shadows (CSM)** with rotated Poisson-disk PCF, **Atmospheric Daylight Sky & Drifting Clouds** (`Cloud Density` up to `3.0x`), and **Distance Fog** (`Fog Density` up to `3.5x`).

### Stylized Modes & Developer Debug Tools
- **Optional Global `Cel Shading (Toon Style)` Toggle:** Applies luminance-preserving color-constant-jump texture quantization (keeping main colors & major contrast), 3-band toon lighting, and depth-based silhouette outlines across all objects and terrain.
- **Built-in Performance & Quality Debug Modes:**
  - **Overdraw Heatmap** (`1x` Green, `2x` Yellow, `3x` Orange, `4+x` Red/White-Hot)
  - **LOD Levels (`G/O/R`)** (Green = Best LOD 0/1, Orange = Mid LOD 2, Red = Lowest LOD)
  - **Texture Mipmaps (`G/O/R`)** (Hardware `textureQueryLod` visualization)
  - **Fast Culled Wireframe + `Culled` Toggle** (view only visible geometry after Z-Prepass/culling, or unculled wireframe)
- **Built-in Automated Visual & Performance Self-Test (`--selftest`)** for regression testing FPS, RAM, disk I/O, and multi-angle renders.

---

## Requirements & Running

- **OS:** Windows x64
- **GPU:** OpenGL 4.6 compatible GPU (NVIDIA or AMD Radeon)
- **Game Files:** Local Fortnite installation (selected on first launch in Setup / Settings — portable across PCs)

Pre-built portable releases are **self-contained** (no .NET installation required): unzip and run `FortnitePorting.exe`.

---

## Building from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) (and [Rust](https://rustup.rs/) if rebuilding `src/FortnitePorting.NativeRust`).

```sh
dotnet build src/FortnitePorting/FortnitePorting.csproj -c Release
```
