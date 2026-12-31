# Performance History — Fajkpes 3D Viewer (`Vega_Terrain`)

> **Policy:** Append measured benchmark runs here whenever `scripts/perf-bench.ps1` is executed for a release. Skip redundant full runs on trivial docs/copy/UI-only releases.

---

## `v4.3.0` — 2026-12-30 *(UE5 Graphics Parity: Linear HDR `RGBA16F`, Deferred ACES + HDR Bloom, `EnvBRDFApprox`, Contact Shadows & Toon Outlines)*
- **Maximized `perf-bench` (`Vega_Terrain`, `2204×1268`, `382` cells, `27,712` meshes, `68.66M` tris, `4,977` textures, `FailedTex=0`):**
  - **Load Time:** `40,948 ms` (`Cells=11,076ms, Trees=1,349ms, Mats=16,064ms [Td=1,593, Cpu=4,518, GlWait=3,478, GlExec=6,903, Apply=330, GlSyncTex=21], Terrain=5,331ms`).
  - **`PeakRAM` / Steady `RAM`:** `8,320 MB` transient / **`6,258 MB` steady** (`v4.2.85`: `6,356 MB` peak / `6,373 MB` steady, **`-115 MB` steady**; `VRAM 5,692/8,192 MB [NVX]`, `GC/s 0/0/0`).
  - **`DiskW`:** `41 MB`.
  - **`farm_wheat_close`:** `250.6 FPS` (`1% 182.1`, `P95 4.86 ms`, `GPU 3.99 ms`, `FXAA/Post 0.21 ms` [incl. Contact Shadows + ACES], `Bloom 0.10 ms`, `AO 0.13 ms`, `DC 110`) vs `v4.2.85`: `269.7 FPS` (`GPU 3.58 ms`, `FXAA/Post 0.09 ms`, `+0.41 ms` total for HDR `RGBA16F` + Bloom + Contact Shadows).
  - **`dense_town_fence`:** `327.3 FPS` (`1% 223.3`, `P95 4.05 ms`, `GPU 2.83 ms`, `FXAA/Post 0.25 ms`, `Bloom 0.08 ms`, `DC 62`) vs `v4.2.85`: `353.5 FPS` (`GPU 2.77 ms`, `+0.06 ms`).
  - **`waterfall_l0_water`:** `334.5 FPS` (**`1% 236.2`**, `P95 3.92 ms`, `GPU 2.95 ms`, `FXAA/Post 0.14 ms`, `Bloom 0.14 ms`, `DC 46`) vs `v4.2.85`: `341.2 FPS` (`1% 108.6`, `P95 4.02 ms`, `GPU 2.65 ms`).
  - **`high_overview_hlod`:** `324.5 FPS` (`1% 118.5`, `P95 4.04 ms`, `GPU 2.99 ms`, `FXAA/Post 0.13 ms`, `Bloom 0.19 ms`, `DC 51`).
  - **`sky_only`:** `645.9 FPS` (`1% 386.6`, `P95 2.16 ms`, `DC 12`, `33.1K` tris).
  - **`camera_turn_sweep`:** `288.9 FPS` (`1% 175.6`, `P95 5.12 ms`, `DC 102`, `ShadowRebuilds=0`).

## `v4.2.85` — 2026-12-29 *(RAM/SSD/CPU Audit: `-1.93 GB` PeakRAM, `FXAA/Post 0.16→0.09 ms`, `1% Low +44.8%`, `shader_bins_v2` Prune)*
- **Maximized `perf-bench` (`Vega_Terrain`, `2204×1268`, `382` cells, `27,712` meshes, `68.66M` tris, `4,978` textures, `FailedTex=0`):**
  - **Load Time:** `36,867 ms` (`v4.2.84`: `30,359 ms`, `v4.2.72`: `57,089 ms` [`-35.4%` vs `v4.2.72`]) — `Cells=9,320ms, Trees=1,527ms, Mats=14,101ms [Td=1,312, Cpu=3,806, GlWait=2,807, GlExec=5,650, Apply=305, GlSyncTex=21], Terrain=5,617ms`.
  - **`PeakRAM`:** **`6,356 MB`** (`v4.2.84`: `8,301 MB`, **`-1,945 MB` / `-23.4%`**; `v4.2.72`: `6,586 MB`).
  - **Post-Load `RAM` (`high_overview_hlod`):** **`6,373 MB`** (`v4.2.84`: `7,294 MB`, **`-921 MB`**); `asset-render` (`339` cells): `LoadDeferredWorldMaterials` `WS` **`8,288 → 5,520 MB (-33.4%)`**, `Commit` **`9,397 → 6,589 MB (-29.9%)`**.
  - **`DiskW` (full load + benchmark):** **`41 MB`** (`shader_bins_v2`: `159 files / 23.66 MB → 109 files / 17.01 MB`).
  - **`farm_wheat_close`:** **`269.7 FPS` (`1% 209.0`, `P95 4.50 ms`, `GPU 3.58 ms`, `FXAA/Post 0.09 ms`, `AO 0.13 ms`, `DC 110`)** — vs `v4.2.84`: `261.1 FPS`, `1% 144.3` (**`+44.8%`**), `P95 5.03 ms` (`-10.5%`), `FXAA/Post 0.16 ms`.
  - **`dense_town_fence`:** `353.5 FPS` (`1% 252.9`, `P95 3.57 ms`, `GPU 2.77 ms`, `DC 62`).
  - **`waterfall_l0_water`:** `341.2 FPS` (`1% 108.6`, `P95 4.02 ms`, `GPU 2.65 ms`, `DC 46`).
  - **`high_overview_hlod`:** `349.3 FPS` (`1% 243.7`, `P95 3.73 ms`, `GPU 2.78 ms`, `DC 51`).
  - **`sky_only`:** `692.6 FPS` (`1% 442.3`, `P95 2.00 ms`, `DC 12`, `33.1K` tris).
  - **`camera_turn_sweep`:** `325.2 FPS` (`1% 213.3`, `P95 4.22 ms`, `DC 102`, `ShadowRebuilds=0`).
  - *Note on CPU% (12 logical cores):* Startup `Submitting Keys` = `31–36%` App, `LoadDeferredWorldMaterials` = `23%` App (capped by single-threaded `GlExec=5,650 ms` `Material.InstanceParser` on GL thread; moving material parsing to CPU workers is the #1 remaining win to hit `70–90%` CPU). Also note: `baseline.json` is from `2026-12-25` at `1042×694`, so `2204×1268` diffs flag non-apples-to-apples frame-time differences.

---

## `v4.2.79` — 2026-12-28 *(Rivers/Splines/Ziplines, Overdraw Parity `128→64`, Facial Single-Apply & `Reset Obj`)*
- **`.fpmap` Deduplication & Overdraw Parity (`Vega_Terrain` 5-spot verification, `2204×1268`):**
  - **Terrain tiles:** `128 → 64` (`-50%`, zero duplicate terrain/water draws).
  - **Save (targeted L0 + full 64 terrain + 57 water):** `569.3 MB` (`NoTex ≈ 252.9 MB`) in `8,795 ms`.
  - **Overdraw parity (`city_river_sidewalk`):** Live `hit1=86% / hit2=13% / 3+=1%` vs `.fpmap` `hit1=87% / hit2=12% / 3+=1%` (pixel-identical!).
  - **River alignment (`ExtractWorldTransformOrExact`):** `Quaternion.FromMatrix` error `0.416–0.684 → 0.00000` (previously displaced NW bridge river `30.3 m` and truss bridge river `53.3 m` off riverbeds).
- **`.fdat` Round-Trip (`--test-scope=fdat-roundtrip`, `2204×1268`):**
  - `Save1`: `13.5 MB` in `551 ms` (`added=63, dedup=76`). `Update2`: `19.4 MB` in `248 ms` (`copied=63, added=29, dedup=137`, `Peek 0 ms`).
  - `FLOBBY_UI_AUTO_SHOW`: `ShowLobbyUi=True OverlayVisible=True`. Offline Outfit #2 `2,414 ms` (`2,966 MB`), `RUBY_Idle@0.65→1.00s`, `Bonesy_Idle@1.70→2.05s`, `StopEmote → RUBY_Idle@0.35s`, `PLAY → .fpmap` `10,491 ms` (`4,809 MB`), hybrid `.fdat` hit + live fallback OK.

---

## `v4.2.77` — 2026-12-28 *(`USER` Handle Leak Fix + Map-Edge Sky Fix + `.fdat` Idle Persistence + `.fpmap` Spawn Camera)*
- **Win32 `USER` handles (`bug-diag-v4277`, 25 ms `kernel32.GetCurrentProcess()` monitor):**
  - **Before (`RIDEV_INPUTSINK` always on):** `USER = 84 → 823–921` during 8.4–9.6 s `.fpmap` load (`+86–230/s`, exhausting `10,000` handles → `Win32Exception 1158` on long live loads!).
  - **After (`RawMouseInput.SetEnabled(bool)` only while `_isLooking`):** **`PEAK = 80` flat** (`USER = 65–76`) across idle, `LoadingIndicator`/`ProgressRing`/`ProgressBar`, `Context.Pause()`, and `.fpmap` load (`0` growth!).
- **`.fdat` Round-Trip (`--test-scope=fdat-roundtrip`, `2204×1268`, emote active during save):**
  - **Initial Save / Incremental Update:** `12.6 MB` in `539 ms` (`added=55, dedup=76`) / `17.7 MB` in `236 ms` (`copied=55, added=25, dedup=133`, `Peek 0 ms`).
  - **Offline Load & Idle/Emote Check (`UEParse.Provider == null`):** Outfit #2 `2,169 ms` (`3,193 MB`), `RUBY_Idle@0.65→1.00s`, `Bonesy_Idle@1.35→1.70s`, Emote Slot 0 `Bob's Happy Dance@0.40s` → `StopEmote()` → **`RUBY_Idle@0.35s`**, standalone `Game` shell OK, `PLAY → .fpmap` `11,133 ms` (`TodH=12.50`, `4,969 MB`), hybrid `.fdat` hit + live fallback OK.
- **Sky/Cloud Edge Parity:** `c_y45_p25` / `c_y180_p25` vs `w_y45_p25` / `w_y180_p25` (`-1400, 140, 0`) identical; `GridRenderer` `calls=40 → 67`.
- **Spawn Camera:** `(-9080, 1024, 4439)` → **`(385, 417.8, 385)`** overlooking island.

---

## `v4.2.76` — 2026-12-28 *(Updatable `.fdat` Locker Pack + Always-Visible `Game` Tab + Hybrid Loading)*
- **Round-trip (`BP_Season4410Lobby` + `Locker_test.fdat` + `Winterfest4410_test.flobby` + `Vega_Terrain_test.fpmap`, `2204×1268`):**
  - **`.fdat` Initial Save (`O=1, BB=1, K=1, S=1, E=2`):** **`12.7 MB`** in **`571 ms`** (`added=55, dedup=74`).
  - **`.fdat` Incremental Update (+ 2nd outfit `SportsFashion`, raw copy-through):** **`17.8 MB`** in **`204 ms`** (`copied=55, added=25, dedup=131`, `Peek 0 ms`).
  - **Offline Load (`UEParse.Provider == null`):** `.flobby` **`208 ms`**, Outfit #2 + BB + Kicks + Bonesy **`2,380 ms` (`3,203 MB` RAM)**, Ruby parity **`MAE 5.76`** vs live, Emote Slot 0 offline playback OK.
  - **`PLAY` → Full `.fpmap` Match (`TodH=12.50`, `ActiveLutStrength=0`):** **`9,970 ms`** (`7,657 ms` map load, `5,046 MB` RAM, **`Mean RGB [98.2, 122.9, 152.1]`** vs standalone `[96.8, 121.6, 151.0]`).

---

## `v4.2.75` — 2026-12-28 *(Standalone `.flobby` + Offline `Game` Tab `PLAY → .fpmap`)*
- **Round-trip (`BP_Season4410Lobby` → `Winterfest4410_test.flobby` → `PLAY (Zero Build, Solo)` → `Vega_Terrain_test.fpmap`, `2204×1268`, `UEParse.Provider == null`):**
  - **`.flobby` Save:** **`13.9 MB`** (`Tex 13.1 MB / 37% of 35.4 MB`, `Geom 0.8 MB`, `NoTex ≈ 0.8 MB`) in **`379 ms`**.
  - **`.flobby` Peek / Offline Load:** **`13 ms`** / **`194 ms`** (`35` props, `33` textures, `2,902 MB` RAM).
  - **`PLAY` → Full `.fpmap` Match:** **`11,003 ms`** (`218,314` meshes, **`4,763 MB` RAM**).
  - **`Back to Lobby`:** verified clean transition back to `IsLobbyScene=True`, `ShowLobbyUi=True`.

---

## `v4.2.74` — 2026-12-28 *(Standalone `.fpmap` Offline Map Snapshot System)*
- **Round-trip (`Vega_Terrain`, `2204×1268`, `1,032` cells, `218,314` meshes, `130,999,582` tris, `12,142` `512px` textures, `128` terrain tiles, `93` water bodies, `UEParse.Provider == null`):**

| Metric | Live `v4.2.74` Load | **`.fpmap` Offline Load** | Delta / Notes |
|---|---:|---:|---|
| **Load Time (Full Map)** | `65,848 ms` | **`8,401 ms`** | **`7.84×` faster** |
| **Load Time (25 L0 + HLOD)** | — | **`7,460 ms`** | `5,191 MB` RAM |
| **Post-Load RAM** | `5,771 MB` | **`5,677 MB`** | **`-94 MB`** |
| **Archive Size (Full / NoTex)** | — | **`1,110.4 MB` / `530.1 MB`** | Saved in `16,550 ms` (`RAM_AFTER 6,348 MB`) |
| **Town Render (`2204×1268`)** | `324.4 FPS` (`v4.2.73`) | **`344.9 FPS` (`1% 249.6`, `P95 3.47 ms`)** | `MeanRGB [96.8, 121.6, 151.0]` vs `[96.7, 121.6, 150.9]` |

- **Section breakdown (`ZstdSharp.Port` level 2):** `Textures=580.3MB (40% of 1,448.0MB)` | `Terrain=365.1MB (27% of 1,338.2MB)` | `Geometries=151.6MB (42% of 361.8MB)` | `CellData=8.8MB (37% of 23.5MB)` | `Minimap=3.3MB` | `StringTable=0.9MB` | `Water=0.2MB` | `Materials=0.2MB`.

---

## `v4.2.73` — 2026-12-28 *(Cold Map Loading `-49.6%`, Lazy `IoPackage` Imports, `ScopedIoPackageCache`, Low-RAM Trim & `FlushPendingSort`)*
- **Full-map `watch-tour` (`Vega_Terrain`, `2204×1268`, `1,906` cells, `218,327` meshes, `131,018,764` tris, ZERO disk cache):**

| Metric | `v4.2.72` Baseline | W1 (GC + `StageB`) | W2 (Lazy `IoPkg` + `8192`) | W3 (`6.4 GB` cap) | **`v4.2.73` Final (`Ch=24`)** |
|---|---:|---:|---:|---:|---:|
| **`TotalWall`** | `82,788 ms` | `65,781 ms` | `40,687 ms` | `53,521 ms` | **`41,731 ms (-49.6%)`** |
| **`FULL_LOADED` RAM** | `5,837 MB` | `7,718 MB` | `8,634 MB` | `7,765 MB` | **`4,712 MB (-1,125 MB)`** |
| **`TEXTURES READY` `Td` / RAM** | `6,444 ms` / `7,196 MB` | `4,042 ms` / `8,708 MB` | `3,840 ms` / `6,558 MB` | `4,924 ms` / `6,499 MB` | **`3,407 ms` / `6,857 MB`** |
| **`GcCompact` (Gen2)** | `21,576 ms (16)` | `0 ms (0)` | `2,853 ms (1)` | `19,010 ms (6)` | `8,843 ms (3)` |
| **`ActorLoad` (sum thread-ms)** | `158,263 ms` *(W1)* | `158,263 ms` | `19,756 ms` | `67,844 ms` | `35,071 ms` |
| **`dGC` (0/1/2)** | `2,393 / 1,553 / 17` | `2,407 / 1,630 / 12` | `1,178 / 1,053 / 4` | `1,394 / 1,365 / 7` | **`1,299 / 1,272 / 5`** |

- **Frame-time / FPS legs (`v4.2.73` final, `2204×1268`):** `01_WF` **`590.7 FPS (1.61 ms)`** | `02_WF_H1` **`550.1 FPS (1.74 ms)`** | `03_WF_Ter1` **`501.0 FPS (1% 329.1, Max 4.11 ms, dGC 0/0/0)`** | `04_Map` **`281.5 FPS (3.44 ms)`** | `05_Map_VS` **`120.0 FPS (1% 118.2, P95 8.34 ms, Max 9.18 ms)`** | `06_Town` **`324.4 FPS (1% 245.7, P95 3.69 ms, Max 4.29 ms, GPU 3.01 ms, dGC 0/0/0)`** | `od_b_all yellow=0.8%`.

---

## `v4.2.72` — 2026-12-28 *(Lean `landscape_real_lit` + `shader_mdi_opaque_world_lit`, Zero-SFU Fresnel, Linear Static-Water SSR, `uViewProj` Scatter & Maximized `2204×1268`)*
- **Maximized `perf-bench` (`Vega_Terrain`, `2204×1268`, `Load = 57,089 ms`, `PeakRAM = 6,586 MB`, `FailedTex = 0`):**

| Scenario | `v4.2.71` (`2204×1268`) | **`v4.2.72` (`2204×1268`)** | Key GPU Pass Delta |
|---|---:|---:|---|
| `farm_wheat_close` | `262.9 FPS (GPU 3.50 ms)` | **`275.9 FPS (L2 280.4)`** | `Ter 0.99 → 0.88 ms (0.78 R1)`, `Msk 0.37 → 0.31 ms` |
| `dense_town_fence` | `340.4 FPS (GPU 2.78 ms)` | **`363.8 FPS (+6.9%, L1 366.2)`** | `Ter 0.64 → 0.60 ms`, `Opq 0.80 → 0.74 ms`, `Msk 0.52 → 0.44 ms` |
| `waterfall_l0_water` | `337.6 FPS (GPU 2.91 ms)` | **`361.7 FPS (+7.1%, L1 363.6)`** | **`Opq 0.85 → 0.63 ms (-25.9%)`, `Ter 0.53 → 0.44 ms`, `Wat 0.53 → 0.44 ms`** |
| `high_overview_hlod` | `347.0 FPS (GPU 2.87 ms)` | **`364.8 FPS (+5.1%, GPU 2.78 ms)`** | `Ter 0.92 → 0.84 ms`, `Opq 0.67 → 0.61 ms` |
| `camera_turn_sweep` | `323.4 FPS (1% 117.5)` | **`343.8 FPS (+6.3%, 1% 212.6)`** | `ShadowRebuilds = 0` |

- **Full-map `watch-tour` (`Vega_Terrain`, `2204×1268`, `218,305` meshes, `130,967,832` tris, `Load = 93,293 ms`):**
  - `01_WF_T0_Ter0_W0_H0`: **`561.1 → 595.3 FPS (+6.1%) | GPU 1.64 → 1.57 ms | Tris 645.5K`**
  - `02_WF_T0_Ter0_W0_H1`: **`447.5 → 531.0 FPS (+18.7%) | 1% 224.4 → 290.9 | GPU 2.17 → 1.80 ms`**
  - `03_WF_T0_Ter1_W0_H0`: `453.2 FPS | 1% 254.0 → 302.4 | MaxMs 25.87 → 3.81 ms | dGC 0/0/0`
  - `06_Town_T1_Uncap`: **`263.5 → 313.6 FPS (+19.0%) | 1% 171.1 → 206.8 | P95 4.80 → 3.80 ms | GPU 3.70 → 3.09 ms (-16.5%)`** (`Ter 0.55 → 0.40`, `Opq 1.19 → 1.01`, `Msk 0.31 → 0.26`, `AO 0.22 → 0.13`).
  - *Flagged for `v4.2.73`:* `05_Map_T1_HiZ_OFF_VS` hit a **`c0 sort=636.8 ms`** shadow sort spike immediately after streaming textures turned ON.

---

## `v4.2.71` — 2026-12-28 *(`ssao.frag` `-65%`, `MeshPartition` Guards, `common_atmosphere.glsl` Opts, `GpuMaterialData` 4B Reads, Dense Prop LOD & `0.28×/0.72×` LOD Transitions)*
- **Full-Map `watch-tour` (`Vega_Terrain`, `2204×1268`, `218,305` meshes, `130,967,832` tris, `Load = 85,561 ms`, `RAM = 5,907 MB` pre-tex / `5,573 MB` ter-ready / `7,378 MB` tex-ready):**

| Leg | `v4.2.70` | **`v4.2.71`** | Change |
|---|---:|---:|---:|
| `01_WF_T0_Ter0_W0_H0` | `522.6 FPS / 1.77 ms / 750.3K` | **`561.1 FPS / 1.64 ms / 682.6K`** | **`+7.4% FPS, -9.0% tris`** |
| `02_WF_T0_Ter0_W0_H1` | `420.8 FPS / 2.29 ms / 742.9K` | **`447.5 FPS / 2.17 ms / 643.0K`** | **`+6.3% FPS, -13.4% tris`** |
| `03_WF_T0_Ter1_W0_H0` | `449.8 FPS / 1% 197.0 / 2.09 ms / 1,366.6K` | **`486.5 FPS / 1% 254.0 / 1.93 ms / 1,161.4K`** | **`+8.2% FPS, 1% +28.9%, -15.0% tris`** |
| `04_Map_T1_HiZ_OFF_U` | `233.5 FPS / 4.15 ms / 3,514.8K` | **`242.8 FPS / 3.96 ms / 3,144.8K`** | **`+4.0% FPS, -0.19 ms GPU, -10.5% tris`** |
| `05_Map_T1_HiZ_OFF_VS` | `120.0 FPS / 4.63 ms / 3,674.3K` | **`120.0 FPS / 4.33 ms / 3,357.9K`** | **`-0.30 ms GPU (-6.5%), -8.6% tris`** |
| `06_Town_T1_Uncap` | `259.7 FPS / 3.75 ms / 3,228.3K / AO 0.43 ms` | **`263.5 FPS (269.0 in P2) / 3.70 ms / 2,658.9K / AO 0.15–0.22 ms`** | **`-569.4K tris (-17.6%), AO -49..65%`** |

  - `04_Map PASS_MS`: `Shd=0.05 TZ=0.05 Z=0.26 Ter=0.45 Opq=1.28 Msk=0.37 Ssr=0.06 Wat=0.24 AO=0.13 Blm=0.04 Post=0.10` (`Opq 1.44 → 1.28 ms`, `Msk 0.47 → 0.37 ms`; `L0 419K → 145K`, `H0 978K → 828K`).
  - `06_Town PASS_MS`: `TZ=0.09 Z=0.39 Ter=0.55 Opq=1.19 Msk=0.31 Grs=0.02 Sct=0.02 Ssr=0.05 Wat=0.02 Tr=0.03 AO=0.22 Blm=0.05 Post=0.10` (`L0 1,101K → 598K`, `Msk 301K → 216K`, `2S 337K → 227K`, `Imp 488 → 580`).
- **Official `perf-bench` Run 1 (`1042×694` main 4 scenes, `Load = 56,418 ms`, `PeakRAM = 7,089 MB`, `FailedTex = 0`):**
  - `farm_wheat_close`: **`458.8 FPS`** (`GPU 2.23 ms`, `DC 103 [-41.8%]`, `Tris 2,765K [-11.5%]`, `P95 2.88 ms [-22.2%]`, **PASS**)
  - `dense_town_fence`: **`666.9 FPS`** (`GPU 1.42 ms`, `DC 56 [-32.5%]`, `Tris 1,322K [-17.5%]`, `P95 2.04 ms`, **PASS**)
  - `waterfall_l0_water`: **`765.3 FPS` (record!)** (`GPU 1.24 ms`, `Wat 0.16 ms`, `DC 40 [-23.1%]`, `P95 1.63 ms [-29.4%]`, **PASS**)
  - `high_overview_hlod`: **`716.3 FPS` (record!)** (`GPU 1.43 ms`, `DC 48 [-27.3%]`, `Tris 1,084K [-21.4%]`, `P95 1.89 ms [-20.6%]`, **PASS**)
- **Official `perf-bench` Run 2 (full maximized `2204×1268` = `3.86×` pixels, `Load = 50,111 ms`, `PeakRAM = 6,835 MB`, `FailedTex = 0`):**
  - `farm_wheat_close 262.9 FPS (GPU 3.50 ms, Ter 0.99 ms)` | `high_overview_hlod 347.0 FPS (GPU 2.87 ms)` | `sky_only 1,444.9 FPS (0.69 ms)` | `camera_turn_sweep 323.4 FPS (ShadowRebuilds=0)` *(note: `sky_only` & `camera_turn_sweep` ran at `2204×1268` in both runs, causing the automated diff against the old `2026-12-25` `1042×694` baseline to flag `REGRESSION`)*.

---

## `v4.2.70` — 2026-12-28 *(`_auxListsDirty` `595.9 ms` Fix, Daytime `M_FarLights` Overdraw `-96.8%`, CSM Flight Throttle & Hi-Z A/B Rejection)*
- **Final `watch-tour` (`Vega_Terrain`, `2204×1268`, `218,305` meshes, `130,967,832` tris, `Load = 93,170 ms`, `ActualHz = 120.0005`, `RAM = 5,864 MB` pre-tex / `5,517 MB` ter-ready / `7,406 MB` tex-ready):**

| Leg | AvgFPS | 1%Low | P95ms | MaxMs | GPUms | RenTris | Shd# | DC | dGC | Notes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|
| `01_WF_T0_Ter0_W0_H0` | 522.6 | 115.3 | 2.56 | 30.64 | 1.77 | 750.3K | 3 | 6 | 1/1/0 | Cold post-load `cull`/`draw` spikes (`dGc=0/0/0`) |
| `02_WF_T0_Ter0_W0_H1` | 420.8 | 244.1 | 3.39 | 4.80 | 2.29 | 742.9K | 3 | 10 | 1/0/0 | Hi-Z ON cut only `10.0K` tris (`2` inst) |
| `03_WF_T0_Ter1_W0_H0` | **449.8** | **197.0** | **2.99** | **27.56** | **2.09** | 1,366.6K | 10 | 23 | 1/1/0 | vs pre-`_auxListsDirty`: `294.5 FPS / 1% 8.7 / Max 742.08 ms`! |
| `04_Map_T1_HiZ_OFF_U` | **233.5** | **135.3** | **5.34** | **18.10** | **4.15** | 3,514.8K | 188 | 48 | 1/1/0 | `Opq 1.31 Msk 0.45 Ter 0.41 Z 0.28 Wat 0.16 AO 0.10` |
| `05_Map_T1_HiZ_OFF_VS` | **120.0** | **114.7** | **8.56** | **8.85** | **4.63** | 3,674.3K | **160** | 49 | **0/0/0** | `Shd# 224 → 160 (-28.6%)` |
| `06_Town_T1_Uncap` | **259.7** | **202.3** | **4.47** | **6.09** | **3.75** | 3,228.3K | 1 | 69 | **0/0/0** | vs pre-fix `219.7 FPS / 4.43 ms` (**`+18.2%` FPS, `-15.3%` GPU!**) |

- **Overdraw (`town_close`, `2204×1268`, `M_FarLights` daytime skip + `M_Barrier_BoundsTranslucent` proxy):**
  - `od_b_mditrans`: `green 24.8% → 0.1%` | `yellow 3.3% → 1.2%` | `orange 0.3% → 0.0%` | `red 0.5% → 0.5%`
  - `od_b_all`: `green 47.4% → 73.9%` | **`yellow 24.9% → 0.8% (-96.8%)`** | `orange 3.4% → 1.2%` | `red 0.8% → 0.5%`
- **2-Pass GPU Hi-Z A/B (4-mip `4×` pyramid, parity `0.040–0.394%`):** *Kept OFF by default (`EnableGpuHiZCulling = false`)*: `Map 197.5 → 137.4 FPS (-30.4%, RenTris -3.3%)`, `Wall 271.7 → 209.3 FPS (-23.0%)`, `Town 229.0 → 149.7 FPS (-34.6%, RenTris -3.8%)`.

---

## `v4.2.69` — 2026-12-28 *(Fixed-Phase `Render→Flush→Pace→Swap`, `fenceRing[3]`, `RawMouseInput` & Full-Map `watch-tour`)*
- **`smooth-audit` (`Vega_Terrain`, `27,231` meshes, `Load = 57,468 ms`, `PeakRAM = 6,878 MB`, TRUE `SwapBuffers()` interval!):**
  - *All 6 locked `120 Hz` scenarios:* **`120.0 FPS | 1% 116.9–119.7 | P95 8.34–8.36 ms | Max 8.35–8.74 ms | Jitter 0.00–0.02 ms | EndSm 100% | MinSm 99–100% | Stut 0`**.
  - *Uncapped (`fenceRing[3]`, no redundant flush):* `T0_W0_G0_Uncap_Fly` **`765.2 FPS` (`EndSm 92%`)**, `T0_W0_G0_NoShd_Fly` **`774.7 FPS` (`EndSm 92%`)**, `T1_W1_G1_Uncap_Fly` **`513.4 FPS`** *(note `fenceRing[2]` + flush dropped uncapped to `416–424 FPS`; `fenceRing[3]` restored full peak!)*.
- **Full-Map `watch-tour` (`Vega_Terrain`, `2204×1268`, `218,305` meshes, `130,967,832` tris, `Load = 87,323 ms`, `ActualHz = 119.9962`, `DwmMiss = 0` on ALL 10 legs):**

| Leg | AvgFPS | 1%Low | P95ms | MaxMs | EndSm | MinSm | Stut | Jit | Ph (ms) | SwpMx | Shd# | DC | dGC |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---|
| `01_WF_Tex0_Ter0_VSync` | 120.0 | 77.6 | 8.34 | 21.74 | 100% | 0% | 0 | 0.00 | 1.6–6.2 | 0.1 | 4 | 6 | 1/1/0 |
| `02_WF_Tex0_Ter0_Uncap` | **574.9** | 343.2 | 2.26 | 4.27 | 93% | 52% | 0 | 0.27 | 0.0–8.3 | 0.3 | 4 | 6 | 1/0/0 |
| `03_WF_Tex0_Ter1_VSync` | 135.6 | 4.7 | 10.02 | 631.35 | 0% | 0% | 8 | 0.99 | 0.0–8.2 | 20.8 | 4 | 29 | 116/30/1 |
| `04_VM_Tex0_VSync` | 131.4 | 17.9 | 8.34 | 509.81 | 100% | 8% | 0 | 0.00 | 0.1–8.3 | 0.1 | 40 | 79 | 1/1/0 |
| `05_Map_Tex1_VSync_10s` | 125.3 | 98.8 | 8.34 | 28.39 | 100% | 28% | 0 | 0.06 | 0.0–8.3 | 0.2 | 224 | 50 | 2/1/0 |
| `06_Map_Tex1_Uncap_7s` | **229.0** | 156.7 | 5.61 | 7.11 | 90% | 73% | 0 | 0.89 | 0.0–8.3 | 0.2 | 242 | 49 | 0/0/0 |
| `07_Town_Close_VSync` | **120.0** | **119.2** | **8.34** | **8.44** | **100%** | **100%** | **0** | **0.01** | **4.9–5.0** | **0.1** | 2 | 70 | 0/0/0 |
| `08_Town_Close_Uncap` | **241.4** | 186.3 | 4.88 | 5.81 | 90% | 77% | 0 | 0.71 | 0.0–8.3 | 0.1 | 2 | 70 | 1/0/0 |
| `09_VM_Tex1_VSync` | **120.0** | **119.1** | **8.34** | **8.56** | **100%** | **100%** | **0** | **0.01** | **4.9–5.1** | **0.1** | 44 | 242 | 1/0/0 |
| `10_WF_Tex1_VSync` | **120.0** | **119.2** | **8.34** | **8.43** | **100%** | **100%** | **0** | **0.02** | **4.9–5.0** | **0.1** | 16 | 46 | 1/0/0 |

---

## `v4.2.68` — 2026-12-28 *(DWM `qpcVBlank` Fractional `119.9947 Hz` Phase-Lock, Static Drag `_soaTransposedMatrices` Fix & Skeletal Inspect/Move)*
- **`smooth-audit` (`Vega_Terrain`, `27,231` meshes, `Load = 52,174 ms` (`-3.9 s`), `PeakRAM = 6,779 MB`, `FailedTex = 0`):**
  - All 6 locked `120 Hz` scenarios (now phase-locked to real DWM `qpcVBlank` with `1.8 ms` safe lead ahead of composition edge):
    - `T1_W1_G1_120Hz_Fly`: **`120.0 FPS | 1% 120.0 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T0_W0_G0_120Hz_Town`: **`120.0 FPS | 1% 120.0 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T1_W1_G1_120Hz_Town`: **`120.0 FPS | 1% 120.0 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T1_W1_G1_120Hz_Orbit`: **`120.0 FPS | 1% 120.0 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T1_W1_G1_120Hz_Water`: **`120.0 FPS | 1% 119.6 | P95 8.33 ms | Max 8.37 ms | Jitter 0.01 | EndSm 100% | MinSm 100% | Stut 0`**
    - `Toggle_Live_120Hz`: **`120.0 FPS | 1% 119.9 | P95 8.33 ms | Max 8.35 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
  - Uncapped flight: `T0_W0_G0_NoShd_Fly` **`759.4 FPS (1% 507.9, EndSm 94%)`**, `T0_W0_G0_Uncap_Fly` **`745.6 FPS (EndSm 94%)`**, `T1_W0_G0_Uncap_Fly` **`603.8 FPS (EndSm 94%)`**, `T1_W1_G1_Uncap_Town` **`709.5 FPS (1% 444.5, EndSm 94%)`**.

---

## `v4.2.67` — 2026-12-27 *(Win11 `CreateWaitableTimerExW` High-Res Pacing, Truthful 3s Rolling `Smoothness %`, `DepthMask(true)` ViewMode Fix & Untextured/Water Opts)*
- **Windows 11 `smooth-audit` (`Vega_Terrain`, `27,231` meshes, `Load = 56,055 ms`, `PeakRAM = 6,825 MB`, `FailedTex = 0`):**
  - *Before (`Thread.Sleep` + `timeBeginPeriod(1)` on Win11 Build 26300):* ALL 6 locked `120 Hz` scenarios dropped to **`86.7–91.2 FPS | 1% Low 60.1–60.9 | P95 16.17–16.23 ms | Max 16.63–16.68 ms | Jitter 7.68–9.36 ms | EndSm 0% | MinSm 0% | Stut 32`**.
  - *After (`CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)`):*
    - `T1_W1_G1_120Hz_Fly`: **`120.0 FPS | 1% 119.9 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T0_W0_G0_120Hz_Town`: **`120.0 FPS | 1% 119.9 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T1_W1_G1_120Hz_Town`: **`120.0 FPS | 1% 120.0 | P95 8.33 ms | Max 8.33 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T1_W1_G1_120Hz_Orbit`: **`120.0 FPS | 1% 120.0 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `T1_W1_G1_120Hz_Water`: **`120.0 FPS | 1% 119.8 | P95 8.33 ms | Max 8.36 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
    - `Toggle_Live_120Hz`: **`120.0 FPS | 1% 120.0 | P95 8.33 ms | Max 8.34 ms | Jitter 0.00 | EndSm 100% | MinSm 100% | Stut 0`**
  - **Uncapped flight:** `T0_W0_G0_Uncap_Fly` `733.1 FPS (P95 1.70 ms, DC 15)`, `T0_W0_G0_NoShd_Fly` **`749.4 FPS (1% 516.0, EndSm 95%)`**, `T1_W1_G1_NoWPO_Fly` `515.7 FPS (EndSm 92%)`, `T1_W1_G1_Uncap_Town` `716.5 FPS (P95 2.10 ms, DC 52)`.
- **Lobby `ViewMode` Cycle (`BP_Season4410Lobby`, `1082×734`, `Redway Ruby`):** `Lit -> Normals -> Unlit -> Lit`: **`120.0 / 120.1 / 120.0 / 120.0 FPS (1% 114.3, GPU 1.29 ms, Jitter 0.00 ms, Miss 0.0%, Smooth 100%, DC 7, WS 3,388 MB, VRAM 3,273/8,192 MB [NVX])`**.
- **World Benchmark (`Vega_Terrain`, `1042×694`, `OVERALL_VERDICT: PASS`, `Load = 60,106 ms`, `PeakRAM = 6,735 MB (+7.5% WARN vs 6,266 MB)`, `WS = 5,217 MB`, `VRAM = 4,999/8,192 MB [NVX]`, `GC/s = 0/0/0`, `Fence = 0.00 ms`, `Bodies:47`):**

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC (vs base) | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | 436.1 | **302.1** | **2.93** (`-20.8%`) | **104** (`-41.2%`) | 2 847 718 | `GPU 2.37ms`: `Opq 0.57`, `Sct 0.36`, `Ter 0.31`, `OZ 0.46`, `Wat 0.05`, `Grs 0.04` |
| `dense_town_fence` | 624.7 | **393.1** | **2.12** (`-5.4%`) | **57** (`-31.3%`) | 1 592 670 | `GPU 1.58ms`, `Wat 0.03` |
| `waterfall_l0_water` | **729.5** | **435.9** | **1.85** (`-19.9%`) | **41** (`-21.2%`) | 480 756 | **`GPU 1.28ms`**, `Wat 0.17` |
| `high_overview_hlod` | 647.2 | **411.5** | **2.03** (`-14.7%`) | **49** (`-25.8%`) | **1 146 946** (`-16.8%`) | `GPU 1.64ms`, `Wat 0.09` |
| `sky_only` | 1 881.9 | **1 032.3** | 0.75 | **10** (`-44.4%`) | 32 098 | **`Wat 0.00ms`** |
| `camera_turn_sweep` | 541.9 | 191.4 | **2.77** (`-10.4%`) | **98** (`-37.2%`) | 2 679 453 | `ShadowRebuilds=0` |

*(Baseline diff vs `2026-12-25` `6,266 MB`: `5/7 PASS`, `dense_town_fence P50 +0.17 ms WARN`, `PeakRAM +7.5% WARN`.)*

---

## `v4.2.63` — 2026-12-27 *(Backbling/Cape Socket Fix & Official UE5 `OrientAndScale` Emote Retargeting)*
- **60 FPS Emote Foot-Slide Audit (`--test-scope=char-rig-diag`, Ruby `F_MED_Street_Fashion_Red`):**
  - `EID_PearlTaffyOpera` (`Maggots For Brains`, `RetargetSource=SK_M_Female_Base_Skeleton`): **`PLANTED_60fps 0.84 -> 0.07 cm/f (-91.7%)`** (`241` planted frames vs `11`; `pelvisXZ (0,0) -> (42.9,30.1) cm`).
  - `EID_DanceMoves` (`RetargetSource=MPR_SK_M_MALE_Base_Skeleton`): **`PLANTED_60fps 2.01 -> 0.37 cm/f (-81.6%)`** (`120` planted frames vs `27`; `max 5.54 -> 2.82 cm`).
  - `EID_BoogieDown`: `60` planted frames restored (`pelvisXZ (0,0) -> (2.2,15.5) cm`, `0.50 cm/f`).
- **Lobby (`BP_Season4410Lobby`, `1042×694`, Ruby + Bonesy):** **`UI_OFF = 120.1 FPS | UI_ON = 120.0 FPS | GpuMs = 1.26 ms`** (`LutLoaded=True`, `CookedLights=1`, Bonesy `71` poses, `blinks=True`, `19` dynamic bones).
- **World rendering unchanged** from `v4.2.62` (zero shader/culling/world-pipeline changes; skipped redundant full `perf-bench`).

---

## `v4.2.62` — 2026-12-27 *(Shared `common_static_water.glsl` + `water_static_mdi` with `Matrix4.Transpose` Fix: `51 -> 4` Full-Map Water DCs, `waterfall_l0_water = 746.0 FPS` Record!)*
- **Full-Map `full-audit` (`Vega_Terrain`, `2202×1274`, `218,305` meshes, `102.4 s`, **`RAM = 5,609 MB`**):**
  - `U_TexON_Uncap_Still`: **`168.5 -> 179.5 FPS (+11.0)` | `DC 267 -> 220 (-47)` | `Wat 0.35 -> 0.20 ms (-42.9%)` | `Gpu 5.65 -> 5.44 ms`**
  - `U_TexON_Uncap_Fly`: **`182.1 -> 193.2 FPS (+11.1)` | `DC 156 -> 115 (-41)` | `Wat 0.72 -> 0.56 ms (-22.2%)` | `Gpu 5.55 -> 5.04 ms`**
  - `U_TexON_NoInland` (`216` DC) vs `Still` (`220` DC): all `42` static water meshes + lakes/rivers/pools take **`4` DCs total** (`-92.2%` vs `51`!). `U_TexON_NoWater` **`Wat = 0.00 ms`**. `U_TexON_NoTrans` `DC 178 -> 131 (-47)`.
  - `U_TexON_P120_Fly`: **`120.0 FPS | 1% 110.9 | Max 9.04 ms | EndSm 99% | MinSm 97% | Stut 0`** (`DC 115`, `Wat 0.44 ms`).
  - `U_TexOFF_P120_Fly`: **`120.0 | 1% 112.7 | Max 9.06 ms | EndSm 100% | MinSm 98% | Stut 0`**.
  - `full_user_spot_lit.jpg`: 100% spotless (blue sky fan from `v4.2.61` un-transposed SSBO completely resolved).
- **World Benchmark (`Vega_Terrain`, `1042×694`, `OVERALL_VERDICT: PASS`, `Load = 54,865 ms`, `PeakRAM = 6,450 MB (+2.9% PASS)`, `WS = 5,237 MB`, **`VRAM = 4,059/8,192 MB [NVX]`**, `GC/s = 0/0/0`, `Fence = 0.00 ms`, `Bodies:47`):**

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC (vs base) | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | **449.1** | 234.1 | **3.00** (`-18.9%`) | **104** (`-41.2%`, **`W:13->7`**) | 2 843 198 | `GPU 2.23ms`: `Opq 0.48`, `Sct 0.40`, `Ter 0.36`, `OZ 0.34`, **`Wat 0.04`**, `Grs 0.03` |
| `dense_town_fence` | **642.5** | 374.9 | **2.20** (`-1.8%`) | **57** (`-31.3%`, **`W:12->7`**) | 1 592 670 | `GPU 1.53ms`, `Wat 0.03` |
| `waterfall_l0_water` | **746.0** *(record!)* | **432.2** | **1.93** (`-16.5%`) | **41** (`-21.2%`, **`W:8->6`**) | 480 756 | **`GPU 1.32ms (-12.6%)`**, **`Wat 0.16ms (-30.4%)`** |
| `high_overview_hlod` | **668.3** | **343.5** | **2.20** (`-7.6%`) | 49 (`-25.8%`) | **1 146 946** (`-16.8%`) | `GPU 1.46ms`, **`Wat 0.09ms`** |
| `sky_only` | **2 017.6** | 851.6 | 0.76 | 10 (`-44.4%`) | 32 098 | **`Wat 0.00ms`** |
| `camera_turn_sweep` | **565.1** | **299.9** | **2.67** (`-13.6%`) | **98** (`-37.2%`) | 2 680 209 | `ShadowRebuilds=0` |

*(Baseline diff vs `2026-12-25` `6,266 MB`: `6/7 PASS`, `dense_town_fence P50 +0.13 ms WARN`, `PeakRAM +2.9% PASS`.)*

---

## `v4.2.60` — 2026-12-27 *(Pure `EGpuPass.Water` Timing, `Bodies:47` & `RigCols`, `landscape.frag` Hole-Closer Gate, `Rebuild Terrain & Grass`, All-Time Low `PeakRAM = 6,192 MB`, `v43.12` Desert Lobby)*
- **Full-Map `full-audit` (`Vega_Terrain`, `2202×1274`, `218,305` meshes, `104.5 s`, `RAM = 5,700 MB`):**
  - **Pure `EGpuPass.Water` (detached from `SkyDome` & `SsrBlit`):** `U_TexOFF_NoWater` **`Wat = 0.00 ms`**, `U_TexON_NoWater` **`Wat = 0.00 ms`**, `U_TexOFF_Uncap_Still` `0.20 ms` (`NoOcean 0.14 ms`, `NoInland 0.08 ms`), `U_TexON_Uncap_Still` `0.35 ms` (`NoOcean 0.34 ms`, `NoInland 0.07 ms`), `Lake_All` `0.03 ms` (`NoInland 0.02 ms`, `NoSSR 0.01 ms`).
  - **Uncapped full-map `Tex=OFF` jump:** `Uncap_Still 175.6 -> 183.6 FPS`, `NoWater 184.0 -> 195.1 FPS`, `NoTer 196.8 -> 204.5 FPS`, `NoOcean 177.7 -> 186.3 FPS`, `NoInland 179.6 -> 188.4 FPS`.
  - **Locked `120 Hz`:** `U_TexON_Dwm_Fly` **`120.0 FPS | 1% 111.4 | Max 9.00 ms | EndSm 99% | MinSm 97% | Stut 0`**, `U_TexOFF_P120_Fly` **`120.0 | 1% 112.3 | Max 8.94 ms | EndSm 99% | Stut 0`**, `U_TexOFF_Dwm_Still` **`120.0 | 1% 112.0 | Max 9.12 ms | EndSm 98% | Stut 0`**. (Single natural post-load Gen1 GC `25.2 ms` remained on `U_TexON_Dwm_Still`.)
- **World Benchmark (`Vega_Terrain`, `1042×694`, `OVERALL_VERDICT: PASS`, `Load = 55,439 ms`, **`PeakRAM = 6,192 MB`** **`-288 MB` vs `v4.2.59` / `-1.2%` vs `v4.2.31` — NEW ALL-TIME LOW!**, `WS = 5,241 MB`, `VRAM = 4,245/8,192 MB [NVX]`, `GC/s = 0/0/0`, `Fence = 0.00 ms`, `Bodies:47`):**
  - *(Note: intermediate `v4.2.60` run with `TrimWorkingSetBackground()` at `WorldStreaming:896` spiked `PeakRAM` to `7,149 MB`; keeping `TrimWorkingSet()` during load screen restored `6,192 MB`.)*

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | 431.5 | 232.8 | 3.29 (`-11.1%`) | 110 (`wb=34`) | 2 848 684 | **`GPU 2.13ms (-8.6%)`**: `Opq 0.57`, `Sct 0.44`, **`Ter 0.31 (-16.2%)`**, `OZ 0.30`, `Wat 0.05`, `Grs 0.03` |
| `dense_town_fence` | 642.1 | 376.4 | 2.20 (`-1.8%`) | 62 | 1 598 532 | **`GPU 1.45ms`**, `Wat 0.03` |
| `waterfall_l0_water` | **718.0** | **401.1** | **2.04** (`-11.7%`) | 43 | 481 242 | `GPU 1.51ms`, **`Wat 0.23 (-14.8%)`** |
| `high_overview_hlod` | 662.3 | **320.3** | 2.21 (`-7.1%`) | 49 | **1 146 946** (`-16.8%`) | **`GPU 1.45ms`**, `Wat 0.11` |
| `sky_only` | **2 011.8** | 880.2 | 0.76 | 10 | 32 098 | **`Wat 0.00ms`** |
| `camera_turn_sweep` | **571.0** | 293.3 | **2.73** (`-11.7%`) | 101 | 2 680 689 | `ShadowRebuilds=0` |

*(Baseline diff vs `2026-12-25` `6,266 MB`: `6/7 PASS`, `dense_town_fence P50 +0.13 ms WARN`, **`PeakRAM -1.2% PASS`**.)*

---

## `v4.2.59` — 2026-12-27 *(2-Frame Fence Ring, Drift-Free `Mode 0` Pacer, Separate Ocean/Inland Water Toggles, Water Dedup `129 -> 83`, `water.frag` LOD1/SSR Tightening & `FlagStructural` Fix)*
- **Full-Map `full-audit` (`Vega_Terrain`, `2202×1274`, all `1,906` cells, `218,305` meshes, `130,967,832` tris, `Load = 100,783 ms`, `RAM = 5,651 MB`):**
  - **Water deduplication:** `Local 129 -> 83` (`Slurp 24 -> 14`, **0** duplicate lakes/rivers/pools; only `OceanHorizonRingx4` shares a display name). `VisibleNow=46`, `StaticVis=42`.
  - **Pacing & 2-frame fence ring (`v4.2.58 -> v4.2.59`):**
    - `U_TexOFF_Dwm_Still`: `113.9 -> 120.0 FPS | 1% Low 48.4 -> 110.5 | Max 27.95 -> 9.12 ms | EndSm 52% -> 98% | Stut 4 -> 0`
    - `U_TexOFF_P120_Fly`: **`120.0 FPS | 1% Low 111.8 | Max 8.98 ms | EndSm 100% | MinSm 97% | Stut 0`**
    - `U_TexON_Dwm_Fly`: `119.2 -> 120.0 FPS | 1% Low 70.3 -> 109.9 | Max 16.88 -> 9.14 ms | EndSm 76% -> 99% | MinSm 96% | Stut 0` (`fnc=0.01 ms`)
    - `U_TexON_P120_Fly`: **`120.0 FPS | 1% Low 111.2 | Max 9.12 ms | EndSm 99% | MinSm 97% | Stut 0`** (`fnc=0.00 ms`)
    - `U_TexON_Dwm_Still`: `113.3 -> 118.8 FPS | 1% Low 59.6 -> 68.8 | EndSm 34% -> 87% | Stut 5 -> 1` *(single post-load Gen1 GC `gcp=22.23 ms`, `dGc=1/1/0`)*
    - `U_TexOFF_Dwm_Fly`: `120.0 FPS | 1% Low 93.3 | Max 14.31 ms | EndSm 99% | MinSm 48% | Stut 0` *(single transient frame)*
  - **Uncapped full-map user spot (`2202×1274`):** `TexOFF 175.6` (`Fly 190.2`), `TexON 173.5 (DC 267, Wat 0.48 ms)` | `NoInland 178.7 (DC 216, Wat 0.21 ms)` | `NoWater 181.4 (DC 211, Wat 0.15 ms)` | `NoTrans 178.7 (DC 178)` | `TexON Fly 188.0 (Gpu 5.28 ms, Wat 0.73 ms)` | `Lake_All 213.9 (Wat 0.08 ms)` | `Lake_NoInland 214.7 (0.07 ms)` | `Lake_NoSSR 218.8 (0.02 ms)`. *(`_gridRenderer` sky dome is timed inside `EGpuPass.Water`.)*
- **World Benchmark (`Vega_Terrain`, `1042×694`, `OVERALL_VERDICT: PASS`, `Load = 54,897 ms`, `PeakRAM = 6,480 MB` **`-478 MB` vs `v4.2.58`**, `WS = 5,193 MB`, `DiskW = 41 MB`, `VRAM = 4,248/8,192 MB [NVX]`, `GC/s = 0/0/0`, `Pause = 0.0 ms/s`, `Fence = 0.00 ms`):**
  - **Interaction Stats:** `ObjExcl: ON | Scan 22.9 ms | 10,491/14,852 OBB (82,029 cells)`, `Grass: Gen 1,126.6 ms | Kept 1,102.6K`, `Scatter: Gen 1,195.5 ms | Kept 715.2K`, `Water: Build 43.8 ms | Ocean:1` (`Bodies:0` telemetry quirk — counts only `LoadMapTerrain`-spawned bodies after `WorldStreaming` dedup; actual `wb=34`!).

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | 443.7 | 281.6 | 3.25 | **109** (`wb=34`, `-47.7%` vs `65`) | 2 848 684 | `GPU 2.33ms`: `Opq 0.56`, `OZ 0.45`, `Sct 0.43`, `Ter 0.37`, `Wat 0.06`, `Grs 0.05` |
| `dense_town_fence` | 634.4 | 375.0 | 2.35 | 62 | 1 592 670 | `GPU 1.47ms` (-3.3%) |
| `waterfall_l0_water` | 690.4 | 301.2 | 2.44 | 43 | 481 242 | `GPU 1.53ms`, **`Water 0.27ms (-12.9%)`** |
| `high_overview_hlod` | 656.8 | 181.1 | 2.24 | 49 | **1 146 946** (`-8.3%` / `-16.8%` vs base) | **`GPU 1.45ms (-7.1%)`**, **`Water 0.11ms (-31.3%)`** |
| `sky_only` | 1 724.2 | 1 101.5 | 0.76 | 10 | 32 098 | — |
| `camera_turn_sweep` | 561.9 | 293.8 | 2.79 | 101 | 2 679 933 | `ShadowRebuilds=0` |

*(Baseline diff vs `2026-12-25` `6,266 MB`: `6/7 PASS`, `dense_town_fence P50 +0.15 ms WARN`, **`PeakRAM +3.4% PASS`**.)*

---

## `v4.2.58` — 2026-12-27 *(Smoothness & Stutter Overhaul: Instant `ShowTerrain` Toggle, Off-Thread Water/Occlusion Prep, Non-Blocking GC, Scratch Sort Reuse & Zero-Alloc `GpuProfiler`)*
- **Smoothness Matrix (`smooth-audit`, `Vega_Terrain`, `27,231` meshes, per-frame motion):**
  - `T1_W1_G1_120Hz_Town`: **`79.0 -> 120.0 FPS` | `1% Low 8.6 -> 113.8` | `Max 116.39 -> 8.81 ms` | `Stut 6 -> 0` | `EndSm 42% -> 99%` | `MinSm 0% -> 98%` | `dGC 0/0/0`**
  - `T1_W0_G0_Uncap_Fly`: `300.6 -> 554.5 FPS` (`1% Low 10.7 -> 174.7`, `P95 5.42 -> 2.74 ms`, `Stut 14 -> 1`, `cmd 54.11 -> 0.00 ms`, `batch 5.40 -> 0.06 ms`, `Gen2 1,060.87 ms` freeze eliminated!)
  - All 6 locked `120 Hz` scenarios (`Fly`, `Town OFF/ON`, `Orbit`, `Water`, `Toggle_Live`): **`119.9–120.0 FPS | Stut 0 | EndSm 98–99% | MinSm 96–98%`**
  - Note: 1 transient uncapped OS/driver stall (`wat=9.62 ms` inside `_gridRenderer` on `T0_W0_G0_Uncap_Fly`, `dGC 0/0/0`) and 1 post-load Gen1 GC (`20.88 ms`) on `T1_W0_G0_Uncap_Fly` occurred ~2 s after `LoadMapTerrain`.
- **World Benchmark (`Vega_Terrain`, `1042×694`, `Load = 48,203 ms` `-9.8 s`, `PeakRAM = 6,958 MB` `-826 MB` vs `v4.2.57` / `WS = 5,230 MB`, `DiskW = 41 MB`, `Meshes = 27,712`, `Tris = 68,664,650`, `FailedTex = 0`, `VRAM = 3,963/8,192 MB [NVX]`, `GC/s = 0/0/0`, `Pause = 0.0 ms/s`):**
  - **Interaction Stats:** `ObjExcl: ON | Scan 21.2 ms (-42%) | 10,491/14,852 OBB (82,029 cells)`, `Grass: Gen 961.2 ms | Kept 1,102.6K | Drop Obj:4.4K Wat:82.5K`, `Scatter: Gen 1,100.4 ms | Kept 715.2K | Drop Obj:12.4K Wat:0.6K`, `Water: Build 39.1 ms (-26%) | Ocean:1 Bodies:46`.

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | **461.0** (+1.4%) | **354.9** (+1.3%) | **2.59** (-30.0% vs base) | 110 (W `13`) | 2 856 146 | `GPU 2.25ms`: `Opq 0.54`, `Sct 0.43`, `Ter 0.39`, `Grs 0.03`, `Wat 0.06` |
| `dense_town_fence` | **645.9** | **326.5** | **2.05** (-8.5% vs base) | 62 | 1 596 590 | `GPU 1.52ms` |
| `waterfall_l0_water` | **701.6** (+1.5%) | **500.2** (+4.6%) | **1.78** (-22.9% vs base) | 43 | 481 353 | `GPU 1.44ms`, `Water 0.31ms` |
| `high_overview_hlod` | **659.1** (+0.7%) | **478.0** (+1.6%) | **1.86** (-21.8% vs base) | 49 | 1 251 289 | `GPU 1.56ms` |
| `sky_only` | **2 057.1** | **1 018.1** | **0.70** | 10 | 32 098 | — |
| `camera_turn_sweep` | **578.0** | **350.7** | **2.45** (-20.7% vs base) | 101 | 2 687 614 | `ShadowRebuilds=0` |

*(Baseline diff vs `2026-12-25` `6,266 MB`: `5/6 PASS`, `dense_town_fence P50 +0.12 ms WARN`, `PeakRAM +11.0% REGRESSION` vs old baseline while steady `WS = 5,230 MB` and `-826 MB` vs `v4.2.57`.)*

---

## `v4.2.57` — 2026-12-27 *(Attached Head Grounding, Fixed `2×8` `STAT GPU [ADV]`, Collisions Gizmos & Grass/Water Interaction Profiler)*
- **Lobby (`BP_Season4410Lobby`, `1042×694`):** **`UI_OFF = 120.0 FPS | UI_ON = 120.0 FPS | GpuMs = 1.48 ms | P99 = 9.09 ms`** (`STYLE_AUTOCLOSE_OK=True`, `ClickThrough=True`, `WsExTransparent=True`).
- **World Benchmark (`Vega_Terrain`, `1042×694`, `Load = 58,005 ms`, `PeakRAM = 7,784 MB`, `DiskW = 41 MB`, `Meshes = 27,712`, `Tris = 68,664,650`, `FailedTex = 0`, `VRAM = 3,796/8,192 MB [NVX]`):**
  - **Grass / Water / Collision Interaction Stats:** `ObjExcl: ON | Scan 36.5 ms | 10,491/14,852 OBB (82,029 cells)`, `Grass: Gen 1,026.5 ms (thread-sum) | Kept 1,102.6K | Drop Obj:4.4K Wat:82.5K`, `Scatter: Gen 1,079.0 ms (thread-sum) | Kept 715.2K | Drop Obj:12.4K Wat:0.6K`, `Water: Build 52.8 ms | Ocean:1 Bodies:46`.

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | **454.7** (+5.5%) | **350.5** (+25.7%) | **2.64** | 110 (W `13`) | 2 851 626 | `GPU 2.19ms`: `Opq 0.54`, `Sct 0.40`, `Ter 0.32`, `Grs 0.04`, `Wat 0.07` |
| `dense_town_fence` | **655.2** (+4.6%) | **456.8** (+50.7%) | **1.91** | 62 | 1 596 590 | `GPU 1.49ms` |
| `waterfall_l0_water` | **691.3** (+0.9%) | **478.3** (+17.2%) | **1.78** | 43 | 481 353 | `GPU 1.38ms` |
| `high_overview_hlod` | **654.7** (+2.6%) | **470.5** (+162.7%) | **1.87** | 49 | 1 251 289 | — |
| `sky_only` | **2 168.2** (+101.4%!) | **1 123.1** (+85.9%) | **0.71** | 10 | 32 098 | *(confirmed `v4.2.54` `1,076.8` was transient)* |
| `camera_turn_sweep` | **580.7** (+5.0%) | **362.9** (+23.9%) | **2.53** | 101 | 2 687 614 | `ShadowRebuilds=0` |

---

## `v4.2.53` – `v4.2.54` — 2026-12-27 *(Shared `common_shadows.glsl`, `acesFilm` Fix, `UTextureCube` IBL, Niagara Translator & Left-Column Locker Pickers)*
- **Key changes:** `SceneEnvironmentLoader` + `LoadColorGradingLut` + `UTextureCube` `Rgba16f` IBL panorama (`0`-cost bypass in Legacy mode), `ExportContext.Niagara.cs` (`Sprite`/`Ribbon`/`MeshProxy`, HDR `EmissiveGain`, 8 motion kinds, standalone preview), `common_shadows.glsl` (4-shader dedup), `shader_mdi_opaque.frag` `common_aces.glsl` highlight rolloff fix, left-column `LobbyCosmeticPicker`/`LobbyStylePicker` (`41397`), `WRAPS`/`INSTRUMENTS`/`SCREENS` Locker pages, and Backbling/Pickaxe `+` style badges + `RichColor` swatches.
- **Lobby (`BP_Season4410Lobby`, `1042×694`, `v4.2.54`):** **`UI_OFF = 120.0 FPS | UI_ON = 120.0 FPS | GpuMs = 1.33 ms`** (`ClickThrough=True`, `WsExTransparent=True`, `LutLoaded=True`, `Tex Fail=0`, `DC=7`, `WS=3,745 MB`, `VRAM=2,429/8,192 MB [NVX]`).
- **World Benchmark (`Vega_Terrain`, `1042×694`, `v4.2.53` shaders, `Load = 58,376 ms`, `PeakRAM = 6,373 MB` `-502 MB` vs `v4.2.44`!, `DiskW = 81 MB`, `Meshes = 27,712`, `Tris = 68,664,650`, `FailedTex = 0`, `VRAM = 4,130/8,192 MB [NVX]`):**

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | 430.9 | 278.8 | 3.08 | 110 (W `13`) | 2 851 626 | `GPU 2.26ms`: `Sct 0.54`, `Opq 0.49`, `Ter 0.37`, `Grs 0.03`, `Wat 0.07` |
| `dense_town_fence` | 626.3 | 303.1 | 2.25 | 62 | 1 596 590 | `GPU 1.60ms` |
| `waterfall_l0_water` | 685.3 | 408.0 | 1.98 | 43 | 481 353 | `GPU 1.35ms`, `Water 0.33` |
| `high_overview_hlod` | 638.4 | 179.1 | 2.15 | 49 | 1 251 289 | `GPU 1.57ms`, `Sct 0.00` |
| `sky_only` | 1 076.8 | 604.3 | 1.17 | 10 | 32 098 | *(transient `CPU OpqZ=0.41ms` anomaly — re-check idle)* |
| `camera_turn_sweep` | 553.3 | 293.0 | 2.76 | 101 | 2 686 858 | `ShadowRebuilds=0` |

---

## `v4.2.44` — 2026-12-27 *(Real `ShadingModel` Fix: Killed Uber-Bitmask `ClearCoat`, `Hair`/`Cloth`/`Eye` GLSL)*
- **Key changes:** Fixed `Ue5MaterialAnalyzer` uber-bitmask bug (`M_FN_Character_MASTER=822`, `M_CharacterParent_2023=310`, `M_FurParent_2025=310` no longer stamp `ClearCoatWeight=0.85` on bodies/cloth/fur/world props), packed 3-bit `ShadingModelId` into `emissivePad.y` bits `27..29` (0 extra VRAM), added `common_shading_models.glsl` (calibrated Kajiya-Kay `MSM_Hair`, Ashikhmin/Charlie `MSM_Cloth`/Fur, non-Companion `MSM_Eye` cornea), deduplicated `shader.frag` `computeClearCoatLobe`.
- **Lobby (`BP_Season4410Lobby`, `1042×694`):** **`UI_OFF = 120.0 FPS | UI_ON = 120.0 FPS | GpuMs = 1.23 ms`** (`DC = 7`, `WS = 3,489 MB`, `VRAM = 2,413/8,192 MB [NVX]`, Ruby hair/hoodie/skin & Bonesy plush fur/eyes visually spotless).
- **World Benchmark (`Vega_Terrain`, `1042×694`, `Load = 55,954 ms`, `PeakRAM = 6,875 MB` `-298 MB` vs `v4.2.42`, `DiskW = 51 MB`, `Meshes = 27,712`, `Tris = 68,664,650`, `FailedTex = 0`, `VRAM = 4,136/8,192 MB [NVX]`, `OVERALL_VERDICT: PASS`):**

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC (vs `v4.2.31`) | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | **463.0** | **318.9** (+7.4%) | **2.86** (-22.7%) | **110** (`-37.9%`, W `13`) | 2 856 146 (-8.6%) | `GPU 2.10ms`: `Opq 0.45ms (-8%)`, `Sct 0.40ms`, `Ter 0.37`, `Grs 0.03`, `Wat 0.08` |
| `dense_town_fence` | **674.9** | **437.0** | **2.03** (-9.4%) | **62** (`-25.3%`) | 1 596 590 | `GPU 1.50ms` |
| `waterfall_l0_water` | **708.1** (+10.5%) | **448.5** (+153%!) | **1.95** (-15.6%) | **43** (`-17.3%`) | 481 353 | `GPU 1.30ms (-11.6%)`, `Water 0.29ms` |
| `high_overview_hlod` | **663.2** (+9.3%) | **357.3** (+99.6%!) | **2.12** (-10.9%) | **49** (`-25.8%`) | 1 251 289 (-9.2%) | `GPU 1.46ms (-17.0%)`, `Sct 0.00ms` |
| `sky_only` | **1 967.2** (+7.0%) | **625.4** | **0.73** (+1.4%) | **10** (`-44.4%`) | 32 098 | — |
| `camera_turn_sweep` | **583.3** (+7.0%) | **206.8** | **2.60** (-15.9%) | **101** (`-35.3%`) | 2 687 614 (-6.5%) | `ShadowRebuilds=0` |

---

## `v4.2.42` — 2026-12-27 *(Ground Scatter Opts `0.62 -> 0.40 ms`, `farm_wheat_close +20.2% FPS`, `ShadingModel` Routing)*
- **Key changes:** Cross-tile `LOD0 -> LOD1 + MinDistSq` front-to-back sorting in `GroundScatterRenderer`, `Wheat MaxDistance 240 -> 145 m`, tightened `scatterLodDist` (`Wheat 34->18m`, `Wildflowers 22->14m`, `FallenLeaves 24->14m`, `Pebbles 16->12m`), kept `Early-Z` prepass ON (A/B at `2204×1268` proved Ground Scatter is **fragment/overdraw-bound**, scaling `~3.1×` with pixel count!), wired `EMaterialShadingModel` (`MSM_Hair`, `MSM_ClearCoat`) + decoded `MSM_Eye`/`MSM_Cloth`/`MSM_SubsurfaceProfile`, added `Res={w}x{h}` logging to `perf-bench`.
- **World Benchmark (`Vega_Terrain`, `1042×694`, `Load = 53,332 ms`, `PeakRAM = 7,173 MB` transient / steady-state `WS = 5,222 MB` vs `5,223 MB` in `v4.2.41`, `DiskW = 41 MB`, `Meshes = 27,712`, `Tris = 68,664,650`, `FailedTex = 0`, `VRAM = 4,014/8,192 MB [NVX]`):**

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC (vs `v4.2.31`) | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | **478.1** (+20.2%) | **296.8** (+11.2%) | **2.67** (-27.8%!) | **109** (`-38.4%`, W `13`) | 2 855 390 (-8.6%) | `GPU 2.07ms (-16%)`: **`Sct 0.40ms (-35.5%)`**, `Opq 0.49`, `Ter 0.33`, `Grs 0.03`, `Wat 0.06` |
| `dense_town_fence` | **712.2** (+7.4%) | **485.3** (+27.7%) | **1.87** (-16.5%) | **62** (`-25.3%`) | 1 602 452 | `GPU 1.32ms` |
| `waterfall_l0_water` | **640.7** | **177.3** | **2.33** (+0.9%) | **43** (`-17.3%`) | 481 353 | `GPU 1.47ms`, `Water 0.31ms` |
| `high_overview_hlod` | **607.0** (+6.6%) | **179.0** (`STAT: 333.6`) | **2.47** (+3.8%) | **49** (`-25.8%`) | 1 251 289 (-9.2%) | **`Sct 0.00ms (-100%!)`**, `GPU 1.76ms` |
| `sky_only` | **1 838.1** | **808.1** | **0.78** | **10** (`-44.4%`) | 32 098 | — |
| `camera_turn_sweep` | **545.0** (+14.4%) | **291.9** (+21.1%) | **2.93** (-5.2%) | **101** (`-35.3%`) | 2 686 858 (-6.5%) | `ShadowRebuilds=0` |

*(Visual check: `world_Vega_Terrain_lit.jpg` confirmed lush continuous golden wheat across the farm fields with zero bald patches or pop-in seams. Note `PeakRAM` transient GC spike flagged `REGRESSION` vs `6,266 MB`, while steady-state `WS` stayed flat at `5,222 MB`.)*

---

## `v4.2.41` — 2026-12-27 *(Water MDI `72 -> 13`, `STAT GPU [ADV]` + Smoothness, Click-Through Fix, Grass/Scatter/Terrain Opts)*
- **Key changes:** Win32 `WS_EX_TRANSPARENT` click-through fix for `stat gpu`, 3-state `OFF/BASIC/ADV` Bottleneck Hunter profiler (camera/pacing smoothness, UI/app timings, VRAM `NVX/ATI`, GC pauses, polygons/culling), `GroundScatter` ring `4 -> 24` & `TerrainFoliage` `4 -> 12`, GPU `glMultiDrawElementsIndirect` Water Mega-Buffer (`wb=65 -> 1–4` calls, killed `3.41 ms` `BaseVertex` driver stall -> `0.02 ms`!), Early-Z `ground_scatter_prepassed.frag`, cached terrain/water binds & AABBs, `landscape.frag` 16-tap gate, `water.frag` 10-step SSR.
- **World Benchmark (`Vega_Terrain`, `Load = 56,214 ms`, `PeakRAM = 6,518 MB` `+4.0%`, `DiskW = 41 MB`, `Meshes = 27,712`, `Tris = 68,664,650`, `FailedTex = 0`, `OVERALL_VERDICT: PASS`):**

| Scenario | Avg FPS | 1% Low | P95 (ms) | DC (vs `v4.2.31`) | RenTris | Key GPU Pass (`stat gpu`) |
|---|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | **397.9** | **266.9** | **3.39** (-8.4%) | **110** (`-37.9%`, Water `72->13`) | 3 019 202 (-3.4%) | `GPU 2.46ms`: `Sct 0.62`, `Opq 0.52`, `Ter 0.41`, `Grs 0.03 (-67%)`, `TerZ 0.05 (-77%)`, `Wat CPU 0.02ms` |
| `dense_town_fence` | **663.2** | **380.1** | **2.23** (-0.4%) | **62** (`-25.3%`) | 1 596 590 | — |
| `waterfall_l0_water` | **~700** | — | (-6.9%) | **43** (`-17.3%`, W `9->8`) | 481 400 | `Water 0.39ms` (fragment-bound) |
| `high_overview_hlod` | **569.6** | — | **2.58** | **50** (`-24.2%`, W `13->5`) | 1 378 465 | `GPU 1.90ms`: `Opq 0.55`, `Ter 0.32`, `Sct 0.19`, `Wat 0.16` |
| `sky_only` | **1 942.9** | **745.9** | **0.76** | **10** (`-44.4%`) | 32 098 | — |
| `camera_turn_sweep` | **476.2** | **241.0** | **3.25** | **101** (`-35.3%`) | 2 765 611 | `ShadowRebuilds=0` |

*(Remaining top optimization targets: `Ground Scatter` `0.62 ms` vertex/Z-prepass-bound in `farm_wheat_close` and `SM_Vega_Cliff_Insert_C_A` `101K tris × 7` at `HLOD=1`.)*

---

## `v4.2.40` — 2026-12-27 *(Phase 2 Part 1: `AO -30%`, `BP_Season4400Lobby`, `0.80×` Eyes, `SkinSoftness`, `Legacy Style`)*
- **Key changes:** 2-ring Horizon AO + 7-tap bilateral blur (`ssao.frag`, `ssao_blur.frag`), universal `SM_Lobby_Floor` & `skipShadow` backdrops (`BP_Season4400Lobby` camera `FOV 34°` + Infinity lighting), `0.80×` Sidekick eyes, `Skin / SSS Softness` slider, 6 `Legacy Style` toggles, gizmo active-camera guard.
- **Lobby (`BP_Season4410Lobby`, `1042×694`):** **`UI_OFF = 120.1 FPS | UI_ON = 120.0 FPS | GpuMs = 1.28 ms`** (`-32%` vs `v4.2.38` `1.89 ms`, `Passes Sum = 1.24 ms`: **`AO = 0.40 ms` `-30%` vs `0.57 ms`**, `OpaqueMDI = 0.31 ms`, `PlanarRefl = 0.19 ms`, `Masked = 0.15 ms`, `FXAA/LUT = 0.10 ms`, `Shadows = 0.06 ms`, `Bloom = 0.02 ms`, `RAM = 3,254 MB` `-201 MB`).

---

## `v4.2.39` — 2026-12-27 *(Phase 1: Modularity, `stat gpu` Profiler, GLSL ASCII Guard, Hot-Reload, `VersionCompat`, Upgraded Gizmos)*
- **Key changes:** Extracted `common_ao.glsl`, `common_material_decode.glsl`, `common_sss.glsl`, `common_lights.glsl`, split `MeshRenderSystem.PlanarReflection.cs`, added `Scripts/build-release.ps1` 7-bit ASCII GLSL guard + `ShaderProgram` disk Hot-Reload (`Ctrl+Shift+R`) + `FortniteVersionCompat` (`.usmap`/`EGame` check), non-blocking UE-style `stat gpu` overlay (`F3`, includes Terrain/Textures/Mipmaps/DCs/RAM), two-pass UE5-style `Lights & Cameras` gizmos, extended `Inspect (I)` diff, and `Scripts/missing-report.ps1`.
- **Lobby (`BP_Season4410Lobby`, `1042×694`):** **`UI_OFF = 120.0 FPS | UI_ON = 120.0 FPS | GpuMs = 1.47–1.57 ms`** (improved from `1.89 ms` in `v4.2.38`, `P99 = 9.13 ms`, `Cull = 0.00 ms`, `Draw = 0.02 ms`, `Shd = 0.04 ms`).
- **World Benchmark (`Vega_Terrain`, `Load = 53,453 ms`, `PeakRAM = 6,318 MB`, `DiskW = 261 MB`, `Meshes = 27,712`, `Tris = 68,664,650`, `FailedTex = 0`):**

| Scenario | Avg FPS | 1% Low | P95 (ms) | Cull (ms) | Draw (ms) | Fol (ms) | Water (ms) | DC | Obj | RenTris | Diff vs `v4.2.31` |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| `farm_wheat_close` | **412.5** | **328.2** | **2.93** | 0.10 | 0.15 | 0.03 | 0.05 | **169** | 3 336 | 3 123 868 | **P95 -20.8%, DC -4.5%** |
| `dense_town_fence` | **668.1** | **471.7** | **1.89** | 0.12 | 0.17 | 0.02 | 0.04 | **75** | 3 184 | 1 596 590 | **P95 -15.6%, DC -9.6%** |
| `waterfall_l0_water` | **719.0** | **490.2** | **1.79** | 0.05 | 0.03 | 0.02 | 0.03 | **44** | 1 744 | 484 425 | **P95 -22.5%, DC -15.4%** |
| `high_overview_hlod` | **625.6** | **448.8** | **1.99** | 0.10 | 0.11 | 0.02 | 0.03 | **58** | 3 079 | 1 378 465 | **P95 -16.4%, DC -12.1%** |
| `sky_only` | **2 077.9** | **1 047.2** | **0.70** | 0.02 | 0.01 | 0.00 | 0.02 | **10** | 10 | 32 098 | **P95 -2.8%, DC -44.4%** |
| `camera_turn_sweep` | **484.1** | **282.7** | **3.01** | 0.07 | 0.12 | 0.02 | 0.04 | **148** | 2 432 | 2 873 034 | `ShadowRebuilds=0`, **P95 -2.6%, DC -5.1%** |

*(Top remaining world bottleneck: `Water=72` unbatched DCs in `farm_wheat_close` -> Phase 2C!)*

---

## `v4.2.38` — 2026-12-26 *(GLSL Non-ASCII `<EOF>` MDI Fix & 3-Way AO Split)*
- **Key changes:** Fixed UTF-8 em-dash (`—`) truncation in `shader_mdi.frag` / `common_brdf.glsl` / `foliage.frag` restoring OpenGL 4.6 MDI + Bindless; added zero-bandwidth 4-level alpha AO mask (`Trees/Bushes=ON`, `3D Grass=OFF`, `Wheat/Crops=OFF`); removed all temp `GL.Finish()` timers.
- **Lobby UI FPS (`BP_Season4410Lobby`, `1042×694`, `LutLoaded=True`, `LutStrength=0.28`, `CookedLights=1`, `TreeWpoDefault=False`, `AoTree=True AoGrass=False AoCrop=False`):**
  - Before (broken MDI fallback): **`UI_OFF = 7.0 FPS | UI_ON = 6.9 FPS | GpuMs = 139.82 ms | P99Ms = 166.63 ms | Shd = 145.67 ms`**
  - After (`v4.2.38`, MDI restored): **`UI_OFF = 120.0 FPS | UI_ON = 119.9 FPS | GpuMs = 1.89 ms | P99Ms = 9.10 ms | Cull = 0.01 ms | Draw = 0.03 ms | Shd = 0.07 ms`** (`~74×` faster GPU frame!)
- **GUI Smoke Test (`FortnitePorting.exe` `4.2.38.0`):** `Running=True`, `Responding=True`, `WS_MB=304.5 MB`, clean exit.

---

## `v4.2.37` — 2026-12-26 *(Lobby UI FPS Fix & UE5 LUT)*
- **Key changes:** Fixed `15 FPS` Lobby UI foreground/background cap (`OwnedOverlayHwnd` + shared `UpdateLifecycleFocusState()` + dirty-rect guards), disabled `EnableTreeWpo` default everywhere, added exact trilinear `texelFetch` `T_LUT_Vibrant02` grading, real cooked `SpotLight`/`PointLight` rig, and universal `BP_Season*Lobby` loader.
- **Lobby UI FPS (`BP_Season4410Lobby`, `1042×694`, `LutLoaded=True`, `LutStrength=0.52`, `CookedLights=1`, `TreeWpoDefault=False`):**
  - Before (`v4.2.35/36`, overlay active): **`15.0 FPS`** (capped to `freq / 15.0`!)
  - After (`v4.2.37`): **`UI_OFF = 120.0 FPS | UI_ON = 120.0 FPS`** (`8.0×` improvement — zero UI penalty!)
- **GUI Smoke Test (`FortnitePorting.exe` `4.2.37.0`):** `Running=True`, `Responding=True`, `WS_MB=306.6 MB`, clean exit.

---

## `v4.2.31` — 2026-12-25 *(World Map Baseline)*
- **Key changes:** Symmetric 360° camera-centered CSM (`44–84 m` near) + distance-adaptive PCF (`> 26 m` 1-tap hardware 2×2 PCF), World-AABB frustum culling for terrain / 3D grass / ground scatter / giant meshes (`r > 120 m`), translucent SSR copy gating, pre-sweep settle in `perf-bench`.
- **Map Load:** `57,303 ms` (`Cells=19,877`, `Trees=7,933`, `Mats=16,744`, `Terrain=7,240`) | **PeakRAM:** **`6,266 MB`** (`-880 MB` / `-12.3%` vs `v4.2.30`) | **DiskW:** `61 MB` | **Meshes:** `27,712` | **Tris:** `68,664,650` | **Mats:** `3,279` | **Tex:** `4,960` | **FailedTex:** `0`

| Scenario | Avg FPS | 1% Low | P50 (ms) | P95 (ms) | P99 (ms) | Cull (ms) | Draw (ms) | Fol (ms) | Water (ms) | DC | Obj | RenTris | ShadowRebuilds |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `farm_wheat_close` | 389.2 | 245.1 | 2.57 | 3.70 | 3.72 | 0.11 | 0.17 | 0.03 | 0.05 | **177** | 3 336 | **3 123 868** | 0 |
| `dense_town_fence` | 700.8 | 386.5 | 1.43 | 2.24 | 2.57 | 0.11 | 0.17 | 0.02 | 0.04 | **83** | 3 184 | **1 602 452** | 0 |
| `waterfall_l0_water` | 699.0 | 314.2 | 1.43 | 2.31 | 2.42 | 0.06 | 0.04 | 0.02 | 0.04 | **52** | 1 744 | **484 425** | 0 |
| `high_overview_hlod` | 621.4 | 354.8 | 1.61 | 2.38 | 2.80 | 0.13 | 0.14 | 0.02 | 0.03 | **66** | 3 079 | **1 378 465** | 0 |
| `sky_only` | **2 014.6** | 830.2 | **0.50** | **0.72** | **0.84** | 0.02 | 0.01 | 0.00 | 0.02 | **18** | **10** | **32 098** | 0 |
| `camera_turn_sweep` | 510.4 | **262.4** | 1.96 | 3.09 | **4.68** | 0.10 | 0.16 | 0.04 | 0.07 | **156** | 2 432 | **2 873 034** | **0** |

**Notable `DumpLastFrameCulprits` findings (`v4.2.31`):**
- `farm_wheat_close`: `Mdi=41 (Terrain=35), ZPre=39, Shadow=3, Fol=10, Water=72, Trans=3, Vfx=8, Sky=1` — **`Water=72` unbatched draws = 41% of all draw calls!**
- `SM_Vega_Cliff_Insert_C_A` renders **`101,066` tris/instance at `HLOD=1`**.
- `CompiledSection_UAID_0AFFCA95039BCA1703_1099072676_MeshComponent_0` (`CompiledSectionMIC_1`, `105,997` tris, `r=1351.6 m`) remains in `sky_only` due to its wide AABB.

**Tooling Latency (`v4.2.31`):**
- `pak-catalog` (`3,069,085` files, `1,331` plugins): `3,210 ms` scan -> `vfs_index.txt.gz` (`30.26 MB` compressed paths only).
- `vfs-query.ps1` streaming CLI (`3,069,085` files, 0 disk writes): `-Info` **`334 ms`**, `-Search` **`424 ms`**.

---

## `v4.2.30` — 2026-12-25 *(First Uncapped Baseline)*
- **Key changes:** Monolith split into 21 `partial class` modules, modular docs, `scripts/` toolbelt, fixed `TargetFpsMode = 3` (`Unlimited FPS`).
- **Map Load:** `57,225 ms` | **PeakRAM:** `7,146 MB` | **DiskW:** `41 MB` | **Meshes:** `27,712` | **Tris:** `68,664,650` | **FailedTex:** `0`

| Scenario | Avg FPS | 1% Low | P50 (ms) | P95 (ms) | P99 (ms) | Cull (ms) | Draw (ms) | Fol (ms) | Water (ms) | DC | Obj | RenTris | ShadowRebuilds |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `farm_wheat_close` | 415.6 | 290.4 | 2.41 | 2.99 | 3.46 | 0.13 | 0.22 | 0.04 | 0.08 | 187 | 3 390 | 3 402 507 | 0 |
| `dense_town_fence` | 762.6 | 494.2 | 1.31 | 1.76 | 1.88 | 0.11 | 0.16 | 0.02 | 0.04 | 87 | 3 234 | 1 610 090 | 0 |
| `waterfall_l0_water` | 749.6 | 333.8 | 1.33 | 1.89 | 2.92 | 0.05 | 0.03 | 0.02 | 0.03 | 54 | 1 801 | 533 751 | 0 |
| `high_overview_hlod` | 641.4 | 403.3 | 1.56 | 2.18 | 2.18 | 0.12 | 0.16 | 0.02 | 0.03 | 68 | 3 089 | 1 415 685 | 0 |
| `sky_only` | 1 716.4 | 942.8 | 0.58 | 0.81 | 0.82 | 0.01 | 0.02 | 0.01 | 0.02 | 28 | 33 | 207 226 | 0 |
| `camera_turn_sweep` | 519.3 | 232.4 | 1.93 | 2.93 | 8.65 | 0.07 | 0.16 | 0.04 | 0.06 | 160 | 2 484 | 3 010 614 | 11 |

---

## `v4.2.32` — 2026-12-25
- *No 3D renderer changes — focused on `VfsExplorer v2` (20 bookmarks, multi-version profile switcher, real `CUE4Parse` UE Reference Viewer, live texture gallery) and `vfs-explorer` skill. Re-run `perf-bench.ps1` in `v4.2.33` when tackling `Water=72` / `SM_Vega_Cliff_Insert_C_A`.*
