# Changelog

All notable changes to **Fajkpes 3D Viewer (Custom Fortnite Porting Edition)** are documented in this file.

## [4.3.4] - 2026-12-31

### Fixed Orange-Shifted Pale Anime Skin Tones, Finer Default Toon Outlines & 12-Skin Multi-Shader Cel Audit
- **Fixed ACES inverse orange-shift on cel-shaded / anime skins (`shader.frag`):**
  - *Root cause:* `v4.3.3` applied the `0.86` bloom-safety cap **linearly after `atmInverseAcesFilm`**. Because the ACES inverse curve is strongly convex near `0.88`, multiplying pale peach skin `(0.95, 0.78, 0.70)` down by `0.56×` crushed Green (`-0.14`) and Blue (`-0.16`) far harder than Red, shifting fair anime skin deep orange-tan (`USER_v433_face RGB=(254,176,149) R-G=78 R-B=105` vs Fortnite.GG `(244,185,164) R-G=59 R-B=80`).
  - *Fix:* Scaled `toonSrgb` uniformly **in sRGB space before `atmInverseAcesFilm`** (`0.885` cap → `~0.84` linear HDR, preserving exact hue/saturation with zero diffuse bloom halo). Guarded `uHasMatMask` block with `uShadingModel != 6` so `ShadedDiffuse` is never misinterpreted as an AO/Cavity/Skin mask. Applied `ToonShadowContrast` to `Color_Shaded_Map` skins too, softened `envTintAmt` (`0.16/0.08 → 0.10/0.05`) and `warmSkinLike` shadow tint (`(0.98,0.85,0.87) → (0.99,0.90,0.92)`), and slimmed default `toon_outline.vert` thickness (`0.00072 → 0.00050`, clamp `0.00036..0.0019`).
- **Audited 12 diverse cel-shaded skins (`toon_12_audit.jpg`) + `BP_Season4410Lobby` (`JadeTowelGloss` / Hatsune Miku):**
  - `11/12` visually spotless across `M_AnimeShader_2023`, `M_AnimeShader_EmissiveTimestamp` (`TweakSmirk`), `M_AnimeShader_JadeTowelGloss` (`Miku`), `M_RaspberryPaw_Gummy_Body_Parent`, `M_Anime_SulfurDean_Head` (`Beavis`), `M_FlipbookFace_PacificSweater` (`MorningSoak_Cook`), `M_MASTER_AnimeShading` (`DualParadox`, `Boredom`, `SailorSquadLeader/Rebel/Rose`), and `M_PrawnTwine_Head_Base` (`BrineGleam`).
  - Measured `Miku`: standalone `(220,197,185) R-G=23 R-B=35`, lobby w/ `T_LUT_Vibrant02` `(255,227,221) R-G=28 R-B=34` (zero orange shift, zero bloom halo).
  - Remaining confirmed gap: `Character_CajunTaco` (`Marceline`) shares the same `M_Agriculture_FlipbookFace_PARENT` dynamic flipbook-face shader as `Character_ChiveFlake` (`Princess Bubblegum`) — blank face until multi-atlas flipbook compositing is implemented.

## [4.3.3] - 2026-12-31

### Cel-Shaded / Anime Skins Overhaul, Clipped-Shadow Fix, Fog `0.01x` Cliff Fix, Cloud-Sea Routing & Rendering Settings UI
- **Cel-Shaded / Anime Character Rendering (`Material.Mappings.cs`, `Material.cs`, `Material.CharacterTextures.cs`, `toon_outline.vert/.frag`, `SkeletalMeshRenderer.cs`, `shader.frag`, `bloom_extract.frag`, `SceneFramebuffer.cs`):**
  - *Root cause:* Blown-out pure white faces/collars/gloves and neon pink halos came from `atmHdrFromLegacySrgb(0.96)` (`atmInverseAcesFilm(0.88) ≈ 1.53` linear HDR) smashing through `bloom_extract.frag`'s wide soft knee (`0.65`) and `0.85` lobby threshold; `512px` DFL baking blurred line art; thick outlines + visible `M_AnimeOutline*` / `*Outlines` meshes muddied silhouettes.
  - *Fix:* Rewrote `isDedicatedToon` (`uShadingModel == 6`) in display-calibrated sRGB with `Color_Shaded_Map` support, hue-aware warm-skin/cool-cloth shadow shift, two-tone rim, subtle cel spec, and a hue-preserving `0.86` HDR peak cap before emissive add. Tightened `bloom_extract.frag` soft knee (`0.65 → 0.22`) and raised lobby auto threshold floor (`0.85 → 0.96`). Upgraded DFL baking to `1024px` with `DF_LineHardness` smoothstep + `DFL_Color_Map`/`DFLine_Color` ink tinting, thinned `toon_outline.vert` wired to `ToonOutlineThickness`, and hid `M_AnimeOutline*` / `MI_AnimeOutline*` / plural `*Outlines`.
  - *Verified:* `Character_BrineGleam` (Lola Bunny), `Character_ChiveFlake` (Princess Bubblegum), `CID_A_050_Athena_Commando_F_SailorSquadRose`, `CID_A_049_Athena_Commando_F_SailorSquadRebel` (standalone & `BP_Season4410Lobby`), and `BP_Season4410Lobby` (Ruby + Bonesy, zero bloom regression).
- **Eliminated Clipped / Sliced Shadows & Fixed Asset Viewer Lighting Rig (`AtmosphereUbo.cs`, `shader.frag`, `Scene.cs`, `DebugGizmoRenderer.cs`):**
  - *Root cause:* Three mismatched `L_key` vectors ran simultaneously (`ShadowMap`, `AtmosphereUbo`, `shader.frag`), and snapping `needsShadow` off at `NdotL = 0.001` / `-0.35` instantly multiplied `envDiffuse`, `envSpecular`, `Lo_fill`, and `Lo_rim` by `2.5×` along a razor-sharp diagonal seam.
  - *Fix:* Unified `L_key = getAtmosphereSunDir()` across Worlds, Lobbies, and standalone Asset Viewer; replaced hard `needsShadow` snap with `C¹`-smooth `indirectShadowVis = mix(1.0, shadowVisibility, smoothstep(-0.22, 0.16, NdotL_key_raw))` scaled by `getShadowLiftScale()`; expanded non-world skeletal shadow clamp (`3.6 → 6.0 m`, `GetWorldBounds()` for wide assets/vehicles); aligned `DebugGizmoRenderer` `KeySun` & `StudioFill`.
  - *Verified:* Ruby `back` & `lowfront` close-ups (`CID_527_Athena_Commando_F_StreetFashionRed`) and `SM_Car_LawnMower` show zero sliced seams.
- **Fog `0.01x` Cliff Fix, Single-Source Cloud Sea & Settings UI Overhaul (`AtmosphereUbo.cs`, `AtmosphereController.cs`, `common_atmosphere.glsl`, `common_shadows.glsl`, `common_mdi_opaque_frag.glsl`, `shader_mdi.frag`, `Material.cs`, `SceneFramebuffer.cs`, `fxaa.frag`, `RenderSettings.cs`, `ModelPreviewWindow.axaml`):**
  - Expanded `AtmosphereUbo` (`62 → 63` vec4 slots) for `FarHorizonHazeStrength`, `WallCloudMistStrength`, `ShadowPcfScale`, `ShadowBiasScale`, `ShadowLiftScale`, and `ToonShadowContrast`; added `mistMaster = smoothstep(0.0, 0.50, fogMaster)` and removed hardcoded mist floors so `0.00x` fully disables mist and `0.01x` adds virtually none (`Vega_Terrain` sizes: `0.00x = 680,880 B`, `0.01x = 680,749 B`, `1.80x = 644,163 B`).
  - *MegaWall cloud-band root cause:* `SM_LowCloudCover_Vega` (`MI_LowCloudCover_Vega_V2`) rendered via `StaticMeshRenderer` (`shader.frag`), hitting the glass branch (`uTranslucent == 1`) with no depth fade or fog-slider gating. Extracted single-source `evaluateLowCloudSea(...)` into `common_atmosphere.glsl` (`uTranslucent == 5` in `shader.frag` + `shader_mdi.frag`) with `165 m` depth fade, grazing fade, and `mistMaster`/`WallCloudMist` gating (`fog=0.00x` cleanly hides it).
  - Wired `ContactShadows` toggles/sliders, `FogStartDistOffset`, `FogMaxOpacity`, `ToonOutlineThickness`, `ToonShadowContrast`, fixed `EnablePostProcess = false` forcing lobby bloom, fixed `AmbientOcclusionStrength` `Tag="2.0" → "1.0"`, and removed 4 dead no-op `Legacy*` toggles from XAML. Lowered defaults: `FogStrength 3.50 → 1.80`, `FogHeightMistScale 2.50 → 1.00`.
- **Self-Test Additions (`SelfTestRunner.AssetRender.cs`):** Added `--fog=<float>`, `--tag=<name>`, `--extra-angles` (character `back`/`lowfront`), and `UTexture2D` alpha-channel dump (`*_alpha.jpg` + `ALPHA[...]` stats).

## [4.3.2] - 2026-12-30

### Dual-Kawase HDR Bloom, Hero-Centered `PCF9` Lobby Shadows, Resting Lobby Smile, Sclera/Lip Fixes & `3200×1800` Offscreen Tests
- **4-Level Dual-Kawase HDR Bloom (`bloom_extract.frag`, `bloom_blur.frag`, `SceneFramebuffer.cs`):** Replaced the single narrow quarter-res blur with a UE5-style `1/4 → 1/8 → 1/16 → 1/32` Dual-Kawase downsample + weighted `0.55` 9-tap tent additive upsample pyramid, soft knee (`0.65`), and `min(col, vec3(6.0))` anti-firefly clamp.
- **Stable, Acne-Free Hero-Centered `PCF9` Shadows (`common_shadows.glsl`, `MeshRenderSystem.cs`, `Scene.cs`, `ShadowMap.cs`, `shader.frag`):**
  - *Root cause:* Per-pixel IGN rotation of the 4-tap Poisson disk created diagonal stipple dots across curved cheeks/neck without TAA, while bounding Cascade 0 to the entire lobby (incl. `11 m` CMS backplate, `halfExtent = 12 m` → `1.17 cm` texels) caused blotchy nose/forehead/belly acne and swimming during idle breathing.
  - *Fix:* Replaced IGN rotation with a deterministic fixed 9-tap Poisson PCF kernel (`spread = 3.20` lobby / `1.85` world), added `MeshRenderSystem.TryGetSkeletalWorldBounds` to center non-world Cascade 0 tightly on characters quantized to a `0.25 m` grid (`~3 mm` texels, zero breathing jitter), kept `PolygonOffset(1.85, 2.85)` + `nearParams = (0.020, 0.007, 0.0012, 0.00040)`, and lowered `Winterfest4410Stage.KeyLightDirGl` pitch to `~22°` (`normalize(-0.30, 0.38, 0.87)`) so the cap visor casts a clean shallow forehead shadow without darkening the eyes.
- **Natural Resting Lobby Smile & Desaturated Glossy Lips (`FacialPoseEvaluator.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`, `shader.frag`):**
  - Verified `Female_Commando_Idle_02_Rebirth.json` has no facial curves (`CURVES: None`), while `F_MED_Angel_Head_PoseAsset` exposes real `L_smile_pose` / `R_smile_pose` / `cheek_up_pose`. Enabled gentle resting `0.38` smile + `0.16` cheek lift strictly on human characters when no mouth curve is active (Companions excluded; emotes override automatically).
  - Desaturated saturated lipstick pixels on `SM=1` human heads to `0.75×` (preserving original brightness) with subtle lip gloss (`rough = 0.24`, `lipSpec = 0.28`).
- **Classic Sclera Protection, Clean `V1` PBR Shading & `Winterfest4410Stage` Tuning (`shader.frag`, `common_sss.glsl`, `BlueprintActor.cs`, `Material.CompanionTextures.cs`):**
  - Protected classic baked-eye sclera (`SM=1` non-skin neutral whites) and eye gloss (`isClassicEyeGloss`) from icy cyan tint/glare; routed `M_Eyes_Parent_2023` (`SM=4`) through neutral eye reflection env. Restored user-preferred bright warm amber `C5.1` companion eyes (`Bonesy`, `SM=0`, `hlStr=0.70`, `eyeSrgb=0.64`).
  - Kept clean single-lobe `V1` PBR on skin/cloth (no extra dual-lobe hot spot or cloth specular ribbon), balanced Winterfest lighting (`EnvKeyColor=(1.26, 1.09, 1.62)`, `EnvShadowLift=0.19`, `EnvContrast=1.11`, `EnvExposureGain=1.02`, `LobbyPad_Leader` emissive `2.35`), and tuned `ssao.frag` crevice bias + `sssShadow` (`0.26..0.36`) for grounded hair/chin/hoodie shadows.
- **High-Res Test Harness Flags (`SelfTestRunner.cs`, `SelfTestRunner.AssetRender.cs`):** Added `--maximize` (full viewport, hidden inspector) and `--res=WxH` (`CaptureOffscreenAsync` `3200×1800` `16:9` side-by-side renders).
- **Verified (`change7_4_final_compare.jpg`, `change7_4_full.jpg`):** `BP_Season4410Lobby` (`3200×1800` ~90% visual parity vs `41390.png`) and `BP_Season4300Lobby` (`43.20`) regression check; clean backup `backups/v4.3.2`.

## [4.3.1] - 2026-12-30

### Zero-Noise Contact Shadows, Shaded Metallic Pedestal Bevels & Winterfest `41390.png` Tint / Ground Mist
- **Fixed diagonal Contact Shadow stipple noise on faces, ears & eyes (`fxaa.frag`):**
  - *Root cause:* Per-pixel IGN dithering with tiny bias (`0.0035..0.012 m`) and no normal offset or backface rejection caused curved geometry (cheeks, ears, sclera) to self-intersect the depth buffer.
  - *Fix:* Reconstructed geometric normal `Ng` via `cross(dFdx, dFdy)`, gated by `smoothstep(0.12, 0.48, dot(Ng, uKeyLightDir))`, added `normalBias = max(0.016, zCenter * 0.0028)`, removed IGN dithering in favor of 6 deterministic steps with smooth thickness falloff, and softened strength (`0.52 → 0.72`). Verified spotless in `4×` Ruby face close-up.
- **Restored crisp dark shaded metallic bevels on lobby pedestals (`shader.frag`, `Material.BaseParser.cs`, `BlueprintActor.cs`, `SceneFramebuffer.cs`):**
  - Gated `M_Lobby_Pad_Floating` cyan emissive strictly to the top lip (`smoothstep(0.72, 0.96, fNormal.y)`) and attenuated `envSpecScale` on vertical skirts, eliminating the blinding `#FAFFFF` outer-rim blowout.
  - Tinted planar reflections directly by `uBaseColorTint` (`padFresnel 0.36..0.68`, gunmetal-blue on Winterfest, bright silver-blue on `s4300`); raised leader lip emissive (`(0.05, 0.88, 1.00) * 1.55`) while keeping side rims muted (`* 0.08`). Raised auto lobby Bloom threshold (`1.38 → 1.58`, strength `0.16 → 0.09`).
- **Matched real `41390.png` Winterfest lighting tint & layered ground mist (`BlueprintActor.cs`, `AtmosphereUbo.cs`, `ModelPreviewWindowModel.CharacterAndAnimation.cs`):**
  - Shifted `Winterfest4410Stage` from warm beige `EnvKeyColor=(1.48, 1.44, 1.42)` to icy-lavender moonlight `(1.24, 1.18, 1.50)` + cool cyan fill/rim/bounce (snow `106.6/184.4/233.3` vs real `94.3/191.6/237.5`; leggings `71.2/45.4/78.6` [`B > R`] vs real `81.0/53.0/92.5`; rosy-peach skin with zero green cast).
  - Raised lobby `ActiveLutStrength` (`0.28 → 0.55`, real `T_LUT_Vibrant02`), enabled `ExponentialHeightFog` for lobbies containing cooked `HasHeightFog`, and replaced the single far/duplicate-decoded `CMS_LobbyGroundMist` card with 2 single-decode depth-layered `T_GroundFog_Ambient_SubUV_8x8` banks (`Z=-3.60m, -7.20m`, neutral white RGB texture tinted per bank).
- **Verified (`v431_final_audit.jpg`):** `BP_Season4410Lobby` (Ruby + Bonesy), `BP_Season4300Lobby` (`43.20`), `4×` face close-up, pedestal bevel close-up, `GLSL_ASCII_OK`, and GUI smoke (`4.3.1.0 | ALIVE_AFTER_5S=True | RUNNING_PROCS=0`).

## [4.3.0] - 2026-12-30

### UE5 / Blender Graphics Parity: Linear HDR `RGBA16F`, Deferred ACES + HDR Bloom, `EnvBRDFApprox`, Contact Shadows & Toon Outlines
- **True Linear HDR (`RGBA16F`) scene & planar reflection pipeline (`Scene.cs`, `AtmosphereUbo.cs`, `SceneFramebuffer.cs`, `MeshRenderSystem.PlanarReflection.cs`, `DecalRenderer.cs`, `common_atmosphere.glsl`, `fxaa.frag`):**
  - Upgraded `_sceneColorTex`, `_ssrColorTex`, and `_planarReflTex` to `InternalFormat.Rgba16f` / `PixelType.HalfFloat` (with safe `Rgba8` fallback if a driver rejects HalfFloat render targets) and linear clear color in Lit mode.
  - Added single-source `uAtmExtra3.y` HDR flag in `AtmosphereUbo` (`Scene.IsHdrActive`), replacing per-shader `acesFilm` + `pow(1/2.2)` in all 7 lit shaders (`shader.frag`, `common_mdi_opaque_frag.glsl`, `shader_mdi.frag`, `common_landscape_frag.glsl`, `common_scatter_frag.glsl`, `foliage.frag`, `foliage_alpha.frag`) with `atmFinalizeLitColor`.
  - Added closed-form `atmInverseAcesFilm`, `atmHdrFromLegacySrgb`, and `atmSrgbFromHdr` in `common_atmosphere.glsl` so `sky.frag`, `grid.frag`, `water.frag`, `common_static_water.glsl`, `niagara_billboard.frag`, `decal.frag`, fog, clouds, and horizon melt preserve exact brightness with zero double-tonemapping while real super-white sun glints, chrome highlights, emissive cyan rims, and additive VFX bloom smoothly through the single deferred `acesFilm` + `linearToSrgb` pass in `fxaa.frag` (with Reinhard-compressed HDR FXAA luma edge detection).
  - Non-Lit ViewModes (`Overdraw`, `Normals`, `Unlit`, `Wireframe`) keep `uHdrActive = 0` untouched.
- **Exact UE5 split-sum specular BRDF (`common_brdf.glsl`, `shader.frag`, `common_mdi_opaque_frag.glsl`, `shader_mdi.frag`):** Implemented `EnvBRDFApprox(F0, roughness, NdotV)` replacing ad-hoc `envRoughFade` (clamping `ab.y >= 0.0` per UE5 `BRDF.ush`) while keeping calibrated matte/hair scaling on character hair, foliage, and rocks.
- **Screen-space raymarched Contact Shadows (`fxaa.frag`, `SceneFramebuffer.cs`):** Added 6-step IGN-jittered depth-buffer raymarch along `uKeyLightDir` before Bloom/ACES (`0.22 m` lobby / `0.65 m` world, distance-faded beyond `14–28 m` / `22–55 m`) grounding sneakers, Bonesy's paws, pedestals, candy canes, and boulders.
- **Per-character inverted-hull ink outlines (`toon_outline.vert`, `toon_outline.frag`, `SkeletalMeshRenderer.cs`):** Added bone-skinned backface-extruded silhouette ink outlines strictly for `ShadingModelToon` (`6`) anime skins with `diffuse0` alpha cutout support (`0` overhead when no Toon section exists or when global Cel-Shading is active).
- **Verified (`2204×1268`):** `BP_Season4410Lobby` (Ruby + Bonesy close-up), `BP_Season4300Lobby` (`43.20`), `Character_DualParadox`, `Character_HeaterVilla`, `Vega_Terrain` (`Lit`, `Overdraw`, `Normals`), `SlurpFalls` HDR water/SSR/refraction/horizon-melt, `perf-bench` (`farm_wheat_close 250.6 FPS / GPU 3.99 ms`, `dense_town_fence 327.3 FPS / GPU 2.83 ms`, `waterfall_l0_water 334.5 FPS / 1% 236.2`, steady `RAM 6,258 MB [-115 MB]`), `GLSL_ASCII_OK`, and GUI smoke (`4.3.0.0 | ALIVE_AFTER_5S=True | RUNNING_PROCS=0`).

## [4.2.90] - 2026-12-29

### `v43.12` (`BP_Season4300Lobby`) Reference Parity, Bright Chrome Pedestals & Cross-Plugin Montage Skeleton Fix
- **Daytime tropical lobby stage, framing & `Cubemap_S8_Day` IBL (`BlueprintActor.cs`, `ModelPreviewWindowModel.cs`, `.CharacterAndAnimation.cs`, `.MapSnapshot.cs`, `.WorldStreaming.cs`, `FpmapArchive.cs`, `SelfTestRunner.AssetRender.cs`):**
  - Added `Season4300Stage` driven by cooked `Key_GEN_VARIABLE` (`Col(250,233,219)`), `Frontend_Lobby_Background.umap` `DirectionalLight_2` (`Col(255,247,232)`), `SkyLight3` (`Cubemap_S8_Day`), and `Camera_Lobby_16PlayerLobby_New` (`VerticalFovDeg=30°`).
  - Seated pedestals flush in warm golden beach sand (`PadLiftCm=4.5f`, `sandTint=(1.04, 0.84, 0.56)`, `EnvGroundBounce=(0.28, 0.30, 0.34)`, `EnvShadowLift=0.08f`) so crisp cool contact shadows read beneath paws, shoes, and rims.
  - Enabled `_isCustomLobbyEnvActive` (`_isDesert4300LobbyEnvActive` / `IsDesertLobbyEnv`) + default `Day (12:30)` sky, and changed `SelfTestRunner.AssetRender.cs` `skipPoseOverride = hasLobbyChar` universally across all `BP_Season*Lobby` scenes.
- **Bright silver-chrome pedestals & real `T_LobbyLightDisc_Floating_E` emissive ring (`Material.BaseParser.cs`, `BlueprintActor.cs`, `shader.frag`):**
  - Replaced global Winterfest dark-navy chrome default `(0.32, 0.42, 0.56)` with neutral bright silver-chrome `(0.72, 0.78, 0.86)` (`Metal=0.95`, `Rough=0.06`, `ClearCoatRoughness=0.05`) and softened planar reflection tint `(0.96, 0.98, 1.02)`.
  - Cloned `M_Lobby_Pad_Floating` per pad and bound cooked `T_LobbyLightDisc_Floating_E` (`EmissiveColorX = (0, 0.9319, 1)`) on both `BP_Season4300Lobby` and `BP_Season4410Lobby`. Removed hard-edged un-decoded `SM_Lobby_Character_Pad_Light_Ring` cone artifact and softened `Winterfest4410Stage` contrast/saturation (`1.09→1.04`, `1.05→1.00`) to match `41390.png`.
- **Fixed `v43.12` A-pose & bone-index twist (`MeshExport.cs`, `SkeletalPoseEvaluator.cs`, `SkeletalPoseEvaluator.Montage.cs`):**
  - *Root cause:* (1) `FemaleLobbyMontages.Random()` occasionally picked `Female_Commando_Idle_03_Montage`; (2) `BRCosmetics/.../Female_Commando_Idle_02_Rebirth_Montage` failed cross-plugin `IoPackage` import resolution for BOTH `LinkedSequence` (`idx=-2`, returning `res=NULL`) AND `Skeleton` (causing fallback to `mesh.Skeleton` and wrong bone-track remapping pretzel twist!).
  - *Fix:* Preferred `02_Rebirth` deterministically in `MeshExport.cs`, added `PackageAnimSequenceLoader` + `/BRCosmetics/ → /Game/` `_Montage` fallback + `SlotAnimTracks` fallback in `SkeletalPoseEvaluator.Montage.cs`, and resolved `linkedSequence.Skeleton.Load<USkeleton>()` for both `ConvertAnims`/`CreateTrackRemap` and `BuildRetargetData`.
- **Verified (`2×2` visual comparison vs real `v43.12` & `41390.png`):** Both `BP_Season4300Lobby` (`43.20`, `PLUGIN_FALLBACK_OK`) and `BP_Season4410Lobby` (`44.10`) render hands-on-hips idle (`groundOff=0.000m`, `secs=1`, `lastErr='none'`), flush glowing silver-chrome pads, zero cone artifacts, and warm golden sand / soft icy snow lighting. GUI smoke: `4.2.90.0 | ALIVE_AFTER_5S=True | RUNNING_PROCS=0`.

## [4.2.85] - 2026-12-29

### `-1.93 GB` PeakRAM Regression Fix, `1% Low +44.8%`, SSD Cache Hygiene, Atomic Minimap & Wider CPU Parallelism
- **Fixed `+2.0 GB` RAM regression after `LoadDeferredWorldMaterials` (`ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`, `ExportContext.Decals.cs`):**
  - *Root cause:* Fast `30s` loads finished before the hardcoded `8.5 GB` mid-stream `CompactLohAdaptive` ceiling, `LoadDeferredWorldMaterialsAsync` ended with non-compacting `TrimWorkingSetBackground()`, and `ViewerDecalMatCache` held `UMaterialInterface` graphs alive.
  - *Fix:* Tightened soft ceiling to `min(6.4 GB, 38% SysRAM)`, added `ReleaseViewerDecalMaterialRefs()`, cleared `loadedByPath`/`walkedParents`, and ran one compacting Gen2 sweep as `LoadDeferredWorldMaterialsAsync` completes. Verified on `Vega_Terrain` (`382` cells, `2204×1268`): **`PeakRAM 8,301 → 6,356 MB (-23.4%)`**, post-load **`RAM 7,294 → 6,373 MB (-12.6%)`**, `asset-render` (`339` cells) **`WS 8,288 → 5,520 MB (-33.4%)`**, **`Commit 9,397 → 6,589 MB (-29.9%)`**.
- **Eliminated unnecessary atmospheric noise ALU (`common_atmosphere.glsl`):** Gated dual `atmNoise2D` evaluations inside `applyUe5AtmosphereFog` to `mistStrength > 0.01 && worldPos.y ∈ (14, 245) && midAltMask > 0.01`, restoring `farm_wheat_close` `FXAA/Post` **`0.16 → 0.09 ms`** (`AvgFPS 261.1 → 269.7`, **`1% Low 144.3 → 209.0 [+44.8%]`**, `P95 5.03 → 4.50 ms`).
- **SSD cache hygiene & atomic writes (`ShaderProgram.cs`, `WorldPartitionMap.cs`):** Added `PruneBinaryCacheDirectory` keeping newest `96` `.bin` files and deleting orphaned `.tmp` files in `shader_bins_v2` (**`23.66 → 17.01 MB`**); switched `CachedMinimapPath` WebP writes to atomic `.tmp` + `File.Move(..., overwrite: true)`.
- **Raised CPU thread-pool caps & tightened VFX prefilter (`HybridFileProvider.cs`, `WorldPartitionMap.cs`, `CUE4ParseService.cs`, `ModelPreviewWindowModel.Terrain.cs`, `ExportContext.Niagara.cs`):** Removed artificial `ProcessorCount/2` and `4–8` clamps on archive registration, cell scanning, `AssetRegistry` loading, and `StreamingObject` scanning (`4–12/16`); excluded obvious static snow/fire props (`SnowPile`, `SnowRock`, `FireHydrant`, etc.) from `IsLikelyVfxActorName`.
- **Benchmark diagnostic (`RenderingXContext.cs`, `SelfTestRunner.PerfBench.cs`):** Exposed `IsPaused` and added `BENCH_STATE` / `ZERO_FRAMES` diagnostics to catch rare window-maximize timing glitches where `perf-bench` records `0` frames.

## [4.2.84] - 2026-12-29

### Real UE5 `DeferredDecal` Renderer, Universal `UMaterialInstanceDynamic` Support & Niagara VFX Upgrades
- **Added screen-space depth-projected `DeferredDecal` / `UDecalComponent` support (`ExportContext.Decals.cs`, `DecalRenderer.cs`, `decal.vert`, `decal.frag`, `MeshRenderSystem.cs`, `ExportContext.Unreal.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`):**
  - Extracts real `UDecalComponent` / `DecalActor` transforms (`FQuat` without Euler loss), `DecalSize`, `SortOrder`, and `DecalMaterial` (including Blueprint SCS/ICH templates).
  - Renders up to `160` decals/frame within `240m` using `CullFace.Front` + `DepthTest=false` + existing `uSceneDepthTex` right before the water pass (zero extra blit cost, decals never stamp over water or glass, zero Z-fighting).
  - Added `MaterialCache.TryGetOrCreateByPath` and `DecalRenderer.BuildDiagnosticSummary` (`DECAL_SUMMARY`).
- **Fixed universal `UMaterialInstanceDynamic` (`MID_*`) / `UMaterialInstanceTimeVarying` material gap (`MaterialCache.cs`):**
  - *Root cause:* `MaterialCache.GetOrCreate` only handled `UMaterialInstanceConstant` and `UMaterial`, causing every `UMaterialInstanceDynamic` (e.g. `MID_MD_Graffiti_Vega_0/1`) to fall back to a blank `1×1` white `DefaultDiffuse` material.
  - *Fix:* Added `CreateFromDynamicInstance(UMaterialInstance)` walking `Parent` up to 6 hops (reusing `GetOrCreate` with zero duplicate parsing) and applying inline `TextureParameterValues` / `VectorParameterValues` overrides. Verified live on `Vega_Terrain` (`SlurpFalls`): graffiti decals immediately resolved from `1×1` to `512×512` (`Decals=10, Visible=7, Drawn=4, DC=4`).
- **Upgraded Niagara VFX rendering & diagnostics (`niagara_billboard.vert`, `niagara_billboard.frag`, `ExportContext.Niagara.cs`, `NiagaraBillboardRenderer.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`, `SelfTestRunner.AssetRender.cs`):**
  - Added smooth 2-frame SubUV flipbook crossfade, screen-space velocity-aligned billboard axes (sparks, ribbons, splashes, stretched sprites), per-kind thermal/lifetime color curves, and `NiagaraMeshRendererProperties` slot-0 `UStaticMesh` material fallback.
  - Added non-blocking background predecode for unique Niagara sprite textures (`MarkDirty()` refresh so real SubUV atlases replace untextured circles cleanly with zero GL hitching) — verified `3/3` sprite textures predecoded in `10 ms`, `VfxEmitters=40`, `Particles=580`, `DC=7` (`--vfx` flag added to `asset-render`).
  - Wired `VFX_DIAG`, `DECAL_DIAG`, and `VFX_PREDECODE` directly into `DebugSessionLogger.Log` (`FailedTex=0`, `PeakRAM=8,603 MB`, `Load=27.0s`).

## [4.2.83] - 2026-12-29

### Skins `#026–#050` Verification (`50/50 CLEAN`), Rainbow/Waterfall/Glass/Smoke/FrozenLake Material Upgrades & `--offset` Audit Flag
- **Added `--offset=N` support to `--test-scope=skin-audit-100` (`SelfTestRunner.SkinAudit100.cs`)** and verified outfits **`#026–#050`** (`25/25 CLEAN`, `Flagged=0`, `97` slots, `36.2s`, `FinalRAM=4,112 MB` — cumulative **`50/50 CLEAN`** across `204` slots, including `Character_TwiceBaked` cel-shading).
- **Upgraded remaining visible `WHITE_MAT` material families (`Material.BaseParser.cs`, `Material.InstanceParser.cs`):**
  - Enabled explicit color-gradient & waterfall-foam textures (`T_Grad_Rainbow`, `WhiteWater2_Texture`, `WhiteWaterMain_Texture`, `Foam_Texture`, `T_Clouds_*`) on `Rainbow`/`Gradient`/`Waterfall`/`WhiteWater` materials.
  - Excluded `Frozen` / `IceLake` from `IsWaterSurfaceMaterialName` so `MI_Vega_FrozenLake_A_A` keeps solid icy shading instead of liquid ocean ripples.
  - Classified `*DropSmoke*`, `*Industrial_Smoke*`, and `*FallingMist*` as soft depth-faded `IsVolumetricOverlay`; classified `BreakableGlass` panes as `IsArchWindowGlass`; routed untextured tinted `*Emissive*` materials (`M_IR_RuinsEmissive`, `MI_IR_RuinsEmissive_Gradient`) to unlit emissive glow.
- **Cleaned `[WHITE_MAT_SUMMARY]` diagnostics (`ModelPreviewWindowModel.WorldStreaming.cs`):** Skipped intentional `IsShadowProxy` placeholders (`M_Empty`, `MI_Invisible`, `M_TempDisableRippleInWaterfallMesh`).

## [4.2.82] - 2026-12-29

### Wall Vault Door Restoration, Layered Megawall Fog, `ReferencedTextures` Fallback, Spline & PBR Parity, Cel-Shading & `SeaFlake` Grid Fix
- **Restored missing `BSG_MegaWall` / `SlurpFalls` vault archway, carved relief doors & tunnel ceiling (`MaterialCache.cs`, `StaticMeshRenderer.cs`, `MeshRenderSystem.cs`):**
  - *Root cause:* `ApplyTextureDataToMaterial` did not promote `TD[1]` diffuse/specular metadata to slot 0 (leaving `WorldGridMaterial` + `TD[1]` stuck hidden as `IsShadowProxy`), `StaticMeshRenderer` ignored `mat.IsTwoSided`, `IsMacroWallOrFortress` / `IsStructuralArchitecture` omitted `SlurpFalls` / `Vault`, and `IsOverlappedByPersistentDetail` killed macro walls at only `0.12f` overlap.
  - *Fix:* Promoted first populated secondary TD layer with real `HasRealSpecularMap`/`SpecularMaskLayout`/`SwizzleRoughnessToGreen`, disabled `CullFace` for `mat.IsTwoSided`, added `SlurpFalls` & `Vault`, and raised macro-wall `minCoverage` from `0.12f` → `0.45f`. Visually verified on `Vega_Terrain` (`798.9, 74.0, -148.5`): archway, vault doors, tunnel, and SSR water pool fully restored.
- **Added `ReferencedTextures` / `ReferencedDefaultTextures` fallback for `Expressions=0` cooked UE5 materials (`Material.BaseParser.cs`):** Restored real textures & normals on `M_HugeHotPepper_BirghtCalm` (deep red textured pepper instead of solid orange) and cloud-sea masters; guarded `DirtMound_Darker` against applying cool-plum partial-layer `Dirt Mound Color Mult` (`Lin 0.313, 0.225, 0.2965`) across `T_Hermes_ForestFloor_A_D`.
- **Upgraded distance fog & horizon clouds (`common_atmosphere.glsl`):** Removed hard `0.50` `farHorizonHaze` altitude floor, added vertical exponential decay on `ultraFarT`, capped opacity (`0.94 → 0.78`), added 2-band drifting wispy cloud ribbons gated to `camDist > 260m`, Beer-Lambert cool-blue extinction, subtle Mie edge glow, smooth `150m` cutoff fade, and lowered `sky.frag` `horizonFade` (`0.004..0.13 → 0.001..0.095`).
- **Improved spline road / soil blending & PBR glossiness parity (`common_mdi_opaque_frag.glsl`, `shader_mdi.frag`, `shader.frag`, `common_material_decode.glsl`, `Material.cs`, `Material.InstanceParser.cs`, `Material.CharacterTextures.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`):**
  - Declared `in vec4 fVertexColor` and fixed all 4 `doSoilRvt` bugs (`uEnableRvtBlend` gate, `baked.a` gate, removed fake green fallback, added `fVertexColor.a` edge blend).
  - Added `computeDepthFade(0.85)` and `fVertexColor.a` masking to `shader_mdi.frag` `isSplineRoad`, and tightened spline road lifts (`+0.38/+0.12 → +0.14/+0.07m`).
  - Fixed `decodePackedSpecChannels` + `Material.cs` `!HasRealSpecularMap` chrome-mirror bug (neutral dielectric `(0.28, 0.0, 0.72, 1.0)` / `uSpecularMaskLayout=0` when no real spec map exists), removed `farLod` SMR fallback leak, replaced `ARM`/`ORM`/`MRA`/`RMA` substring collisions with whole-token matching, stopped `!isBuildingOrWoodChain` from blocking explicit `_SRM` swizzling, removed `"fruit"` from `isOpaqueBarkOrTrunk`, gated MDI skin SSS to `smId == 1u`, uploaded `uEnableCharGloss` in MDI, guarded `H_fill` in `shader_mdi.frag` ClearCoat, cleared `isMatteCloth` `ClearCoatWeight` to `0`, and passed `effMetallic` into `evaluateLobbyLocalLights`.
- **Fixed cel-shaded/anime skins, drawn eyes, translucent `Character_SeaFlake` Floor Grid bleed & neutral studio colors (`Material.cs`, `Material.CharacterTextures.cs`, `Material.InstanceParser.cs`, `SkeletalMeshRenderer.cs`, `MeshRenderSystem.cs`, `shader.frag`):**
  - Added `ShadingModelToon` (`6`) with data-driven detection for `M_MASTER_AnimeShading`, `Halftone`, `Toon`, `LitDiffuse`/`Color_Lit_Map`, `ShadedDiffuse`/`Color_Shaded_Map`, and `DistanceField_InkLines`/`DFL_Map`, overriding hijacked `MSM_Cloth` custom-data slots.
  - Guarded `StampAnimeEyePupils` so already-drawn irises/pupils are never overwritten with black dots.
  - Added `DeferTranslucentPass` / `RenderDeferredTranslucent` on `SkeletalMeshRenderer` so translucent character materials render after `GridRenderer`, and blocked `IsWaterSurface` on `/Characters/` assets so water skins never get flattened into world lake planes or crossed by the Floor Grid.
  - Balanced default non-lobby studio fill/ambient lighting (`skyAmbient`, `groundAmbient`, `fillColor`, `keyShadowFloor`).
- **Added `--test-scope=skin-audit-100` (`SelfTestRunner.SkinAudit100.cs`, `SelfTestRunner.ScopedDispatcher.cs`):** Deterministic multi-era outfit auditor with `5×5` contact sheets, RAM flushing every 10 skins, foreground-only `HeadDark` measurement, and master-material grouping. Verified `80` random skins initially (`FailedTex=0`, `ZeroTris=0`, `DefaultSpecNonZeroLayout=0`, `MirrorRough=0`) and `25/25 CLEAN` (`0` flagged, `33.9s`, `FinalRAM=3979 MB`) after fixes.

## [4.2.81] - 2026-12-29

### `MI_Turtle_Eyes` Fix (`v43.12`), Recursive Reload Guard, Universal Terrain Defaults, Shared Minimap Projection & Verified Zipline / Snapshot Flows
- **Fixed `MI_Turtle_Eyes` `IndexOutOfRangeException` on `v43.12` (`AbstractFileProvider.cs`, `FSoftObjectPath.cs`, `Material.BaseParser.cs`):**
  - *Root cause:* `M_TurtleEye` exposes empty `FSoftObjectPath` entries (`""`) inside `CMaterialParams2.Textures`; `AbstractFileProvider.FixPath` indexed `path[0]` without a length guard and `Material.BaseParser.ExtractBaseMaterialInfo` called `value.Load<UTexture2D>()` directly instead of `TryLoad`.
  - *Fix:* Guarded empty strings in `FixPath` (both before and after stripping leading `'/'`) and in `FSoftObjectPath.TryLoad`, and switched `ExtractBaseMaterialInfo` to `TryLoad<UTexture2D>`. Verified on `--profile=43.20`: `ExtractBaseMaterialInfo OK` and GL `MaterialCache.GetOrCreate OK` (`0` exceptions).
- **Fixed recursive self-test / debug-server launch on installation reload (`CUE4ParseService.cs`):**
  - *Root cause:* Calling `App.ReloadInstallationAsync()` (e.g. `Offline → Online` profile switch) invokes `LoadCoreSessionAsync(forceReload: true)`, which re-launched startup hooks (`SelfTestRunner.RunAsync()` / `LocalDebugServer.StartIfRequested()`) and caused a recursive reload cascade (`WS 2,856 → 5,728 → 7,844 MB`).
  - *Fix:* Added an atomic `Interlocked.CompareExchange(ref _startupHooksExecuted, 1, 0)` guard so startup hooks execute strictly once per process.
- **Improved `MAT_LOAD_ERR` diagnostics (`ModelPreviewWindowModel.WorldStreaming.cs`):** Now logs `ex.GetType().Name`, `ex.Message`, and the top stack frame instead of only the message.
- **Removed hardcoded `isVega` terrain defaults & deduplicated minimap projections (`RenderSettings.cs`, `MapInfo.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.Terrain.cs`, `ModelPreviewWindowModel.AtmosphereAndUi.cs`, `SelfTestRunner.cs`):**
  - Added shared `RenderSettings.DefaultTerrain*` constants (`1.20f / 1.30f / 1.45f / 1.00f`) used everywhere (`ApplyMapTerrainDefaults`, `ResetTerrainSliders`, ViewModel defaults, and `TerrainLayerPresetDto`).
  - Consolidated duplicated `Delilah` / `Vega` calibrated minimap overrides (for Epic's copy-pasted `Hera_V2` API metadata) into `MapInfo.ResolveMinimapProjection()` (Single Source of Truth across `Terrain.cs` × 2 and `SelfTestRunner.cs`).
- **Audited all `ZipLine_Spline` actors on `Vega_Terrain` (`v44.10`):** Verified `41/41` pole-to-pole `BP_Athena_Environmental_ZipLine_Spline_C` cables sit at their real world pole coordinates; the `9` segments reported at `(0,0,0)` belong to a single `BP_Athena_Environmental_ZipLine_Spline_Continuous_C` actor (`5MUH36U3QVFR33TKOJOW5SN9O`) whose cooked `ZiplineSpline` root and PhysX `BodySetup` genuinely reside at `(0,0,0)` (`-656..27745, 0..512, 0..2301` cm).
- **Added reusable `--test-scope=snapshot-verify` regression suite (`SelfTestRunner.SnapshotVerify.cs`):** End-to-end verification of `MI_Turtle_Eyes` (`v43.12`), zero auto-load Offline startup (`0` auto-loaded across `Maps`, `Lobbies`, `Game`), manual `Load Saved` without auto-select, `Clear` buttons, `Offline → Online` switch via `App.ReloadInstallationAsync()` (`4,872 ms`, `live=7/40`, `snap=0`, `HasActiveFdat=false`, **`RAM=2,644 MB`**), and `ZipLine_Spline` world-placement audit.

## [4.2.80] - 2026-12-29

### Zero Auto-Load Snapshots, `-3.0 GB` Double-Init Fix, Clean Scene/Session Transitions & Universal Discovery
- **Disabled automatic snapshot loading by default (`ApplicationSettingsViewModel.cs`, `MapViewModel.cs`, `LobbiesViewModel.cs`, `GameViewModel.cs`, `MapView.axaml`, `LobbiesView.axaml`, `GameView.axaml`):**
  - Added `AutoLoadSnapshots` (default `false`, opt-in checkbox in `Game` tab). On startup, tab open, or refresh, **no** `.fpmap`, `.flobby`, or `.fdat` files are peeked, listed, or auto-selected (avoids spinning up sleeping HDDs or accidentally hijacking live Fortnite scenes).
  - Added explicit **`Load Saved (N)`** buttons on `Maps`, `Lobbies`, and `Game`, plus **`Clear`** selection buttons on each `Game` card, and session-scoped manual import tracking so removing/unselecting snapshots never auto-reselects another one.
- **Fixed critical double `CUE4Parse` initialization on startup (`CUE4ParseService.cs`, `HomeViewModel.cs`, `LaunchPickerViewModel.cs`, `AppService.cs`):**
  - *Root cause:* `LaunchPickerViewModel.LaunchSelected()` opened `HomeView` (triggering `HomeViewModel.Initialize()`) and immediately called `LoadCoreSessionAsync()`, queueing a second full `Initialize()` behind `_loadSessionLock` without re-checking `_loadedProfileKey`, doubling startup time and leaking **`~3.0 GB` RAM** (`WS 3,000 → 6,010 MB`).
  - *Fix:* Guarded `LoadCoreSessionAsync(bool forceReload = false)` with `_loadedProfileKey` re-check inside `_loadSessionLock`, disposed any previous `Provider` in `Initialize()`, added `!_UEParse.IsOfflineMode` to `HomeViewModel`, routed Offline switching through `App.ReloadInstallationAsync()`, and added `LobbyCosmeticHelper.ClearCaches()` + `GameViewModel : IResettable` on profile switches. Verified in debug log: **`INIT_COUNT=1`, `WS=3,000 MB (-3,010 MB)`**.
- **Fixed `.fdat` / Game session state leaks & race conditions (`ModelPreviewWindowModel.cs`, `CharacterAndAnimation.cs`, `MapSnapshot.cs`, `FdatSnapshot.cs`, `WorldStreaming.cs`):**
  - `SaveOrUpdateFdatToPathAsync` only re-opens `.fdat` when `reopenAfter` was already active (never hijacks live Fortnite Locker on save) and only updates `GameSelectedFdatPath` when `AutoLoadSnapshots` is enabled.
  - `LoadFlobbySnapshotAsync` and `EnterStandaloneGameLobbyShellAsync` call `SetActiveFdat(null)` when no `fdatPath` is passed (removes stale `else if (HasActiveFdat)` resurrection).
  - `LoadScene` clears `ActiveFdatPath` and Game session flags synchronously before `EnqueueCommand` so `GameViewModel` can attach a requested `.fdat` without racing.
  - `ClearSceneAndReleaseMemory` unsubscribes `_attachedSocketHandlers` and clears idle clips; `LoadFpmapSnapshotAsync` adds `keepGameSession = false` and clears stale debug/occlusion state; `MapViewModel` & `LobbiesViewModel` add monotonic generation tokens/CTS and null guards (`MapView.axaml.cs` disables `Include Terrain` on `.fpmap` snapshots).
  - Fixed minimap capture check in `SaveMapSnapshotToPathAsync` so a different map's minimap is never embedded.
- **Removed hardcoded map & lobby names (`LobbiesViewModel.cs`, `GameViewModel.cs`, `WorldPartitionMap.cs`, `FpmapSerializer.cs`, `ModelPreviewWindowModel.MapSnapshot.cs`, `ModelPreviewWindowModel.LobbyUi.cs`):**
  - Replaced hardcoded `Season4410` / `Season4400` / `Season43` ranking with dynamic `TryExtractSeasonVersion()` descending order + `RankLobbyPriority()`.
  - Replaced hardcoded `Vega` fallback selection with generic `"Terrain"` map selection.
  - Replaced hardcoded `Delilah` minimap mismatch check with a regex codename check (preserving shared `Apollo_Terrain_Minimap`).
  - Derived `.fpmap` L0 default cell size from `options.MinGridDistance` instead of hardcoded `128f`.
  - Cleared default `_activeLobbySceneName` / `ActiveSceneLabel` from `"BP_Season4410Lobby"` to neutral `"Lobby"`.

## [4.2.79] - 2026-12-28

### `.flobby` UI Auto-Show, Facial Fixes, Pedestal Pinning, Auto-Refresh, Rivers/Splines/Ziplines, Overdraw Parity & `Reset Obj`
- **Auto-show Lobby UI on `.flobby` load (`ModelPreviewWindow.axaml.cs`, `LobbyUiOverlayWindow.cs`, `ModelPreviewWindowModel.LobbyUi.cs`, `ModelPreviewWindowModel.MapSnapshot.cs`):** Extracted `EnsureLobbyUiReady()` and `EnsureLobbyOverlayVisible()`; `ViewportHost.LayoutUpdated` re-syncs the overlay automatically and `SyncToViewport()` no longer hides while `IsLobbySceneActive`.
- **Bonesy 2× smile & Ruby blinking/facial animations (`FacialPoseEvaluator.cs`, `SkeletalPoseEvaluator.cs`, `SkeletalMeshRenderer.cs`):** `BakeCurrentAnimation()` now suppresses live facial bone application and natural blinking during sampling, eliminating double-applied bone deltas on `.fdat` playback. Added plural `eyes_close`/`eyelids_close` detection, kept natural blinking advancing when paused/stopped, and prevented unmapped curves from suppressing blink.
- **Pedestal pinning & kicks grounding (`SkeletalPoseEvaluator.cs`, `ModelPreviewWindowModel.LobbyLoadouts.cs`, `ModelPreviewWindowModel.FdatSnapshot.cs`):** Added `PinHorizontalRootOrPelvis` (hard-locks `root` `(X, Y)` + soft `14 * tanh(r / 14)` `pelvis` clamp), widened foot grounding downward clamp (`-0.30 → -0.55`), and called `sr.RefreshGroundOffsetFromSource()` on kicks updates.
- **Auto-refresh on snapshot removal (`LobbiesViewModel.cs`, `MapViewModel.cs`):** Removing `.flobby` / `.fpmap` automatically re-populates live game entries when a provider is mounted.
- **Dry/missing rivers in `.fpmap` (`FpmapSerializer.cs`):** Fixed transposed `Quaternion.FromMatrix(Matrix3.Transpose(...))` in `ExtractWorldTransformOrExact` (previously inverted river/lake yaw rotations by up to `53 m` off riverbeds; verified `errOld = 0.684 → errNew = 0.00000`). Preserves direct `comp.Transform` for terrain/water when parent is identity.
- **Gapped spline roads/sidewalks & zipline wires (`USplineMeshComponent.cs`, `MeshLodDto.StaticMesh.cs`, `MeshDto.cs`, `ExportContext.Unreal.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`, `StaticMeshGeometryCache.cs`):** Measures exact LOD0 vertex extent along `ForwardAxis` when `SplineBoundaryMin == SplineBoundaryMax`, rotates spline normals/tangents by `sliceTransform`, updates `StaticMeshDto.Bounds` from deformed geometry, resolves `BP_Athena_Environmental_ZipLine_Spline_C` poles from `PoleA`/`PoleB`/`HigherEndLocation`/`LowerEndLocation`, fixes `string.Join` `ArgumentNullException` when `overridePaths` is null, and adds `:{splineComp.GetMeshId()}` to the spline cache key with capped `[SPLINE_ERR]` logging.
- **`.fpmap` Overdraw parity & deduplicated terrain/water (`FpmapSerializer.cs`):** Propagated `inTerrainSubtree` recursively and added `seenWaterRefs` dedup (`128 → 64` terrain tiles; Overdraw `hit1=86% / hit2=13% / 3+=1%` live vs `87% / 12% / 1%` `.fpmap`, pixel-identical).
- **`Reset Obj` button (`MeshRenderSystem.Hlod.cs`, `MeshRenderSystem.cs`, `ModelPreviewWindowModel.AtmosphereAndUi.cs`, `ModelPreviewWindow.axaml`):** Tracks `_origMovedTransforms` and restores all dragged positions + hidden object visibility in one click next to `Drag (M)`.
- **Offline self-test guard (`CUE4ParseService.cs`):** Ensures `--self-test` still executes when `AppSettings` is saved in Offline (`None`) mode.

## [4.2.78] - 2026-12-28

### Live Lobby `Save .flobby` / `Save .fdat` Visibility Fix & Lobby UI WASD Lock
- **Visible `Save .flobby` & `Save .fdat` toolbar buttons (`ModelPreviewWindowModel.LobbyUi.cs`, `ModelPreviewWindowModel.MapSnapshot.cs`, `ModelPreviewWindowModel.CharacterAndAnimation.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`):**
  - *Root cause:* `_isLobbySceneActive` was missing `[NotifyPropertyChangedFor(nameof(CanSaveLobbySnapshot), nameof(CanSaveFdatSnapshot))]` and live scene transitions never notified those computed properties, leaving both buttons permanently hidden (`IsVisible=False`) when opening a live 3D Lobby (only `LoadFlobbySnapshotAsync` notified manually).
  - *Fix:* Added `[NotifyPropertyChangedFor]` on `_isLobbySceneActive` / `_isSnapshotSceneActive` / `HasMapTerrainSource`, centralized `NotifySnapshotButtonsChanged()` across all scene transitions (incl. standalone character previews and maps), and added a vertical separator (`CanSaveAnySnapshot`) right after `Clear RAM`.
- **Disabled `WASD` / `Q` / `E` camera movement while `Lobby UI` is ON (`RenderSettings.cs`, `RenderingXContext.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.LobbyUi.cs`):**
  - *Root cause:* `RenderingXContext.Update()` polled `GetAsyncKeyState(W/A/S/D/Q/E)` globally whenever the viewport or owned `LobbyUiOverlayWindow` was foreground, with no guard for active Lobby UI.
  - *Fix:* Added `RenderSettings.IsLobbyUiVisible` synced immediately in `OnShowLobbyUiChanged` and `SyncRenderSettingsToScene()`, skipping `ActiveCamera.UpdateMovement(...)` while `ShowLobbyUi == true` (hiding `Lobby UI` restores free camera flight immediately).

## [4.2.77] - 2026-12-28

### `USER` Handle Crash Fix (`1158`), Map-Edge Sky Fix, `.fdat` Idle Persistence, `.fpmap` Spawn Camera & No-Snapshot `Game` Mode
- **Critical crash fix — `Win32Exception (1158): ERROR_NO_MORE_USER_HANDLES` (`RawMouseInput.cs`, `RenderingXContext.cs`):**
  - *Root cause:* `RawMouseInput.TryCreate()` registered `RIDEV_INPUTSINK` permanently at startup; whenever `Context.Pause()` paused `RenderLoop()` or a long scene load ran, `PumpAndConsume()` stopped running and Windows queued one unread kernel `HRAWINPUT` `USER` handle per mouse packet (125–8000 Hz), exhausting Windows' 10,000 handle cap (`USER` jumped `84 → 823–921` in 8–10 s and hit `10,000` on 83 s map loads!).
  - *Fix:* `RawMouseInput` now starts unregistered and exposes `SetEnabled(bool)` — registers `RIDEV_INPUTSINK` strictly while actively mouse-looking inside the viewport (`_isLooking`), and immediately unregisters + drains queued `WM_INPUT` handles on mouse release, character drag, focus loss, pause, or minimize. Verified via 25 ms `kernel32.GetCurrentProcess()` monitor: **`PEAK=80` flat** across idle, overlays, `Context.Pause()`, and `.fpmap` load!
- **Sky/clouds disappearing at map edges (`MeshRenderSystem.cs`):**
  - *Root cause:* `MeshRenderSystem.ReleaseMemory()` cleared `_auxComponents` without preserving persistent still-registered components (specifically `GridMeshComponent` on `Root/Grid`). After scene reloads, `RebuildAuxLists()` left `_gridRenderer = null` and `EnsureSortedRenderList()` demoted the sky dome into the frustum/small-prop-culled mesh list, culling sky & clouds once flying away from `(0, 0, 0)`.
  - *Fix:* Preserve still-registered `IsAuxComponent(comp)` entries in `ReleaseMemory()`. Verified visually at center `(0, 140, 0)` and west edge `(-1400, 140, 0)`: identical royal blue sky & clouds (`calls=40 → 67`).
- **`.fdat` Lobby idle animations & offline `StopEmote()` T-pose fix (`FdatArchive.cs`, `FdatSerializer.cs`, `SkeletalPoseEvaluator.cs`, `ModelPreviewWindowModel.FdatSnapshot.cs`, `ModelPreviewWindowModel.LobbyEmoteWheel.cs`):**
  - Added `IdleClipId` to `FdatCosmeticItem` (backward-compatible fallback to `ClipId` for older `.fdat` files) and `OnPlaybackFinished` on `SkeletalPoseEvaluator`.
  - Always bakes true default outfit & sidekick Lobby idle animations on scratch CPU `SkeletonSnapshot`s independently of any active emote.
  - Cleared stale `_activeLobbyIdleMontage` / `_characterSignatureMontage` on offline `.flobby`/`.fdat` loads and updated `StopEmote()` to clear `OnPlaybackFinished` and fall back to `_activeFdatOutfitIdleClip` when offline (eliminates both stuck emotes and T-poses).
  - *Verified (`fdat-roundtrip`, `2204×1268`, saved while `Bob's Happy Dance` was actively playing!):* Offline spawns in **`RUBY_Idle@0.65→1.00s`** & **`Bonesy_Idle@1.35→1.70s`**, plays Emote Slot 0 (`Bob's Happy Dance@0.40s`), and `StopEmote()` returns cleanly to **`RUBY_Idle@0.35s`** (strict assert passed!).
- **`.fpmap` spawn camera inside island bounds (`FpmapSerializer.cs`, `ModelPreviewWindowModel.MapSnapshot.cs`):**
  - Computes playable `WorldCenter`/`WorldRadius` from exact terrain tile world AABBs (with robust `p5..p95` L0 instance fallback ignoring 30–51 km distant mountain vista meshes), spawning at `(385, 417.8, 385)` looking across the island (previously `(-9080, 1024, 4439)`).
- **`Game` tab launchable without imported snapshots (`GameViewModel.cs`, `ModelPreviewWindowModel.MapSnapshot.cs`, `ModelPreviewWindowModel.LobbyUi.cs`):**
  - `CanLaunchGame => !IsBusy;`, added `EnterStandaloneGameLobbyShellAsync()` for strictly offline zero-snapshot launches, and live VFS fallback to `Season4410` / `Vega` when Fortnite files are mounted.

## [4.2.76] - 2026-12-28

### Updatable `.fdat` Locker Snapshot Pack, Always-Visible `Game` Tab & Hybrid `.fdat`/Live Fallback
- **Content-addressed `.fdat` binary format (`FdatArchive.cs`, `FdatSerializer.cs`):**
  - Magic `FDAT0001`, Zstd L2, atomic `<target>.fdat.tmp` → `File.Move` inside the target folder (zero SSD temp writes), SHA-256 deduplicated self-contained blobs (`Texture`, `Material`, `SkeletalMesh`, `StaticMesh`, `AnimClip`, `Icon`).
  - Reuses shared `internal` binary helpers extracted into `FpmapSerializer.cs` (`StringTableBuilder`, `WriteMaterialRecord`/`ReadMaterialRecord`, `WriteTextureSnapshot`/`ReadTextureSnapshot`, `WriteBox`/`ReadBox`, `PackMaterialFlags`/`UnpackMaterialFlags`).
  - Supports **zero-decompression raw copy-through** when updating an existing `.fdat` (even in-place — closes `FdatReader` prior to atomic `File.Move`), preserving full-quality GPU textures/mip chains without downscaling.
- **Full offline skeletal, facial, socket & animation playback (`FacialPoseEvaluator.cs`, `SkeletalPoseEvaluator.cs`, `SkeletalMeshRenderer.cs`, `SkeletalMeshComponent.cs`, `MeshActor.cs`):**
  - Added `FacialPoseSnapshot` + `ApplyBakedWeights`, `SkeletonSnapshot`, `BakedAnimClip` / `BakeCurrentAnimation` / `PlayBaked` (remapped by `boneName` across humanoid rigs, with natural idle blinking & live `DynamicBoneSolver` physics!), `SkeletalMeshSnapshot`, `SocketAttachInfo`, and nullable `SkeletalMeshComponent.Mesh`.
- **Always-visible `Game` tab & hybrid resolution (`AppWindow.axaml`, `GameView.axaml`, `GameViewModel.cs`, `ModelPreviewWindow.axaml`, `ModelPreviewWindowModel.FdatSnapshot.cs`, `ModelPreviewWindowModel.MapSnapshot.cs`, `ModelPreviewWindowModel.LobbyLoadouts.cs`, `ModelPreviewWindowModel.LobbyEmoteWheel.cs`, `ModelPreviewWindowModel.LobbyUi.cs`, `ApplicationSettingsViewModel.cs`):**
  - `Game` tab is now always visible (both online and offline) with a 3-card layout (`.flobby` + `.fdat` + `.fpmap` + Hybrid/Offline badge).
  - **`Save .fdat`** dropdown (`Update Active .fdat` / `Save / Update .fdat As...` / `Choose Default .fdat Folder...`) captures **only currently loaded Locker items** (outfit, backbling, pickaxe, kicks, sidekick + active style, emote wheel slots & pre-baked wheel montages without disturbing the visible pose, PNG icons, and `LastLoadout`).
  - **Hybrid resolution:** Locker picker, cosmetic equipping, outfit re-attachment (`backbling`/`pickaxe`/`kicks`), and Emote Wheel always check `.fdat` first (instant, offline-safe) and fall back seamlessly to live Fortnite game files when mounted.
- **Fixes verified during round-trip testing:**
  - *Background-thread `Geometry.Parse` crash:* Guarded `RefreshEmoteWheel()` via `Avalonia.Threading.Dispatcher.UIThread.CheckAccess()`.
  - *Lobby→Match sky/LUT bleed:* Reset `Scene.ActiveLutStrength = 0f` and `TimeOfDayPresetIndex = ETimeOfDayPreset.Day` (`12:30`) in `LoadFpmapSnapshotAsync` (`.fpmap` daytime brightness now matches standalone & live `Vega_Terrain`).
  - *Outfit swap preserving attachments:* `TrySpawnCosmeticFromFdatAsync("outfit", ...)` re-attaches active `backbling`, `pickaxe`, and `kicks` (`.fdat`-first, live fallback).
- **Verified (`--test-scope=fdat-roundtrip`, `2204×1268`):**
  - `Locker_test.fdat` initial save (Ruby + Bonesy + BackBling + Kicks + 2 Emotes + Wheel): **`12.7 MB` in `571 ms`** (`added=55, dedup=74`).
  - Incremental in-place update (+ 2nd outfit `SportsFashion`): **`17.8 MB` in `204 ms`** (`copied=55, added=25, dedup=131`, `Peek 0 ms`).
  - Strict offline (`UEParse.Provider == null`): Outfit #2 load **`2,380 ms` (`3,203 MB` RAM)**, Ruby switch **`MAE 5.76` vs live**, Emote Slot 0 **`IsEmotePlaying=True`**, `PLAY → Vega_Terrain_test.fpmap` **`9,970 ms`** (`7,657 ms` map load, `TodH=12.50`, `Mean RGB [98.2, 122.9, 152.1]`), `Back to Lobby` + hybrid `.fdat` hit / live fallback verified!

## [4.2.75] - 2026-12-28

### Standalone `.flobby` Lobby Snapshots, Offline-Only `Game` Tab & `PLAY` → `.fpmap` Match Launch Flow
- **Shared `.flobby` format (`FpmapArchive.cs`, `FpmapSerializer.cs`):** Added `EFpmapFlags.IsLobby`, `EFpmapSection.LobbyMeta`, `FpmapManifest.IsLobby`, and `FpmapLobbyMetadata` (camera `Pos/Forward/FieldOfView/Near/Far`, `BackgroundLabel/Color`, `LightIntensity`, `TimeOfDayPresetIndex/Hours`, `ActiveLobbyLights[]`) — zero duplication with `.fpmap`!
- **`Save .flobby` / `Import .flobby` & offline `Lobbies` tab (`ModelPreviewWindowModel.MapSnapshot.cs`, `ModelPreviewWindow.axaml`, `LobbiesViewModel.cs`, `LobbiesView.axaml`, `AppWindow.axaml`):** Saves clean 3D lobby stages (excluding character/sidekick actors), unlocks **Lobbies** offline (`Import .flobby` / `Remove Snapshot`, registry-only), and adds **`Save .flobby`** + **`Back to Lobby`** buttons to the 3D Viewer toolbar.
- **New offline-only `Game` tab (`GameView.axaml`, `GameView.axaml.cs`, `GameViewModel.cs`, `AppServices.cs`, `LaunchPickerViewModel.cs`, `ModelPreviewWindowModel.LobbyUi.cs`):**
  - Visible **exclusively** when `UEParse.IsOfflineMode` (`EFortniteVersion.None` / **`Start Offline (.fpmap)`** now lands straight on `Game`).
  - Pairs any imported `.flobby` with any imported `.fpmap` (shows embedded minimap preview + file sizes/counts, persisted in `AppSettings.Application`).
  - Pressing **`PLAY`** (Build / Zero Build / any mode) inside the Lobby UI switches cleanly to the loading screen (`Loading Match — <mode>...`) and loads the `.fpmap` island offline (resetting `FieldOfView = 70°`, `Near/Far`, `LightIntensity = 1.0`, `TimeOfDayPresetIndex = MapDefault` and keeping `GameSessionLobbyPath` so **`Back to Lobby`** returns cleanly).
- **Verified (`--test-scope=game-roundtrip`, `2204×1268`, `UEParse.Provider == null`):**
  - `Winterfest4410_test.flobby`: **`13.9 MB` (`NoTex ≈ 0.8 MB`)** saved in **`379 ms`**, `Peek 13 ms`, offline Lobby load **`194 ms` (`2,902 MB`)**.
  - `PLAY (Zero Build, Solo)` → `Vega_Terrain_test.fpmap`: **`11,003 ms`** (`218,314` meshes, **`4,763 MB` RAM**, `ShowLobbyUi=False`, `InMatch=True`), wide-angle `match_from_lobby.jpg` & `lobby_offline.jpg` spotless; `Back to Lobby` round-trip verified.

## [4.2.74] - 2026-12-28

### Standalone `.fpmap` Offline Map Snapshots, `ExactMatrixOverride`, Regular L0 Grid Selection & `EFortniteVersion.None` Offline Mode
- **Portable `.fpmap` binary archive (`FortnitePorting.Rendering/MapSnapshot/FpmapArchive.cs`, `FpmapSerializer.cs`):**
  - Uses already-referenced `ZstdSharp.Port` (level 2, zero new NuGet packages), single sequential atomic write (`<target>.fpmap.tmp` → `File.Move(..., overwrite: true)` inside the target folder — zero SSD temp writes), and read-only `RandomAccess.Read` cell streaming.
  - Saves/restores full GPU scene offline (`UEParse.Provider == null`): chunked geometries (`uint16` indices where `<= 65,535`, LOD chains, RVT copies), all `RenderMaterial` flags/scalars/vectors, GPU textures (`GL.GetCompressedTexImage` mip chains / linear `Rgba8` / `R8`), 3-layer terrain weightmaps + 5 dynamic LOD IBOs, water bodies, atmosphere/PPV JSON (custom OpenTK `Vector3`/`Vector4` converters), HDR `EnvPanorama`, LUT, embedded `2048×2048` minimap, and seekable `CellData` + `BakeRvtFromTerrain` & `ClampToEdge` on reload.
- **Root-cause fixes discovered during visual verification:**
  - *Double gamma (`Srgb8Alpha8` vs `Rgba8`):* `Texture2D.TryCaptureForSnapshot` promoted linear-stored `Rgba8` textures to `Srgb8Alpha8`, causing double `pow(2.2)` darkening on roads/roofs — fixed to keep `InternalFormat.Rgba8` / `R8` matching `TextureCache.cs`.
  - *Wrong fence/nested prop rotations & mirroring:* `SaveScene` dropped parent rotations (`rot = mc.Transform.Rotation`) and read local `Transform` on terrain/water. Added `SpatialComponent.ExactMatrixOverride` (`flag 32` raw `Matrix4`) and `ExtractWorldTransformOrExact(WorldMatrix)` (`Quaternion.FromMatrix` + `det < 0` + shear detection) across instances, terrain tiles, and water bodies.
  - *Irregular/blocked snapshot minimap grid:* `LoadFromSnapshotAsync` now snaps L0 cells to exact regular `(GridX + 0.5) * cellSize` centers and stores HLOD IDs in `_snapshotHlodCellIds` instead of polluting `Grids` with unclickable overlapping squares.
  - *Missing `EnvPanorama` HDR & post-save RAM:* Added `EFpmapSection.EnvPanorama` save/restore and `TrimWorkingSet(aggressive: true)` after snapshot export (`RAM_AFTER: 10,669 → 6,348 MB`).
- **Offline UI & zero-game-files startup (`Enums.cs`, `InstallationProfile.cs`, `CUE4ParseService.cs`, `LaunchPickerView.axaml`, `LaunchPickerViewModel.cs`, `HomeView.axaml`, `AppWindow.axaml`, `MapView.axaml`, `MapViewModel.cs`, `ModelPreviewWindow.axaml`, `ModelPreviewWindowModel.MapSnapshot.cs`):**
  - Added `EFortniteVersion.None ("None (Offline / .fpmap Only)")` + one-click **`Start Offline (.fpmap)`** button on LaunchPicker (skips `UEParse` init/dialogs, hides `0%` progress/pulse loaders).
  - Enabled **Maps** tab unconditionally offline, added **`Import .fpmap`** (visible to all users, any disk location) / **`Remove Snapshot`** (registry only, never deletes user files), and added **`Save .fpmap`** toolbar dropdown (`Full`, `Geometry Only`, `Choose Default Snapshot Folder...`; path never hardcoded in code).
- **Verified (`Vega_Terrain`, `2204×1268`, `--test-scope=fpmap-roundtrip`, `UEParse.Provider == null`):**
  - Archive size: **`1,110.4 MB` (`1.08 GB`, `NoTex ≈ 530.1 MB`)** in `16.6 s` (`Textures 580.3 MB`, `Terrain 365.1 MB`, `Geometries 151.6 MB`, `CellData 8.8 MB`, `Minimap 3.3 MB`, `StringTable 0.9 MB`).
  - `FPMAP_PEEK`: **`20 ms`** | `Grids=373 (L0=373, HLOD=0)` | partial 25-L0 load **`7,460 ms` (`5,191 MB`)** | full offline load **`8,401 ms` vs `65,848 ms` live (`7.8×` faster, `5,677 MB` RAM vs `5,771 MB` live)**.
  - Visual parity (`lit_town_fpmap.jpg` vs `lit_town_v4270.jpg`): **`Live [96.7, 121.6, 150.9]` vs `Fpmap [96.8, 121.6, 151.0]` (`MAE 5.0`)**, **`344.9 FPS` (`1% Low 249.6`, `P95 3.47 ms`)**.

## [4.2.73] - 2026-12-28

### `2.0×` Faster Cold Map Loading (`82.8 s → 41.7 s`), `-1.1 GB` Post-Load RAM, Shadow Sort Spike Fix & Unified Work-Stealing Streaming Pipeline
- **Root cause #1 — Eager `IoPackage.ImportedPackages` & missing header cache (`external/CUE4Parse/CUE4Parse/UE4/Assets/IoPackage.cs`, `FileProvider/Vfs/AbstractVfsFileProvider.cs`):**
  - *Why it was slow:* Touching the very first actor in any World Partition cell eagerly decompressed and parsed all 100–400 imported packages (unused textures, materials, sounds, meshes) with zero package caching (`ActorLoad = 158,263 ms` thread-ms across 74,771 actors; `dGC = 2,393/1,553/17`).
  - *Fix:* Replaced eager `ImportedPackages` / `ImportedPackagesAllVersions` array loads with lock-free per-slot lazy `GetImportedPackage` / `GetImportedPackagesAllVersions` (`Volatile.Read/Write`, 100% backward-compatible) and added opt-in bounded `BeginScopedIoPackageCache(8192)` / `EndScopedIoPackageCache()` (caches only small headers `<= 32` exports / `<= 128 KB`, released in `FinishStreamingWorldLoadAsync`, `ClearSceneAndReleaseMemory`, and `WorldPartitionMap` `try/finally`).
- **Root cause #2 — `16` mid-stream stop-the-world Gen2 GC compactions (`ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`):**
  - *Why it was slow:* `CompactLohAdaptive` (`900 MB` headroom) triggered `16` blocking `GC.Collect(2, Aggressive)` pauses totaling `21,576 ms` even on `48 GB` RAM PCs.
  - *Fix:* Added `ComputeStreamingLohHeadroomBytes()` (`550 MB` on constrained `<= 16 GB` PCs, `2,560 MB` / `8.5 GB` WorkingSet ceiling on `> 16 GB` PCs) plus a single `TrimWorkingSet(aggressive: true)` at the end of `FinishStreamingWorldLoadAsync` (awaited off the GL thread so RAM compacts immediately before Terrain/Textures).
- **Root cause #3 — Duplicated batch-barrier streaming loops & redundant per-instance work (`ExportService.cs`, `WorldPartitionMap.cs`, `SelfTestRunner.WatchTour.cs`, `StaticMeshRenderer.cs`, `ExportContext.Unreal.cs`, `ExportContext.Mesh.cs`):**
  - Unified World Partition streaming into `ExportService.StreamWorldCellsForViewerAsync` using a bounded `Channel<MeshExport>(24)` (`16` on constrained RAM) + capped `StageA` pack workers (`cores/2`) to eliminate 41–80 batch barriers and keep peak memory flat.
  - Replaced `3× LINQ .Max()` per mesh in both `StaticMeshRenderer` constructors with zero-alloc `ComputeSlotCount(...)`, removed 218K wasted `RegisterOrGetHlodCell` calls during streaming, avoided loading HLOD `UStaticMesh` when `actor.Name` already encodes grid coords, and added detailed subphase loading diagnostics (`LOAD_PROFILE`, `LOAD_STAGES`, `LOAD_CACHES`, `LOAD_SM_CACHE`, `LOAD_EXPORT_BD`).
- **Eliminated `c0 sort=636.8 ms` texture-ready spike (`MeshRenderSystem.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`):** Added `MeshRenderSystem.FlushPendingSort()` and called it inside Stage 3 `Apply` under the loading screen, plus `[SORT_REBUILD]` logging for any sort `>= 5,000` entries or `>= 20 ms`.
- **Measured (`Vega_Terrain`, maximized `2204×1268`, `1,906` cells, `218,327` meshes, `131.0M` tris, ZERO disk cache):**
  - `TotalWall`: **`82,788 → 41,731 ms (-49.6%)`** (`40,687 ms` in W2) | `FULL_LOADED`: **`84,915 → 43,771 ms`** | `ActorLoad`: **`158,263 → 35,071 ms` (`19,756 ms` in W2)** | `dGC`: **`2,393/1,553/17 → 1,299/1,272/5`**.
  - `RAM`: `FULL_LOADED` **`5,837 → 4,712 MB (-1,125 MB)`** | `TEXTURES READY` **`Td 6,444 → 3,407 ms (-47.1%) | RAM 7,196 → 6,857 MB (-339 MB)`**.
  - `watch-tour` records: `01_WF` **`590.7 FPS (1.61 ms)`** | `02_WF_H1` **`550.1 FPS (1.74 ms)`** | `03_WF_Ter1` **`501.0 FPS (1% 329.1, Max 4.11 ms, dGC 0/0/0)`** | `04_Map` **`281.5 FPS (3.44 ms)`** | `05_Map_VS` **`120.0 FPS (1% 118.2, P95 8.34 ms, Max 9.18 ms)`** | `06_Town` **`324.4 FPS (1% 245.7, P95 3.69 ms, Max 4.29 ms, GPU 3.01 ms, dGC 0/0/0)`**. Visual parity spotless (`lit_town_v4270.jpg`, `od_b_all yellow=0.8%`).

## [4.2.72] - 2026-12-28

### Lean `landscape_real_lit.frag` + `shader_mdi_opaque_world_lit.frag` Variants, Zero-SFU Fresnel, Linear Static-Water SSR, `uViewProj` Scatter & Forced-Maximized `2204×1268` Benchmarks
- **Eliminated uber-shader register pressure via single-source-of-truth `#include` splits (`common_landscape_frag.glsl`, `landscape_real_lit.frag`, `common_mdi_opaque_frag.glsl`, `shader_mdi_opaque_world_lit.frag`, `StaticMeshRenderer.cs`, `MeshRenderSystem.Mdi.cs`):**
  - *Root cause:* Compiling dead `voronoiPainterly` 3×3 loops, `snoise2DGrad`, `CelShading`, `Lobby`/hair/cloth lighting, and `ViewMode 1..16` branches inside `landscape.frag` (1,379 lines) and `shader_mdi_opaque.frag` (865 lines) bloated VGPR allocation and starved RTX occupancy even when branches were skipped at runtime.
  - *Fix:* Split both shaders using `#define LANDSCAPE_FAST_REAL_TEX` and `#define MDI_OPAQUE_WORLD_LIT` (zero duplication) and routed world `Lit` textured non-Cel frames to the lean variants; tracked `_lastLandscapeUniformShader` so switching modes always refreshes uniforms cleanly.
- **Shader ALU, texture & SSR optimizations (`common_brdf.glsl`, `common_landscape_frag.glsl`, `common_mdi_opaque_frag.glsl`, `shader_mdi.frag`, `ground_scatter.vert`, `GroundScatterRenderer.cs`, `common_scatter_frag.glsl`, `common_static_water.glsl`, `water.frag`):**
  - Replaced `pow(1 - cosTheta, 5.0)` in `fresnelSchlick` / `fresnelSchlickRoughness` with exact `t2 * t2 * t`; replaced `pow(..., 3.0/4.0)` and `pow(abs(N), 4.0)` with exact multiplies; replaced missed `shader_mdi.frag` `uAtmSkyHorizon` `pow(2.2)` with `atmSrgbToLinFast`.
  - In `common_landscape_frag.glsl`: gated `diffuse1/2/3` & `normal3` behind `farmOverlayAmt < 0.985`, deferred 4-neighbor `fgSize` `texelFetch` inside non-wheat farm beds (`< 120 m`), early-exited the 16-tap hole closer (`< 160 m`), faded `colMain` out past `240 m` (1-tap overview), and switched cliff triplanar to 1-axis past `280 m`.
  - In `common_mdi_opaque_frag.glsl` / `shader_mdi.frag`: gated `doSoilRvt` micro-detail (`< 180 m`) and skipped `Lo_fill` GGX on matte/rock/`roughness > 0.78`.
  - Pre-multiplied `uViewProj` once on CPU in `GroundScatterRenderer.cs` (both Z-prepass & color pass) and tightened scatter normal maps (`26 → 18 m`).
  - Upgraded `common_static_water.glsl` `traceStaticWaterSSR` to linear `startClip + dirClip * t` (`2×` mat4 vs `14×`), division-free `invZ` binary search, IGN dither, and `10` steps; reused `midExp` transmittance in both water shaders and used `evaluateUe5SkyGradient` past `750 m` in `water.frag`.
- **Always-maximized benchmark windows (`SelfTestRunner.ScopedDispatcher.cs`, `SelfTestRunner.PerfBench.cs`):** Forced `WindowState.Maximized` (`2204×1268`) inside `StreamMapCellsForTestAsync` (matching `watch-tour`), re-read settled `ClientSize` before reporting, and added explicit `[RES_MISMATCH]` warnings on baseline diffs.
- **Measured (`Vega_Terrain`, maximized `2204×1268`):**
  - *`perf-bench` vs `v4.2.71` Run 2:* `farm_wheat_close` **`262.9 → 275.9 FPS` (`Ter 0.99 → 0.88 ms`, `0.78` in Run 1)** | `dense_town_fence` **`340.4 → 363.8 FPS (+6.9%)` (`Ter 0.64 → 0.60`, `Opq 0.80 → 0.74`, `Msk 0.52 → 0.44`)** | `waterfall_l0_water` **`337.6 → 361.7 FPS (+7.1%)` (`Opq 0.85 → 0.63 [-25.9%]`, `Ter 0.53 → 0.44`, `Water 0.53 → 0.44`)** | `high_overview_hlod` **`347.0 → 364.8 FPS (+5.1%)` (`Ter 0.92 → 0.84`, `Opq 0.67 → 0.61`)** | `camera_turn_sweep` **`323.4 → 343.8 FPS (+6.3%, 1% 117.5 → 212.6)`** | `PeakRAM` **`6,835 → 6,586 MB`**.
  - *Full-map `watch-tour` (`218,305` meshes):* `01_WF` **`561.1 → 595.3 FPS (GPU 1.64 → 1.57 ms)`** | `02_WF_H1` **`447.5 → 531.0 FPS (+18.7%, GPU 2.17 → 1.80 ms)`** | `06_Town` **`263.5 → 313.6 FPS (+19.0%, 1% 171.1 → 206.8, GPU 3.70 → 3.09 ms [-16.5%], Ter 0.55 → 0.40, Opq 1.19 → 1.01, Msk 0.31 → 0.26, AO 0.22 → 0.13)`**. Visually clean (`lit_town_v4270.jpg`).

## [4.2.71] - 2026-12-28

### `ssao.frag` `-65%`, `MeshPartition` Weight-Guards, `common_atmosphere.glsl` Gradient + Polynomial sRGB, Dense Small-Prop LOD Rule, `0.28× / 0.72×` LOD Transitions & Record `perf-bench` FPS
- **Eliminated wasted `uSceneTex.a` reads in `ssao.frag` (`AO 0.43 → 0.15–0.22 ms`, `-60..65%` in `town_close`):**
  - *Root cause:* With `EnableGrassAmbientOcclusion = false` / `EnableCropAmbientOcclusion = false` (default), `needAlphaMask` fired up to `16` full-res random-access `uSceneTex.a` fetches per half-res AO pixel `< 42 m` even when `occA == 0 && occB == 0 && pairRaw == 0` (flat walls, roofs, roads, snow)!
  - *Fix:* Guarded each `uSceneTex.a` fetch by `w > 0.001 && (occ > 0.001 || pairRaw > 0.001)` (100% mathematically identical!), removed dead `rMid`, and pre-folded `linA2`/`linB2`.
- **Weight-guarded `MeshPartition`, trimmed world shader ALU & removed `GpuMaterialData` 176B struct copies (`shader_mdi_opaque.frag`, `shader_mdi.{vert,frag}`, `zprepass_mdi_masked.{vert,frag}`, `shadow_mdi.frag`, `landscape.frag`):**
  - Computed `geoUp`/`rockW`/`beachW`/`snowW`/`rvtSnow` first on `CompiledSectionMIC_*` so unused `uMpGrassTex`/`uMpSandTex`/`uMpRockTex` (6 taps → 3 beyond `1200 m`)/`uMpSnowTex` taps are skipped.
  - Gated world `uEnableSubsurface` to `smId == 1u`, `satinSpec` extra GGX to `< 95 m`, world `Lo_rim` to `< 220 m`, tightened `farLod` (`420 → 280 m`) & `farMaskedLod` (`260 → 180 m`, skipping `Lo_fill` GGX/`Lo_rim`/`clearCoat`/distant SSS on `farMaskedLod || isOctImpostor`).
  - Gated `landscape.frag` 4-neighbor `fgSize` `texelFetch` (`< 220 m`), warped `uTileWeightArray` (`< 260 m`), raised `triW` sliver threshold `0.02 → 0.06`, and capped `closePerturb` (`< 115 m`).
  - Replaced whole `GpuMaterialData mat = uMaterials[matIdx];` copies across all 5 MDI shaders with `4-byte` `mFlags` + targeted field reads (`0` duplicate `length()` in `zprepass_mdi_masked.frag`).
- **Streamlined `common_atmosphere.glsl` (`evaluateUe5SkyGradient`, `atmSrgbToLinFast`, `4`-octave clouds):**
  - Fog tinting no longer evaluates starfield hashes, moon disks, or `pow(sunDot, 220)` solar disks on solid world pixels, and skips gradient evaluation when `fogFactor <= 0.004`.
  - Replaced `4×` per-pixel `pow(vec3, 2.2)` UBO conversions with 3-FMA `atmSrgbToLinFast` (`< 0.003` max error in `[0,1]`) and lowered `atmCloudFbm` from `5 → 4` octaves.
- **Universal dense small-prop LOD rule & balanced `0.28× / 0.72×` LOD transitions (`MeshRenderSystem.cs`, `MeshRenderSystem.Mdi.cs`):**
  - Any `HLOD=0` static mesh with `radius < 4.0 m`, `FarLodGeometry != null`, and `triDensity > 1,200 tris/m²` (e.g. `SM_Garland_Merge` `10,001 → 2,401` tris past `26 m`) now qualifies for `BFlagDenseFoliage` (`06_Town` immediately dropped **`-106K` tris** before even shifting LOD distances!).
  - Tuned `midTh = 0.28× LodDistance` (`140 / 91 / 49 m`) and `effFarTh = 0.72× LodDistance` (`360 / 234 / 126 m`); added zero-overhead `TRIS_BRK` (`LOD`/`HLOD`/bucket) + full `Shd/Ssr/Blm` reporting to `watch-tour`.
- **Measured (`Vega_Terrain`):**
  - *Full-map `watch-tour` (`2204×1268`, `218,305` meshes):* `01_WF` **`522.6 → 561.1 FPS (GPU 1.77 → 1.64 ms)`**, `03_WF_Ter1` **`449.8 → 486.5 FPS (1% 197.0 → 254.0, Tris -15.0%)`**, `04_Map` **`233.5 → 242.8 FPS (GPU 4.15 → 3.96 ms, Opq 1.44 → 1.28 ms, Msk 0.47 → 0.37 ms, Tris 3.51M → 3.14M)`**, `05_Map_VS` **`120.0 FPS (GPU 4.63 → 4.33 ms, Tris -8.6%)`**, `06_Town` **`RenTris 3.23M → 2.66M (-17.6%, -581.7K at end), L0 -45.7%`**.
  - *`perf-bench` (`1042×694` vs `v4.2.67` — **new all-time records!**):* `farm_wheat_close` **`436.1 → 458.8 FPS`**, `dense_town_fence` **`624.7 → 666.9 FPS (GPU 1.42 ms, Tris -17.0%)`**, **`waterfall_l0_water = 765.3 FPS (GPU 1.24 ms, P95 1.63 ms)`**, **`high_overview_hlod = 716.3 FPS (+10.7%, GPU 1.43 ms, Tris -21.4% vs base)`**.

## [4.2.70] - 2026-12-28

### `_auxListsDirty` `595.9 ms` Freeze Fix, Daytime `M_FarLights` Overdraw Elimination (`-96.8%` Yellow), Hybrid Water Routing, CSM Flight Throttle & Measured 2-Pass GPU Hi-Z Rejection
- **Eliminated `595.9 ms` freeze on Terrain / Grass / Water enable (`MeshRenderSystem.cs`, `ModelPreviewWindowModel.Terrain.cs`):**
  - *Root cause:* Adding terrain/grass/water components triggered `_renderListDirty = true`, forcing `EnsureSortedRenderList()` to re-sort and recompute AABBs for all **`218,305`** static meshes (`c0 sort = 595.9 ms` of a `597.15 ms` shadow spike — rendering both CSM cascades took only **`1.0 ms`**!).
  - *Fix:* Split `_auxComponents` / `_auxListsDirty` / `MarkAuxDirty()` / `RebuildAuxLists()` for `GridRenderer`, `WaterRenderer`, `TerrainFoliageRenderer`, `GroundScatterRenderer`, and `StaticMeshRenderer { IsLandscape: true }` without bumping `SceneVersion`.
  - *Measured (`Vega_Terrain`, `2204×1268`, `218,305` meshes):* `03_WF_T0_Ter1_W0_H0` **`AvgFPS 294.5 → 450.3 (+52.9%) | 1% Low 8.7 → 207.3 (23.8×) | MaxMs 742.08 → 27.10 ms (-96.3%) | c0 sort 595.9 → 0.0 ms`**.
- **Eliminated `24.9%` screen octagonal daytime Overdraw (`MeshRenderSystem.Mdi.cs`, `Material.Mappings.cs`):**
  - *Root cause:* Bucket isolation (`town_close`) proved `Terrain` (`0.0%`), `Opaque` (`0.4%`), `TwoSided` (`0.0%`), and `Masked` (`0.3%`) were already clean; ALL giant yellow octagons came from **`BP_FarLights_V2` (`M_FarLights`, `234 × 12 tris, r = 4.1 m`)** plus **`M_Barrier_BoundsTranslucent_01`** in `_mdiAdditiveCmds`.
  - *Fix:* Skipped `FarLights` additive octagons in daylight (`NightFactor < 0.35f`, keeping night glow intact) and added `"BoundsTranslucent"` / `"M_Barrier_Bounds"` to `ShadowProxyKeywords`. (Kept `M_EnvironmentGlass_Master` safe — no blind `alpha < 0.005` discard.)
  - *Measured (`town_close`, `2204×1268`):* `od_b_mditrans` **`green 24.8% → 0.1%`, `yellow 3.3% → 1.2%`, `orange 0.3% → 0.0%`**; `od_b_all` **`yellow 24.9% → 0.8% (-96.8%)`, `orange 3.4% → 1.2%`, `red 0.8% → 0.5%`**; `06_Town_T1_Uncap` **`219.7 → 259.7 FPS (+18.2%) | GPU 4.43 → 3.75 ms (-15.3%) | dGC 0/0/0`**.
- **Fixed post-GC catch-up burst, throttled fast-flight CSM rebuilds & routed hybrid waterfalls (`RenderingXContext.cs`, `Scene.cs`, `MeshRenderSystem.{cs,Mdi}.cs`):**
  - Re-anchored `PaceBeforeSwapToVBlank` when `now > nextDeadlineTicks + period / 2` (eliminates `125.3 FPS` post-GC burst); scaled `nearMoveDist` / `farMoveDist` & `cooldown 4 → 6` (`05_Map_T1_HiZ_OFF_VS`: `Shd# 224 → 160 (-28.6%)`, `120.0 FPS | 1% 114.7 | MaxMs 8.85 ms | dGC 0/0/0`); added `[SHADOW_SPIKE]` `c0 | c1` telemetry.
  - Added `AllDrawableSectionsAreWater` + per-section water skip so hybrid multi-material dam waterfalls vanish cleanly when `Water=OFF`.
- **Implemented & measured 2-Pass GPU Hi-Z Occlusion Culling (`Shaders/hiz_{build,cull}.comp`, `Core/GpuHiZCuller.cs`, `GpuProfiler.cs` fixed `2×9` grid):**
  - Fixed OpenGL feedback loop by unbinding `_sceneFbo` during 4-mip `4×` pyramid build; verified visual parity (`town_close 0.040%`, `fullmap_mid 0.063%`, `wall_waterfall 0.394%`).
  - *Decision:* Only `2.5–3.8%` of frustum-passing tris were truly occluded, while SSBO uploads + barriers dropped FPS **`-23%` to `-35%`** on RTX (`Map 197.5 → 137.4`, `Wall 271.7 → 209.3`, `Town 229.0 → 149.7`). Kept **`EnableGpuHiZCulling = false`** by default (`0.00 ms` overhead) behind opt-in toggle.

## [4.2.69] - 2026-12-28

### Universal Fixed-Phase Presentation (`Render → GL.Flush → Wait → SwapBuffers`), `fenceRing[3]` Queue Cap, Win32 Raw Input Mouse (`WM_INPUT`) & Full-Map `watch-tour`
- **Moved pacing RIGHT BEFORE `SwapBuffers()` (`RenderingXContext.cs`, `GpuProfiler.cs`):**
  - *Root cause:* Sleeping *after* `SwapBuffers()` with `lead = 1.8 ms` made light scenes (`Textures=OFF, Terrain=OFF`, `Render ≈ 0.5 ms`) swap right inside DWM's compose danger zone (`VBlank - 1.2 ms`), while heavier scenes (`Textures=ON, Terrain=ON`, `Render ≈ 3.5 ms`) landed cleanly *after* compose!
  - *Fix:* Runs `Update → Render(swapBuffers: false)` → `GL.Flush()` (paced modes only) → **`PaceBeforeSwapToVBlank` / `PaceToDeadlineBeforeSwap`** (`lead = min(3.5 ms, 42% period)` across `30–500 Hz` — skips wait immediately if a slow frame already passed the target!) → **`SwapBuffers()`**.
  - Measures **`rawDeltaSec`**, **`Smoothness %`**, **`Jitter`**, **`1% Low`**, and **`Ph:X.Xms`** (`SwapPhaseMs`) from **actual `SwapBuffers()` completion timestamps** instead of CPU loop starts.
  - Upgraded GPU sync queue to **`fenceRing[3]`** across **all** modes (including uncapped `TargetFpsMode == 3`) for full CPU/GPU/DWM triple-buffer overlap while strictly bounding pre-rendered frames `≤ 3`.
- **Win32 Raw Input mouse look (`Rendering/Core/RawMouseInput.cs`):** Dedicated message-only `HWND_MESSAGE` (`RIDEV_INPUTSINK`) accumulating raw `WM_INPUT` `lLastX`/`lLastY` hardware counts on the render thread — zero `GetCursorPos`/`SetCursorPos` race, zero pointer acceleration, smooth at `1000–8000 Hz`, with soft cursor re-centering (`> 40 px`), clean `Dispose()`, and automatic fallback.
- **Added 10-leg maximized full-map `--test-scope=watch-tour` (`SelfTestRunner.WatchTour.cs`):** Covers exact giant dam waterfall (`710, 132, -197`), `Tex=OFF/ON`, `Ter=OFF/ON`, `VSync ↔ Uncapped`, 10 s / 7 s full-map diagonal flyovers (`218,305` meshes / `131M` tris), dense-town close-ups with continuous mouse sweeps, and mid-flight `ViewMode` cycling (`Lit / Unlit / Normals / Wireframe / Overdraw`).
- **Measured on FULL `Vega_Terrain` (`2204×1268`, `218,305` meshes, `131M` tris):**
  - `07_Town_Close_VSync`: **`120.0 FPS | 1% 119.2 | Ph 4.9–5.0 ms (0.1 ms!) | SwpMx 0.1 ms | Stut 0 | DwmM 0 | Smooth 100%`**
  - `09_VM_Tex1_VSync` (`Lit→Normals→Unlit→Overdraw→Lit`): **`120.0 FPS | 1% 119.1 | Ph 4.9–5.1 ms (0.2 ms!) | SwpMx 0.1 ms | Stut 0 | DwmM 0 | Smooth 100%`**
  - `10_WF_Tex1_VSync` (dam waterfall): **`120.0 FPS | 1% 119.2 | Ph 4.9–5.0 ms (0.1 ms!) | SwpMx 0.1 ms | Stut 0 | DwmM 0 | Smooth 100%`**
  - Uncapped: `02_WF_Tex0_Ter0_Uncap` **`574.9 FPS`**, `06_Map_Tex1_Uncap_7s` **`229.0 FPS (SwpMx 0.2 ms)`**, `08_Town_Close_Uncap` **`241.4 FPS (SwpMx 0.1 ms)`**.
  - *Spikes flagged for follow-up:* `03_WF_Tex0_Ter1_VSync` (`631 ms`, `116/30/1` GC while live-initializing terrain/grass), `04_VM_Tex0_VSync` (`509 ms` cold `shMask=3` CSM pass), `05_Map_Tex1_VSync_10s` (`28.4 ms` Gen1 GC + `224` CSM rebuilds at `189 m/s`).

## [4.2.68] - 2026-12-28

### DWM Hardware `qpcVBlank` Phase-Lock (`119.9947 Hz`), Fixed Static Drag (`_soaTransposedMatrices`), Inspect & Move Characters/Sidekicks + Exact Axis-Aligned Selection Boxes
- **Eliminated periodic DWM phase-slip judder (`RenderingXContext.cs`, `GpuProfiler.cs`):**
  - *Root cause:* Measured via Win32 `DwmGetCompositionTimingInfo` (`Pack=1`, `cbSize=292`): the real monitor hardware VBlank ticks at **`119.994720 Hz` (`qpcRefreshPeriod = 83,337`)**, while the software CPU timer ticked at `120.000000 Hz` (`83,333`). With `VSync = Off` on an embedded Win32 OpenGL `WS_CHILD` window, `SwapBuffers()` drifted periodically through DWM's composition deadline, causing alternating smooth vs. double-framed/skipped judder even while CPU `Smoothness` stayed `97–100%`!
  - *Fix:* Polls `DwmGetCompositionTimingInfo` (~2 Hz) and phase-locks `PaceToHardwareVBlank` directly to the real fractional hardware `qpcVBlank` grid with a **`1.8 ms` safe lead** ahead of composition (`CreateWaitableTimerExW` + spin-wait). Tracks live `cFramesMissed + cFramesDropped` deltas (`DwmMiss` when `> 0`) and displays exact measured monitor Hz on the `Pace :` line of `STAT GPU [ADV]`.
- **Fixed static object dragging ("only outline moved, then snapped back") (`MeshRenderSystem.Hlod.cs`):**
  - *Root cause:* `TryDragSelectedObject` updated `comp.Transform`, `entry.TransposedWorld`, and bounds, but **never updated `_soaTransposedMatrices[idx]`**, which Rust `NativeCuller.BuildRenderBatches` copies directly into the GPU SSBO for color, Z-prepass, and CSM shadows!
  - *Fix:* Extracted shared `RefreshEntryTransformCaches(idx)` (reusing `GetWorldAabb(entry.Component)` as single source of truth for proper UE Z-up → GL Y-up conversion) and updated `_soaTransposedMatrices[idx]` in-place so the real static mesh, Z-prepass, CSM shadow, planar reflection, and outline all move 1:1 in real time and stay permanently where dropped.
- **Enabled inspecting, selecting, outlining & dragging Characters & Sidekicks (`MeshRenderSystem.{Hlod,InspectAndDebug,cs}.cs`, `LocalDebugServer.cs`):**
  - Removed the `e.StaticRenderer is null` pick exclusion, tracked `_skeletalEntryIndices` so characters/sidekicks are always pickable even outside `_lastVisibleSnapshot`, prevented backdrop/wall GPU IDs behind a character from stealing clicks, rendered tight group 3D wireframe selection boxes (`GetWorldAabb` with swapped `Y/Z`), and added `ResolveDraggableGroupActor` so dragging **Ruby** (`LobbyCharacterRoot`) or **Bonesy** (`LobbyCompanionRoot`) moves & rotates the **entire** character/sidekick together (Body, Head, Hair, Hat, Backbling, Kicks, Eyes, Outfit).
  - Added live debug endpoints (`inspect-select`, `drag-selected`, `hide-selected`, `restore-hidden`, `clear-inspect`) and visually verified prop drag, hide/restore, Ruby group drag/box, and Bonesy group drag/box (`TestOutput/v4268_verify/`, `TestOutput/v4268_final/`).
- **Verified (`v4.2.68.0`):** `Vega_Terrain` `smooth-audit`: **`Load = 52,174 ms`**, all 6 locked `120 Hz` scenarios **`120.0 FPS | 1% Low 119.6–120.0 | P95 8.33 ms | Max 8.34–8.37 ms | Jitter 0.00–0.01 ms | EndSm 100% | MinSm 100% | Stut 0`**.

## [4.2.67] - 2026-12-27

### Hair/Outfit Gloss Calibration (`Redway Ruby`), `Character Glossiness` Toggle, Virtualized Lobby Pickers, UI Polish, Helmet Bone Fix, Inspector Hide/Drag & Win11 `120.00 Hz` High-Res Pacing
- **Ruby Hair Gloss, Redway Ruby `SilkThinFilm` Fix & `Character Glossiness` Toggle (`Material.CharacterTextures.cs`, `Material.InstanceParser.cs`, `common_shading_models.glsl`, `shader.frag`, `shader_mdi_opaque.frag`, `RenderSettings.cs`, `MeshRenderer.cs`, `ModelPreviewWindow.axaml`, `LocalDebugServer.cs`):**
  - Root cause on **Redway Ruby (`Character_QuarterClaspJoin`)**: `TryApplyCharacterThinFilmAndSilk` ran `Math.Min(ClearCoatRoughness, 0.34f)` while default was `0.08f`, baking mirror car-paint lacquer across entire `SilkThinFilm` bodies (and onto hats/hair!). Now skips `ShadingModelHair`/`HairParent`, suppresses ClearCoat on matte cloth (`ClothShaderIntensity >= 0.85 && ClothRoughness >= 0.65`), and caps non-matte satin (`ClearCoatWeight <= 0.14`, `Roughness >= 0.44`).
  - Parses real `Hair_Specular_MAX` to scale `ClearCoatWeight` (`hairAniso`, e.g. `Redway Ruby 0.25 -> 0.50x`, `Madison 0.50 -> 1.00x`).
  - Lifted only classic `M_FN_Character_Hair_MASTER` hair (`effAniso == 0`, e.g. Ruby): `primaryGain 0.015->0.040`, `secondaryGain 0.022->0.042`, `hairEnvScale 0.050->0.082`, `hairSpecMul 0.030->0.050` (Madison unchanged).
  - Added **`EnableCharacterGloss`** toggle (`Material & Skin Shading`, default `true`, also exposed via `--live-debug` `enablecharactergloss`) to disable hair/satin/non-eye outfit gloss & reduce outfit env reflection while leaving world metals, water, and reflective lobby pads untouched.
- **Lobby UI Shadow Clip, Vibrant Blue Bottom Buttons, Virtualized Pickers & `Contrail` Guard (`LobbyTheme.axaml`, `LobbyBottomBar.axaml`, `LobbyCosmeticPicker.{axaml,cs}`, `LobbyUiOverlay.axaml`, `ModelPreviewWindowModel.Lobby{Loadouts,Ui}.cs`):**
  - Eliminated global **`FPCardShadow`** leaking onto top Lobby nav buttons & `ScrollBar[Orientation=Vertical]:pointerover` 200 px shift; upgraded bottom pills from washed-out `#BA8CBDF2` to crisp Fortnite blue **`#F00B6EF3`** (hover `#FF268EFF`, pressed `#E60854C4`, white text, flipped `B` keycap) and added red `fnPillDanger` for `STOP EMOTE`.
  - Removed the `.Take(60)` picker cap and replaced `ScrollViewer+ItemsControl+WrapPanel` with **`ListBox + VirtualizingWrapPanel(ItemWidth="110", ItemHeight="118", ItemRealized="OnItemRealized")`** + deduplicated lazy icon loading (`OUTFITS (2 995)`, `EMOTES (2 004)` scrolling smoothly with accurate proportional scrollbar thumb). Forced `ActiveLobbyTab = "LOCKER"` inside `OpenLockerPicker`.
  - Fixed scrim corner radii, text ellipsis, and disabled the unimplemented `Contrail` tile (`Contrail (coming soon)`) instead of misrouting it to `"Outfit"`.
- **Broken Helmet / Headgear Bone Orientation Fix (`SkeletalPoseEvaluator.cs`, `ModelPreviewWindowModel.{cs,WorldStreaming.cs,CharacterAndAnimation.cs}`):**
  - Root cause: `Hat` socket (`Rot(P=-90, Y=-90, R=90)`) exists on **`Head`**, NOT **`Body`** (`_primarySkeletalActor` since `v4.2.63`), causing 1-bone helmets to fall back to the raw `head` bone (~105° sideways).
  - Tracked `PrimaryHeadActor`, searched real named sockets across `(Head, Body)` before raw bones (`Hat`/headgear searches `Head` first; `Backpack_BR`/`cape` search `Body` first), and skipped duplicate `GroundOffsetSource` on `PendingAttachments`. Verified upright on **Cuddle Team Leader** (`104.7° -> 11.1°`), **Black Knight**, and **Dark Voyager**.
- **Inspector Hide / Restore / Drag Mode & Lobby Props Clickable (`MeshRenderSystem.{Hlod,cs,InspectAndDebug,PlanarReflection}.cs`, `RenderingXContext.cs`, `ModelPreviewWindow.{axaml,axaml.cs}`):**
  - Component-keyed `Hide` (sets `FlagShadowProxy | FlagSkipShadow` + `SceneVersion++` to hide mesh, CSM shadows, reflections & ray hits) + `Restore (N)`, `TryDragSelectedObject` (suspending skin drag while moving selected static prop), and `clickThrough` pass-through so Lobby props are clickable while skins/sidekicks remain unclickable. *(Compile-verified; interactive mouse flow not yet scripted in `LocalDebugServer`.)*
- **ViewMode DepthMask Leak, Untextured Flight Optimization, Truthful Rolling `Smoothness %` & Windows 11 High-Res Pacing Timer (`RenderingXContext.cs`, `GpuProfiler.cs`, `SceneFramebuffer.cs`, `MeshRenderSystem.{Mdi,Water,cs}.cs`, `shader_mdi_opaque.frag`):**
  - Unconditionally restored `GL.DepthMask(true); GL.DepthFunc(DepthFunction.Less);` after `ExecuteColorBatchesMdi` and before `DepthBufferBit` clear; kept static water batched when `!UseTextures`, pre-baked `_translucentEntries`, skipped `WaterRenderer.Update` when `!ShowWater` and `CopyOpaqueToSsrTextures()` when `!UseTextures`, added fast early-outs in `shader_mdi_opaque.frag`, and skipped bindless registration when `!UseTextures && GpuMaterialIndex < 0`.
  - Replaced deceptive fast-decaying EMA `SmoothnessPct` with a **truthful 3-second rolling ring buffer (`512` samples)** reporting `P50/P95/P99`, `Miss%`, minor/major stutters, target-Hz deficit, and `Smooth:Y%(min Z%)` (floors uncapped `p99Excess` denom at `4.0 ms` so sub-ms noise at `750 FPS` stays high while genuine hitches drop sharply).
  - **Major Windows 11 pacing fix:** On Windows 11 Build 26300, `timeBeginPeriod(1) + Thread.Sleep` degraded to `15.625 ms` ticks when unfocused/automated, dropping all 6 locked `120 Hz` `smooth-audit` runs to **`86.7–91.2 FPS | 1% Low 60.1 | Max 16.65 ms | Sm 0% | Stut 32`**. Replaced with **`CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)`** (+ clean `CloseHandle` & `Thread.Sleep` fallback): **`120.0 FPS | 1% Low 119.8–120.0 | P95 8.33 ms | Max 8.33–8.36 ms | Jitter 0.00 ms | EndSm 100% | MinSm 100% | Stut 0`!**
  - **`perf-bench` (`Vega_Terrain`):** `OVERALL_VERDICT: PASS` (`farm_wheat_close 436.1 FPS / DC 104`, `waterfall_l0_water 729.5 FPS / GPU 1.28 ms`, `high_overview_hlod 647.2 FPS / Tris -16.8%`). Lobby `ViewMode` cycle (`Lit -> Normals -> Unlit -> Lit`): **`120.0 / 120.1 / 120.0 / 120.0 FPS` (`GPU 1.29 ms`, `Miss 0.0%`, `Smooth 100%`)**.

## [4.2.66] - 2026-12-27

### Data-Driven Hair/Cap Shading (`M_HairParent_2023*` vs `M_FN_Character_Hair_MASTER`) & ~1.0% Environment Reflection
- **Fixed modern `M_HairParent_2023*` hair (e.g. Madison Beer, Evie) (`Material.InstanceParser.cs`, `common_shading_models.glsl`, `shader.frag`, `shader_mdi_opaque.frag`):**
  - Root cause 1: `M_HairParent_2023*` encodes `Roughness Min = 0.8..0.9` / `Roughness Max = 1.0..1.3` as Marschner strand multipliers, NOT opaque GGX clamps; clamping them to `[0.90..1.00]` forced `strandMask = 0.0` and completely killed `evaluateHairAnisotropic`.
  - Root cause 2: `SRM.b` (`~0.50` on `MI_MistTycoonLife_FaceAcc`) flowed into dielectric `metallic`, killing **50% of hair diffuse energy** (`(1 - metallic)`).
  - Parsed real cooked `Hair_Anisotropy_Max` (fallback `Hair_Anisotropy_Min`) and `Hair_Metallic` directly into the unused Hair `ClearCoatWeight`/`ClearCoatRoughness` GPU slots (`uPbrOverrides.z/w` & `emissivePad.y` bits `8..23`, zero struct growth!), skipped Marschner roughness clamping on `M_HairParent_2023*`, removed dielectric `(1 - metallic)` diffuse suppression on hair strands, removed artificial sRGB hair lift (tuned dark-hair base to `0.82×` sRGB), and balanced anisotropic highlights (`primaryGain 0.015 → 0.092`, `secondaryGain 0.022 → 0.068`, `hairEnvScale 0.050 → 0.095`).
- **Separated caps/hats from hair inside classic `M_FN_Character_Hair_MASTER` atlases (`shader.frag`, `shader_mdi_opaque.frag`):**
  - Real `T_F_MED_StreetFashionRed_Hair_M` & `_S` pack the cap at `M.r ≈ 1.0, Spec = 0.54, Rough = 0.83` and hair at `M.r ≈ 0.0, Spec = 0.35, Rough = 0.71`.
  - Classic hair (`hairAniso <= 0.01`) now isolates `capInHairMask = smoothstep(0.60, 0.88, M.r) * smoothstep(0.68, 0.80, roughness)`: **Ruby's hair** drops to soft low specular (`spec_key 0.030×`, `envSpecScale 0.050`, `primaryGain 0.015`), while **Ruby's red cap** receives subtle directional cotton-twill fabric specular (`spec_key 1.45×`, `capSpec2 0.34`, `envSpecScale 0.30`, `Lo_rim 0.52`) and zero Kajiya-Kay strands.
- **Tuned overall environment reflection (`~1.1% → ~1.0%`):** Lowered non-hair `envSpecScale` by ~10% in both `shader.frag` (`0.46/1.15 → 0.41/1.04` lobby, `0.40/0.88 → 0.36/0.79` world) and `shader_mdi_opaque.frag` (`0.46/1.24 → 0.41/1.12` lobby, `0.40/0.90 → 0.36/0.81` world).
- **Live Verification (`v4.2.66`, `4.2.66.0`):** Hot-reload tested & visually verified on `Satin Angel Madison` (deep rich espresso-black hair with restrained silky crown shine), `Make You Mine Madison`, `Ruby` (soft matte hair + textured specular red cap), `Evie` (balanced sleek blue-black hair), and `Agent Jonesy` (matte blonde).

## [4.2.65] - 2026-12-27

### Balanced PBR Glossiness & Specular Calibration + sRGB Dark-Hair Lift (Caps Protected)
- **Fixed overly flat outfits/props (`common_brdf.glsl`, `shader.frag`, `shader_mdi_opaque.frag`):**
  - Measured Ruby's real cooked `T_F_MED_StreetFashionRed_Body_S` (`R=Spec avg 0.48`, `G=Metal 0.00..0.57`, `B=Rough avg 0.68`). The old `envSpecScale = 0.30` × `(1.0 - r * 0.85)` × `fresnelSchlickRoughness` stack crushed non-metallic environment reflections to **`~0.6%`**, leaving outfits/armor/leather flat with no directional light highlights.
  - Balanced `sampleEnvIBL` softboxes/strip, lifted `envSpecScale` to `0.46` (lobby) / `0.40` (world) with `envRoughFade = 1.0 - roughness * 0.68`, added a subtle satin sheen strictly for smoother materials (`roughness < 0.68`, `0.08×` — keeping cotton natural without a wet/latex look), and gently refined `Lo_rim` (`pow(3.1)`, `0.74`). Leaves rocks, foliage, hair, and skin soft/natural.
  - Matched `uShadingModel == 4` eye `ClearCoat` in `shader_mdi_opaque.frag` (`clamp(0.22..0.34)`, `rough >= 0.14`) to `shader.frag`.
- **Fixed invisible dark-hair lift without washing out bright caps (`shader.frag`, `common_shading_models.glsl`):**
  - Previous `1.25×` lift ran in linear space (`0.0038 × 1.25 = 0.0047`, invisible `+1.8%` sRGB!). First sRGB lift used Rec.709 `luma` (`0.2126` for pure red!), which mistakenly washed out Ruby's red cap.
  - Switched to `max(r, g, b)` + saturation (`< 0.45..0.78`) + cap roughness (`1.0 - smoothstep(0.70, 0.82, roughness)`) gating so **only genuinely dark, low-saturation hair strands** lift in sRGB space (`1.48× + (0.045, 0.034, 0.028)`), keeping **Ruby's red cap**, colored hair, and hats 100% untouched. Raised hair Kajiya-Kay strands slightly (`0.020/0.032 -> 0.048/0.062`) and `envSpecScale` (`0.075 -> 0.11`).
- **Live Verification (`v4.2.65`, `4.2.65.0`, `EXIT=0`):** Verified side-by-side on `Ruby` (deep crimson cap restored + balanced natural sheen), `Madison Beer` (dark espresso hair strands + pearl-pink satin corset), and `GM08` (crisp black leather & chrome highlights, zero plastic blowout).

## [4.2.64] - 2026-12-27

### `v43.12` Full-Res `StreamOnDemand` Fix (`64×32 → 2048×1024`), Live Debug Server, Decoupled `STAT GPU`, 3D `Kicks`, `None` Option, Universal Skin Fixes & Scrollbars
- **Fixed `v43.12` (`43.20 bak`) low-res mipmaps (`InstallationProfile.cs`, `CUE4ParseService.cs`, `HybridFileProvider.cs`):**
  - Root cause: `InstallationProfile.TextureStreamingEnabled` returned `false` for `EFortniteVersion.Custom`, skipping all 26+ local `StreamOnDemand` `.uondemandtoc` archives (including `pakchunk100ondemand-WindowsClient.uondemandtoc`), even though Epic's Fastly CDN still serves `v43.11` `.utoc` and `.iopart` chunks (`HTTP 200 OK`, no auth required).
  - Enabled `TextureStreamingEnabled` for `Custom`, stopped passing expired `EpicAuth` tokens on `Custom` profiles, and added safe sequential loading + progress + summary logging in `HybridFileProvider.RegisterFiles`.
  - **Measured on `v43.12` (read-only on `43.20 bak`):** `loaded=28 failed=0 skippedDuplicate=17`, `providerFiles: 2,458,872 -> 2,974,298 (+515,426)`, `mountedVfs: 144 -> 169`; **`T_F_MED_Angel_Head_StreetFashionRed_D`: `64×32 -> 2048×1024`**, **`T_SitPlant_Body_D`: `64×64 -> 2048×2048`**, visually verified on `BP_Season4300Lobby` (`v4312_lobby4300_fixed.jpg`, `v4312_ruby_eyes.jpg`, `v4312_bonesy.jpg`).
- **Live Edit Debug Server (`Services/LocalDebugServer.cs`, `Scripts/live-debug.ps1`):** Loopback-only `http://127.0.0.1:47890/` (`--live-debug`) supporting live screenshots (`gl`/`composite`/crop), log tailing, VFS/texture/MIC/UV inspection (incl. `eyeFrontUv` probe on `EyesTeeth`), catalog search, camera focus presets, cosmetic swapping, shader hot-reload, and clean shutdown.
- **Decoupled `STAT GPU` (`StatGpuOverlayWindow.cs`, `LobbyUiOverlayWindow.cs`, `ModelPreviewWindow.axaml.cs`, `SelfTestRunner.AssetRender.cs`):** Moved `STAT GPU` to its own permanent click-through HWND completely independent of `ShowLobbyUi`. Fixed `RenderOverlayPngBytesAsync` rendering Lobby UI and `STAT GPU` separately via SkiaSharp (deduplicated `SaveLobbyUiCompositeAsync` to call it). Verified `UI=OFF STAT=ON`, `120.0 FPS / 1.22 ms`.
- **Lobby UX & Defaults:** Default `LightIntensity = 1.2f`; `EMOTE ↔ STOP EMOTE` button; `None (X)` pinned first in all pickers except Outfits & Edit Styles; always-visible draggable rounded scrollbars across all Lobby `ScrollViewer` menus (`LobbyTheme.axaml`); generalized non-4410 lobby camera framing (`BP_Season4300Lobby` & `BP_Season4400Lobby` framed cleanly on stage).
- **3D `Kicks` Equipping (`ModelPreviewWindowModel.LobbyLoadouts.cs`):** Equips real `EExportType.Kicks` skeletal shoe meshes under `_primarySkeletalActor`, phase-locked to the body pose with shared `GroundOffsetSource` and `LockHorizontalRootMotion`.
- **Dynamic Bones, Eye Gaze & Sidekick Eyes (`DynamicBoneSolver.cs`, `SkeletalPoseEvaluator.cs`, `Material.CompanionTextures.cs`):** Preserved lively Sidekick ears (`Bonesy`), tightened hair/cloth damping & stiffness, eliminated redundant internal/external double-colliders, applied `-4.5°` humanoid downward eye gaze bias in both animated & idle (`EvaluateIdleFacial`) paths, and set Sidekick eyes to `0.64×` brightness / `0.70×` reflectivity.
- **Universal Character Material Fixes (`Material.Mappings.cs`, `Material.InstanceParser.cs`, `Material.CharacterTextures.cs`, `Shaders/shader.frag`) — backed by 20-random-skin audit (`TestOutput/skin_audit_20/`):**
  - Blocked `UV2Composite_AlphaTexture`/overlay masks from being bound as `OpacityMask` on opaque bodies (fixes Swiss-cheese bodies like `Character_MistTycoonLife` / `Dylan`).
  - Blocked `*_TA_Mask` / `*_FX` from unconditional `Emissive` binding (fixes neon green jacket on `GM08`).
  - Added `M_Eyes_Parent_2023` dual eyeball/lash slot (`vc.g > 0.5`), `M_Char2026_EyesTeeth` compositor (`irisOuter = 0.22`, softer eye `ClearCoat` `0.22..0.34 / >=0.14`), `M_Char2026_Eyeshell` film hide, `M_Char2026_Eyelashes` mask, `M_Anime_*` `DFL_Map` ink-line compositor, and `MF_CharacterParent_2023` pearl-pink satin `Thin-Film` + `SilkEdgeTint` (removed `ReactiveColor -> Emissive` override that wrongly lit `T_MistTycoonLife_Body_FX.G` bare thighs neon pink).
  - Applied `1.25×` dark-hair diffuse lift (`uShadingModel == 2`) and subtle `1.08×` face/skin lift (`isSkinFactor`).
- **Known minor items left for next pass:** `Madison Beer` `UV2` hot-pink embroidered butterfly glow & optional boot flame VFX; `Post Malone` (`M_Char2026_EyesTeeth`) iris tucked slightly high; `Beavis` (`M_Anime_SulfurDean_Head`) procedural pupils still not appearing on visible white eye layer; optional `shoeMorphScale`/`shoeMorphA` morph target on outfits wearing Kicks.

## [4.2.63] - 2026-12-27

### Backbling/Cape/Pickaxe Socket & Body Fix + Official UE5 `OrientAndScale` Emote Retargeting (`-91.7%` Planted Foot Slide!)
- **Fixed `_primarySkeletalActor` locking onto `Head` instead of `Body` (`ModelPreviewWindowModel.WorldStreaming.cs`, `ModelPreviewWindowModel.CharacterAndAnimation.cs`):** Head meshes appear before Body in `BaseCharacterParts` and lack `Backpack_BR`, `cape`, `attach_backpack`, `attach_cape`, `weapon_r`, and `foot_l`/`foot_r`, so equipped backblings/capes fell back to `spine_05` inside the torso rotated 90° sideways. `EFortCustomPartType.Body` now always wins for `_primarySkeletalActor` and `primarySkeletalObject`.
- **Added real `CustomCharacterBackpackData` & `AttachmentOverrideData` parsing (`ExportContext.Fortnite.cs`, `ExportMeta.cs`, `ExportObject.cs`):** Reads `AttachSocketName` (`Backpack_BR`, `cape`, etc.), `bAttachToSocket`, `BodyTypesPermitted`, and `CustomAccessoryAttachmentData` relative scales (`MaleSource`: `FemaleRelativeScale = 0.9×`).
- **Unified socket attachment helper & leak cleanup (`ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.LobbyLoadouts.cs`):** Added shared `TryResolveAttachmentTransform(...)` across `WorldStreaming`, `CharacterAndAnimation`, and `LobbyLoadouts`, guarded zero socket scales in `SkeletalPoseEvaluator.AppendSockets`, wired body colliders to attached capes/backblings, stopped adding attachments to `_companionSkeletalActors` (`isAttachment: true`), and extracted shared `RemoveDescendantSkeletalRefs(...)` to stop leaking grandchild skeletal actors across outfit swaps.
- **Switched animation retargeting to CUE4Parse's official `CAnimSequence.RetargetTracks` + horizontal root lock (`SkeletalPoseEvaluator.cs`, `SkeletalPoseEvaluator.Montage.cs`, `SkeletalMeshRenderer.cs`):** Real `Fortnite_M_Avg_Player_Skeleton` `BoneTree` uses `OrientAndScale` on `pelvis`, `thigh_l`, `calf_l`, `foot_l`, `spine_05`, and `attach_backpack` — which the old `RetargetTranslation()` dropped into `default => refPos` (freezing `pelvis` at `(0,0)` so legs skated sideways!). Running `RetargetTracks(_targetRefSkeleton)` once on clip load restores `RetargetBasePose` + all 5 UE5 retarget modes at zero per-frame cost, plus `LockHorizontalRootMotion = true` prevents traversal emotes from walking off the pedestal.
- **Added `--test-scope=char-rig-diag` (`SelfTestRunner.AssetRender.cs`, `SelfTestRunner.ScopedDispatcher.cs`) and Live Verification (`4.2.63.0`):**
  - **60 FPS planted-foot slide:** `EID_PearlTaffyOpera` (`Maggots For Brains`): **`0.84 -> 0.07 cm/frame (-91.7%)`**, `241` planted frames (`pelvisXZ (0,0) -> (42.9,30.1) cm`); `EID_DanceMoves`: **`2.01 -> 0.37 cm/frame (-81.6%)`**, `120` planted frames (`max 5.54 -> 2.82 cm`); `EID_BoogieDown`: `60` planted frames restored (`0.50 cm/f`).
  - **Visual backbling proof on Ruby (`BP_Season4410Lobby`, back + side + mid-emote):** `BID_004_BlackKnight` (Black Shield), `Backpack_PineTrimPack` (200 IQ), `Backpack_SnailAisle` (2099 Cape on `cape`/`attach_cape`), and `BID_451_HolidayDeck` (2020 Kickflip) all sit flush and upright on her real back sockets.
  - **`BP_Season4410Lobby` (Ruby + Bonesy):** `LOBBY_EXIT=0`, **`UI_OFF = 120.1 FPS | UI_ON = 120.0 FPS | GpuMs = 1.26 ms`**, Bonesy blinking cleanly (`71` poses, `blinks=True`, `19` dynamic bones).

## [4.2.62] - 2026-12-27

### `water_static_mdi` SSBO `Matrix4.Transpose` Fix (Removes Stretched Blue Sky Fan & Unlocks `-47` DCs / `-43%` Water GPU ms)
- **Fixed stretched blue triangle fan across the sky (`MeshRenderSystem.Water.cs`):** Raw `GL.BufferSubData` upload of `StaticWaterInstanceData.Model` into SSBO `binding = 5` bypassed `SetMatrix4(transpose: true)`. Added `Matrix4.Transpose(smr.Component.WorldMatrix)` matching `MeshRenderSystem.cs:832` & `InstanceBuffer` (`binding = 1`), restoring exact world placement for all 42+ static water meshes (pools, rivers, waterfalls, frozen lakes).
- **Live Verification (`v4.2.62`, `4.2.62.0`, `EXIT=0`):**
  - `full-audit` (`Vega_Terrain`, `2202×1274`, `218,305` meshes, `RAM=5,609 MB`, `full_user_spot_lit.jpg` spotless): **`U_TexON_Uncap_Still` `DC 267 -> 220 (-47)`, `Wat 0.35 -> 0.20 ms (-42.9%)`, `168.5 -> 179.5 FPS (+11.0 FPS)`**; **`U_TexON_Uncap_Fly` `DC 156 -> 115 (-41)`, `Wat 0.72 -> 0.56 ms (-22.2%)`, `182.1 -> 193.2 FPS (+11.1 FPS)`**; `U_TexON_NoInland` (`216` DC) vs `Still` (`220` DC) shows all `42` static water meshes + lakes/rivers/pools now render in **`4` draw calls** (`-92.2%` vs `51`!). `U_TexON_NoWater` `Wat = 0.00 ms`. `U_TexON_P120_Fly` **`120.0 FPS / 1% 110.9 / Max 9.04 ms / EndSm 99% / Stut 0`**.
  - `perf-bench` (`1042×694`, **`OVERALL_VERDICT: PASS`**): **`PeakRAM=6,450 MB (+2.9%)`**, **`VRAM=4,059 MB (-186 MB)`**, `GC/s=0/0/0`, `Fence=0.00 ms`, **`farm_wheat_close=449.1 FPS (DC 104, -41.2% vs base, W:13->7, Wat 0.04 ms)`**, **`dense_town_fence=642.5 (DC 57, W:12->7)`**, **`waterfall_l0_water=746.0 FPS (NEW RECORD, 1% 432.2, P95 1.93 ms -16.5%, GPU 1.32 ms, Wat 0.16 ms -30.4%, W:8->6)`**, **`high_overview_hlod=668.3 (P95 2.20 ms, Wat 0.09 ms)`**, **`sky_only=2,017.6 (Wat 0.00 ms)`**, **`camera_turn_sweep=565.1 (DC 98, P95 2.67 ms, ShadowRebuilds=0)`**.

## [4.2.61] - 2026-12-27

### Dedicated `water_static_mdi` Batching & Shared `common_static_water.glsl` (`42 -> 1` Static Water Draw Call)
- **Extracted shared `Shaders/common_static_water.glsl` (removed `261` duplicated lines from `shader.frag`):** Single Source of Truth for static UE5 `SingleLayerWater` pools, rivers, fountains, and waterfalls (`waterHash21`, `waterLinearDepth`, `computeDepthFade`, `traceStaticWaterSSR`, `evaluateStaticWaterSurface`).
- **Added `Shaders/water_static_mdi.{vert,frag}` + `RenderVisibleWaterStaticBatched` (`MeshRenderSystem.Water.cs`, `MeshRenderSystem.cs`):** Batches all `StaticMeshMegaBuffer`-resident `IsWaterSurface` meshes into **1 single `GL.MultiDrawElementsIndirect` call** using dedicated SSBO `binding = 5` (`StaticWaterInstanceData`), with automatic per-mesh fallback for non-`Lit`/unbatched/mixed-material meshes and clean buffer disposal via `DestroyWaterStaticMdiResources()`. *(Initial `v4.2.61` missed `Matrix4.Transpose` on the SSBO upload — fixed in `v4.2.62`.)*
- **Aura AnimBP & `CompiledSection` checks (`v4261_diag.txt`):** Verified `F_MED_TreasureHunterFash_FaceAcc_AnimBp` drives only braid physics (`dyn_ponytail_r_04` / `corrective_bone_l/r`), not forehead bangs; `CompiledSection` (`106K` tris, `r=1,351.6 m`) remains in `sky_only` because its real world AABB intersects the top of the frustum.

## [4.2.60] - 2026-12-27

### Pure `EGpuPass.Water` Timing, Accurate `Bodies:` & `RigCols:` Telemetry, `landscape.frag` Hole-Closer Gate, `Rebuild Terrain & Grass` Button, All-Time Low `PeakRAM`, `v43.12` Lobby & Aura Diagnosis
- **Separated `EGpuPass.Water` from `SkyDome` & `SsrBlit` (`MeshRenderSystem.cs`):** Moved `_gridRenderer?.Render(camera)` and `CopyOpaqueToSsrTextures()` (`EGpuPass.SsrBlit`) **before** `stWat` / `GpuProfiler.MarkPassStart(EGpuPass.Water)`, eliminating nested timer overlap so `NoWater` reports a true **`Wat = 0.00 ms`** (`Tex=OFF` & `Tex=ON`, `sky_only` too!).
- **Fixed `Bodies:` & `RigCols:` telemetry (`MeshRenderSystem.cs`, `ModelPreviewWindowModel.Terrain.cs`, `DynamicBoneSolver.cs`, `SkeletalPoseEvaluator.cs`):** Counted `Scene.GrassInteractionStats.WaterBodiesCount` directly from `_waterEntries` inside `EnsureSortedRenderList()` (`Bodies:0 -> 47` on `Vega_Terrain`, covering both `WorldStreaming` & `LoadMapTerrain`). Added zero-alloc `BodyColliderCount` so `RigCols:` reports live body colliders in `STAT GPU [ADV]` even outside `Collisions` mode (`_entries.Length <= 512`).
- **`landscape.frag` 16-tap hole-closer zero-loss gate (`Shaders/landscape.frag`):** Added `&& c2.x < 0.96` to the farm fence-post hole-closing branch (100% mathematically bit-identical on solid farm beds, skips 16 `uTileWeightArray` fetches across ~90% of farm field interiors).
- **`Rebuild Terrain & Grass` button (`ModelPreviewWindow.axaml`, `ModelPreviewWindowModel.Terrain.cs`):** Added a button directly beneath `Grass Floor/Structure Exclusion` bound to `RebuildTerrainGrassCommand` so exclusion toggle changes apply immediately.
- **Kept `LoadDeferredWorldMaterialsAsync` GC non-blocking + restored `WorldStreaming` load trim (`ModelPreviewWindowModel.WorldStreaming.cs`):** Line `596` stays `TrimWorkingSetBackground()` while line `896` (during loading screen before `LoadMapTerrain`) keeps `TrimWorkingSet()`, cutting **`PeakRAM` from `7,149 -> 6,192 MB` (`-957 MB`, new all-time low, `-1.2%` vs `v4.2.31` baseline!)**.
- **Aura (`CID_397_Athena_Commando_F_TreasureHunterFashion`) root-cause inspection (`dump-props`):** Verified `F_MED_ASN_Sarah_Head_01` has `Hair_Cap`, `Hair_Hat`, `Hair_Helmet`, `Hair_Hood`, `Hair_Mask`, while `CP_F_MED_TreasureHunterFashion` sets `HatType = Hat` (`Hair_Hat=1.0`). Remaining forehead bangs clipping over the backwards cap strap are present even in `Unlit` (geometry/AnimBP/SkinWeightProfile — NOT lighting). No character-specific hack applied.
- **Live Verification (`v4.2.60`, `EXIT=0`, `4.2.60.0`):**
  - `full-audit` (`Vega_Terrain`, `2202×1274`, `218,305` meshes): **`NoWater Wat = 0.00 ms`**, `U_TexOFF_Uncap_Still` `183.6 FPS`, `NoWater` `195.1`, `NoTer` `204.5`, `U_TexON_Dwm_Fly` **`120.0 FPS / 1% 111.4 / Max 9.00 ms / EndSm 99% / Stut 0`**, `U_TexOFF_P120_Fly` **`120.0 / 1% 112.3 / EndSm 99% / Stut 0`**.
  - `perf-bench` (`1042×694`, **`OVERALL_VERDICT: PASS`**): **`PeakRAM=6,192 MB`** (`-288 MB` vs `v4.2.59`), **`Bodies:47`**, `GC/s=0/0/0`, `Fence=0.00 ms`, `farm_wheat_close=431.5 (GPU 2.13 ms, Ter 0.31 ms, Wat 0.05 ms)`, `dense_town_fence=642.1 (GPU 1.45 ms)`, `waterfall_l0_water=718.0 (P95 2.04 ms -11.7%, Wat 0.23 ms)`, `high_overview_hlod=662.3 (RenTris 1.15M, GPU 1.45 ms)`, `sky_only=2,011.8 (Wat 0.00 ms)`, `camera_turn_sweep=571.0 (ShadowRebuilds=0)`.
  - **`BP_Season4300Lobby` (`v43.12` `43.20 bak`, read-only):** `LOBBY43_EXIT=0` (`27` meshes, `21` `M_BackPlate_Floor` slots rebound to `T_Hera_Sand_A_*_s4300`, `4` reflective pads, clean dunes & sky).
  - **`BP_Season4410Lobby` (`v44.10`, Ruby + Bonesy):** `LOBBY44_EXIT=0` (spotless matte hair/cap, fur, eyes, planar reflections).

## [4.2.59] - 2026-12-27

### Separate Ocean & Inland Water Toggles, Duplicate Water Elimination, 2-Frame Fence Ring + Drift-Free Pacing, `water.frag` LOD1/SSR Tightening & `FlagStructural` Fix
- **Separate Ocean vs. Inland Water toggles (`RenderSettings.cs`, `ModelPreviewWindow.axaml`, `ModelPreviewWindowModel*.cs`, `MeshRenderSystem.cs`):** Added `ShowOceanWater` (`Ocean (Sea)`) and `ShowInlandWaterBodies` (`Lakes, Rivers & Pools`) indented under the master `Ocean & Water Bodies` toggle (`ShowWater`), allowing independent toggling of sea/horizon rings vs. lakes, rivers, pools, and static water meshes (`_waterStaticEntries`).
- **Eliminated duplicate `WaterBody` spawning (`ModelPreviewWindowModel.cs`, `WorldStreaming.cs`, `Terrain.cs`):** Added `_streamedWaterBodyNames` (cleared on `ClearSceneAndReleaseMemory`), skipped `Ocean` in `WorldStreaming.cs` so `LoadMapTerrain()` always owns `WaterBodyOcean` with calibrated `baseOceanY`, and keyed `MakeWaterKey` strictly by `wObj.Name` in `Terrain.cs`. Full-map `Vega_Terrain` inland bodies dropped **`129 -> 83`** (`Slurp 24 -> 14`, **zero** duplicate lake/river/pool names — only the 4 distinct `OceanHorizonRing` quads share a display name); `perf-bench` `farm_wheat_close` dropped **`wb=65 -> wb=34` (`-47.7%`)**.
- **2-frame async fence ring + drift-free `Mode 0` pacer (`RenderingXContext.cs`):** Replaced the 1-frame `prevFrameFence` (`4.8–5.2 ms` blocking stall) with a 2-frame `fenceRing[2]` (`Fence = 0.00 ms` across all profiled runs). Replaced Windows `Mode 0` `DwmFlush()` (caused `34–52%` Smoothness / `1% Low 48–59 FPS` drops) with `PaceToDeadline(DetectedMonitorHz)`, locking full-map `2202×1274` flying/still smoothness to **`120.0 FPS / 98–100% / Stut=0`**. Removed unused `dwmEnabled` local.
- **`water.frag` LOD1 & SSR tightening (`Shaders/water.frag`, `MeshRenderSystem.cs`):** Gated the 2 extra rotated `uWaterNormalTex` taps and `evaluateUe5CloudsAndSky` behind `uWaterLodTier == 0` (range `620m -> 260m`), tightened SSR cutoff (`200m -> 155m`, `R.y > -0.05 && NdotV < 0.96`), local water LOD1 switch (`320m -> 210m`), and `anySsrEligibleWater` (`320m -> 200m`).
- **Fixed `FlagStructural` over-tagging & Cascade 1 `minRadius` (`MeshRenderSystem.cs`, `MeshRenderSystem.Mdi.cs`):** Raised `IsStructuralArchitecture` / blanket `normHlod == 0` `FlagStructural` threshold from `0.85 m -> 3.2 m` (preserving `NeverDistanceCull` & `IsMacroWallOrFortress`) and Cascade 1 (`560 m`) `minRadius` from `4.0 -> 5.5 m`. Dropped visible `Small(<3m)` props at the user spot **`9,415 -> 3,446` (`-63.4%`)** and visible entries **`21,292 -> 15,271` (`-28.3%`)**; `high_overview_hlod` `RenTris` dropped **`-8.3%` vs `v4.2.58` (`-16.8%` vs baseline)**.
- **Added full-map audit suite (`MeshRenderSystem.InspectAndDebug.cs`, `SelfTestRunner.FullAudit.cs`):** Added `DumpFullAuditBreakdown()` and `--test-scope=full-audit --map=Vega_Terrain` (`2202×1274`, all `1,906` cells / `218,305` meshes / `130.97M` tris). Verified `UseTextures=OFF` produces opaque dark blue slabs solely because transparent fog/cloud planes lose alpha textures (zero FPS benefit over `Tex=ON`).
- **Live Verification (`Vega_Terrain`, `v4.2.59`, `EXIT=0`):**
  - `full-audit` (`2202×1274`, `100.8 s`, `RAM=5,651 MB`, `218,305` meshes): `U_TexOFF_Dwm_Still` **`120.0 FPS / 1% 110.5 / Max 9.12 ms / EndSm 98% / Stut 0`**, `U_TexOFF_P120_Fly` **`120.0 / 1% 111.8 / EndSm 100% / Stut 0`**, `U_TexON_Dwm_Fly` **`120.0 / 1% 109.9 / Gpu 4.37 ms / EndSm 99% / Stut 0`**, `U_TexON_P120_Fly` **`120.0 / 1% 111.2 / EndSm 99% / Stut 0`**, `Lake_All_Uncap` **`213.9 FPS (Wat 0.08 ms)`** (`Lake_NoInland` `214.7`, `Lake_NoSSR` `218.8`). `U_TexON_Uncap_Still` `173.5 FPS (Wat 0.48 ms)` vs `NoInland` `178.7 (0.21 ms)` vs `NoWater` `181.4 (0.15 ms)` *(note: `_gridRenderer` sky dome is timed inside `EGpuPass.Water`)*. Visual proof `full_user_spot_lit.jpg` confirmed complete lakes/rivers/pools with zero missing water.
  - `perf-bench` (`1042×694`, **`OVERALL_VERDICT: PASS`**): **`PeakRAM=6,480 MB` (`-478 MB` vs `v4.2.58`, `WS=5,193 MB`)**, `Load=54,897 ms`, `VRAM=4,248/8,192 MB [NVX]`, `GC/s=0/0/0`, `Pause=0.0 ms/s`, `Fence=0.00 ms`, `farm_wheat_close=443.7 (DC 109, wb=34)`, `dense_town_fence=634.4 (GPU 1.47 ms)`, `waterfall_l0_water=690.4 (Wat 0.27 ms)`, `high_overview_hlod=656.8 (RenTris 1.15M, GPU 1.45 ms, Wat 0.11 ms)`, `sky_only=1,724.2`, `camera_turn_sweep=561.9 (ShadowRebuilds=0)`.

## [4.2.58] - 2026-12-27

### Smoothness & Stutter Overhaul: Instant `ShowTerrain` Toggle, Off-Thread Water/Occlusion Prep, Non-Blocking GC, Scratch-Buffer Sort Reuse & Zero-Alloc `GpuProfiler`
- **Instant zero-reload `ShowTerrain` toggle (`RenderSettings.cs`, `ModelPreviewWindowModel.cs`, `MeshRenderSystem.cs`):** Added `RenderSettings.ShowTerrain`. Toggling `Show 3D Terrain` OFF/ON no longer destroys `_terrainRoot` / `_rvtFoliageRoot` / `_treeLeafScatterRoot` or triggers a 5.6 s reload + `MarkDirty()` + `BakeRvtFromTerrain()` + blocking Gen2 GC freeze. Terrain tiles, generated grass, and ground scatter hide/show immediately while `ShowWater` stays independent. (`UnloadMapTerrain` / `ClearSceneAndReleaseMemory` still run on map switch / `Clear RAM`.)
- **Eliminated `1,060.87 ms` blocking Gen2 GC freeze (`ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.Terrain.cs`):** Added `TrimWorkingSetBackground()` (non-blocking `GC.Collect(MaxGeneration, Optimized, blocking: false)`) and replaced the blocking `TrimWorkingSet()` call at the end of `LoadMapTerrain()`.
- **Off-threaded heavy render-thread commands (`WaterRenderer.cs`, `ModelPreviewWindowModel.Terrain.cs`, `RenderingXContext.cs`):**
  - Extracted `WaterRenderer.PrepareFromWaterBodyActor` so cooked UE5 water mesh/spline extraction runs completely on `Task.Run` instead of stalling the render thread (`cmd=38–54 ms` / `Water: 52.8 ms`).
  - Split `BuildFoliageOcclusionGridSnapshot()` into a lightweight `<1 ms` `SnapshotFoliageOccluders()` + off-thread `BuildFoliageOcclusionGridFromSnapshot(...)` + off-thread tree/RVT scanning inside `RebuildRvtSurfaceFoliageAsync()` (`ObjExcl: 36.5 -> 21.2 ms` off-thread).
  - Fixed `ProcessCommands(enforceFrameBudget: true)` to break after `executed >= 1` (not `>= 2`) once the frame budget is exceeded.
- **Zero-LOH `EnsureSortedRenderList()` & Water Mega-Buffer Guard (`MeshRenderSystem.cs`):** Reused persistent scratch arrays/collections (`_sortKeysScratch`, `_sortCompScratch` cleared after sort, `_foliageGridCountsScratch`, `_l0TreePos2mScratch`, `_coloredImpostorPos2mScratch`, `_persistentStructuralAabbsScratch`), eliminating the `batch=5.40 ms` spike. Tracked `_prevWaterRefs` so unrelated `MarkDirty()` calls no longer destroy and re-upload the water mega-buffer.
- **Zero-Alloc `GpuProfiler` (`GpuProfiler.cs`):** Reused persistent `_overlaySb`, `_diagSb`, and `_atiMemScratch`, replaced `DiagnoseBottleneck` `List<string>` + `string.Join` and `FmtPass` string returns with direct `StringBuilder` writes (`prof=18.05 ms` Gen1 GC pause eliminated).
- **Accurate dt-Normalized Smoothness Scoring & Per-Frame `smooth-audit` (`RenderingXContext.cs`, `SelfTestRunner.SmoothAudit.cs`):** Fixed false `CamJump` (`2.0x–16.9x`) penalties caused by idle frames decaying `_emaCamStepM` between discrete motion bursts; added `PreUpdateCameraAction` for exact per-frame camera motion, `Live_Toggle_120Hz`, and `fxaa=` / `prof=` / `maxCmd=` / `dGc=` / `gcp=` probes. Removed unused `_shadowMaskLastFrame` field.
- **Live Verification (`Vega_Terrain`, `v4.2.58`, `EXIT=0`):**
  - `smooth-audit` (`27,231` meshes): **`T1_W1_G1_120Hz_Town`: `79.0 -> 120.0 FPS`, `1% Low 8.6 -> 113.8`, `Max 116.39 -> 8.81 ms`, `Stut 6 -> 0`, `EndSm 42% -> 99%`, `MinSm 0% -> 98%`, `dGC 0/0/0`.** All 6 locked `120 Hz` scenarios (`Fly`, `Town OFF/ON`, `Orbit`, `Water`, `Toggle_Live`): **`119.9–120.0 FPS`, `Stut=0`, `EndSm=98–99%`, `MinSm=96–98%`**. `cmd=0.00 ms`, `prof=0.00–0.03 ms`, `batch=0.05–0.13 ms`, `GC2 pauses=0`.
  - `perf-bench` (`1042×694`, `FailedTex=0`, `VRAM=3,963/8,192 MB [NVX]`, `GC/s=0/0/0`, `Pause=0.0 ms/s`): `Load=48,203 ms` (`-9.8 s`), `PeakRAM=6,958 MB` (`-826 MB` vs `v4.2.57`, `WS=5,230 MB`), `farm_wheat_close=461.0 FPS (1%Low 354.9, P95 2.59ms)`, `dense_town_fence=645.9`, `waterfall_l0_water=701.6 (1%Low 500.2)`, `high_overview_hlod=659.1`, `sky_only=2,057.1`, `camera_turn_sweep=578.0 (ShadowRebuilds=0)`.

## [4.2.57] - 2026-12-27

### Attached Emote Head Grounding Fix, Style Auto-Close, Fixed `2×8` `STAT GPU [ADV]`, Emote Wheel Click/Double-Click & Clean Picker, Collision Debug Mode & Grass/Water Interaction Profiler
- **Fixed floating head during crouching/leg-lift emotes (`SkeletalPoseEvaluator.cs`, `SkeletalMeshRenderer.cs`, `WorldStreaming.cs`, `CharacterAndAnimation.cs`):** Added `GroundOffsetSource` + `SyncGroundOffsetFromSource()` / `RefreshGroundOffsetFromSource()` so non-foot parts (`Head`, `Hair`, `Hat`, `FaceAcc`) inherit `Body`'s exact `LastGroundOffsetMeters` (even when `Head` updates before `Body` in `BaseCharacterParts`!). Verified live on Ruby playing `EID_PearlTaffyOpera` (*maggots for brains*).
- **Closed `STYLES` picker automatically on tab switches (`ModelPreviewWindowModel.LobbyUi.cs`):** `SetLockerCategory` and `SetLobbyTab` now close `IsStylePickerOpen` and transient modals (`STYLE_AUTOCLOSE_OK=True`).
- **Fixed flickering/jumping & permanently disappearing `STAT GPU` (`GpuProfiler.cs`, `LobbyUiOverlayWindow.cs`, `ModelPreviewWindow.axaml.cs`, `ModelPreviewWindowModel.cs`):**
  - Replaced variable-height pass lists with a **fixed `2×8` GPU pass grid** (inactive passes show `--`) + calm `~3 Hz` / `~4 Hz` refresh + always-present `Flags:` row so lines NEVER jump vertically and the entire panel fits comfortably inside `1042×694`.
  - Fixed `LobbyUiOverlayWindow` & `ModelPreviewWindow.axaml.cs` hiding `clickThrough` `STAT GPU` permanently on transient focus loss or when toggling Lobby UI off; guarded `GpuStatsOverlayText` against blank overwrites.
- **Emote Wheel UX & clean Emote Picker (`LobbyEmoteWheel.axaml`, `.axaml.cs`, `LobbyEmoteWheel.cs`, `LobbyLoadouts.cs`):** Clicking any empty slot OR double-clicking any filled slot opens the Emote Picker directly; filtered placeholder/punct-only junk names (`"!"`, `"Placeholder"`, `"TBD"`, etc.), sorted real emotes with icons FIRST, and moved `Lobby Pose` entries cleanly to the end (verified `ui_emote_picker.jpg`).
- **Collision Debug ViewMode (`ERenderViewMode.Collisions`, `DebugGizmoRenderer.cs`, `MeshRenderSystem*.cs`):** Visualizes cyan `DynamicBoneSolver` body collider spheres, nearest amber `FoliageOcclusionGrid` floor/structure OBB boxes (`<=260`), and the blue `waterY + 0.42 m` grass exclusion grid.
- **Grass Structure/Floor Exclusion Toggle & Interaction Profiler (`RenderSettings.cs`, `ModelPreviewWindow.axaml`, `ModelPreviewWindowModel.Terrain.cs`, `TerrainFoliageRenderer.cs`, `GroundScatterRenderer.cs`, `Scene.cs`):** Added **`Grass Floor/Structure Exclusion`** toggle directly under `Generated 3D Terrain Grass` (bypasses `FoliageOcclusionGrid` scan when OFF), plus live `TerrainInteractionStats` inside `STAT GPU [ADV]` (`ObjExcl`, `GrassGen`, `ScatterGen`, `WaterBuild`, and per-tuft Obj/Water drops).
- **Live GPU Verification (`v4.2.57`):**
  - `BP_Season4410Lobby`: **`UI_OFF=120.0 | UI_ON=120.0 FPS | GpuMs=1.48 ms | P99=9.09 ms | STYLE_AUTOCLOSE_OK=True | ClickThrough=True`**.
  - `Vega_Terrain` (`perf-bench`, `EXIT=0`, `FailedTex=0`): **`sky_only=2,168.2 FPS`** (confirmed `v4.2.54`'s `1,076.8` was transient), `farm_wheat_close=454.7 (1% Low 350.5, GPU 2.19ms)`, `dense_town_fence=655.2`, `waterfall_l0_water=691.3`, `high_overview_hlod=654.7`, `camera_turn_sweep=580.7 (ShadowRebuilds=0)`; **`ObjExcl: 36.5 ms (10,491/14,852 OBB, 82,029 cells)`**, `Grass: 1,026.5 ms thread-sum (Kept 1,102.6K, Drop Obj:4.4K Wat:82.5K)`, `Scatter: 1,079.0 ms thread-sum (Kept 715.2K, Drop Obj:12.4K Wat:0.6K)`, `Water: Build 52.8 ms (1 ocean + 46 bodies)`.

## [4.2.56] - 2026-12-27

### Matte Hair PBR Parity (`shader.frag`, `shader_mdi_opaque.frag`, `common_shading_models.glsl`), Universal Lobby `Hat` Morphs & `HeadSkinColor`, `IsDisabled` Section Filter & Close-Up Audit
- **Fixed glossy/plastic hair highlights across all `M_FN_Character_Hair_MASTER` characters (`uShadingModel == 2`):**
  - Attenuated `envSpecScale` (`0.30 -> 0.045`), `spec_key` (`0.25 -> 0.06`), `spec_fill` (`1.0 -> 0.08`), `dielectricF0` (`0.04 -> 0.020`), and `Lo_rim` `surfaceAtten` (`0.68 -> 0.16`) on hair in `shader.frag` and `shader_mdi_opaque.frag`.
  - Softened `evaluateHairAnisotropic` in `common_shading_models.glsl` (`primaryCol 0.065 -> 0.020`, `exp1 mix(72, 24, r)`, `secondaryCol 0.09 -> 0.032`).
  - Live-verified on full-resolution front & back close-ups of **Ruby** (`streetfashionred_head_closeup.jpg`, `streetfashionred_back_hair_closeup.jpg`) and **Aura** (`treasurehunterfashion_head_closeup.jpg`, `treasurehunterfashion_back_hair_closeup.jpg`).
- **Fixed missing `ActiveHatType` morph targets & `HeadSkinColor` in 3D Lobbies (`PopulateOutfitContext`):**
  - Extracted shared `PopulateOutfitContext(...)` in `ModelPreviewWindowModel.WorldStreaming.cs` and called it from `SpawnStagedExports` (`ModelPreviewWindowModel.CharacterAndAnimation.cs`) so lobby outfits now trigger real `Hair_Hat`/`Hair_cap`/`Hair_Helmet` morph targets and propagate `HeadSkinColor` to body materials. Verified removing the huge clipping hair dome/cap through Aura's backwards yellow cap!
- **Filtered disabled skeletal mesh sections (`SkeletalMeshRenderer.cs`):** Skipped `MeshSectionDto.IsDisabled` sections matching UE5 `FSkelMeshSection.bDisabled`.
- **UI polish (`LobbyUiOverlay.axaml`, `ModelPreviewWindowModel.LobbyUi.cs`):** Replaced repetitive `"Track: JAM TRACK"` with `"Track: None selected"` (`LockerJamTrackDisplay`).
- **Live GPU Verification (`v4.2.56`):** `BP_Season4410Lobby` Ruby **`UI_OFF=119.9 | UI_ON=120.0 FPS | GpuMs=1.29 ms`**, Aura **`UI_OFF=116.2 | UI_ON=120.0 FPS | GpuMs=1.27 ms`**, `EXIT=0`.

## [4.2.55] - 2026-12-27

### Hair/Cap Atlas Mask Root-Cause Fix (`M_FN_Character_Hair_MASTER`), Cap Kajiya-Kay Fade, UI Polish & Standalone Niagara Framing
- **Fixed bizarre hair & cap color shifts (`shader.frag`):** `M_FN_Character_Hair_MASTER` (`uShadingModel == 2`) packs non-AO masks in `M.r` (`0.00` on mid/top hair, `0.64` on tips, `0.95` on cotton caps). Stopped multiplying `albedo *= maskM.r`, skipped `cavOverlay(maskM.g)` and `skinTint(maskM.b)`, excluded `M.b` from `skinSssMask`, and applied only gentle curl/seam depth from `M.g`.
- **Removed vertical shiny hair-strand stripe on cotton caps (`common_shading_models.glsl`):** Faded `evaluateHairAnisotropic` via `strandMask = 1.0 - smoothstep(0.70, 0.82, r)` so high-roughness caps/beanies packed into `*_Hair` atlases (`r=0.84`) stay matte cotton, and neutralized the orange-brown offset in `secondaryCol`.
- **UI & Niagara framing polish:** Nudged `PASSES` notification dot (`LobbyTopNav.axaml`) clear of italic `S`, replaced unequipped `"WRAP"` / `"INSTRUMENT"` duplicates in `LockerRightTitle` with `"NONE SELECTED"`, lowered `Ribbon` `stretchAspect` (`3.2 -> 1.75`) and standalone VFX scale/spread (`ExportContext.Niagara.cs`), pulled standalone `vfxCam` back to `(0, 2.2, 11.5)`, and added full-res character close-up shots (`*_head_closeup.jpg`, `*_head_unlit.jpg`, `*_back_hair_closeup.jpg`) in `SelfTestRunner.AssetRender.cs`.
- **Live GPU Verification (`v4.2.55`):** Ruby (`UI_OFF=119.9 | UI_ON=120.1 FPS | GpuMs=1.37 ms`), Aura (`UI_OFF=120.1 | UI_ON=120.0 FPS | GpuMs=1.42 ms`), and `NS_Waterfalls_FX_SlurpFalls` (`EXIT=0`).

## [4.2.54] - 2026-12-27

### Live GPU Verification (`v4.2.46`–`v4.2.54`), Left-Column Locker Pickers (`41397`), Visual Style Picker Verification & Standalone Niagara Fix
- **Moved `LobbyCosmeticPicker` & `LobbyStylePicker` into `LOCKER` left column (`LobbyUiOverlay.axaml`):** Live inspection of `ui_picker.jpg` caught the right-side picker covering Ruby at `1042×694`. Moving both pickers into `Grid.Column="1"` (`ColumnDefinitions="44, 382, *"`) keeps **Ruby & Bonesy fully unobstructed on the right** while browsing `2,995` outfits or picking visual styles (matches Fortnite `(41397).png` — verified visually on `ui_picker.jpg` and `ui_styles.jpg` with 4 real Ruby style icons: `Ruby`, `Chill Ruby`, `Colorful Ruby`, `Pastel Ruby`!). Bumped `GuitarElectric` left-rail icon to `20×20`.
- **Fixed standalone `UNiagaraSystem` selection (`SelfTestRunner.AssetRender.cs`):** Prioritized `NiagaraSystem`/`NiagaraEmitter` over export #0 (`NiagaraDataInterfaceArrayColor_0`) and bypassed `Exporter.CreateExport` so standalone VFX route straight into `TryExtractStandaloneNiagaraSystem` (verified rendering `NS_Waterfalls_FX_SlurpFalls_lit.jpg`). Added `ui_wraps.jpg`, `ui_instruments.jpg`, and `ui_styles.jpg` verification shots.
- **Live GPU Verification (`v4.2.54`):**
  - `BP_Season4410Lobby`: **`UI_OFF=120.0 | UI_ON=120.0 FPS | GpuMs=1.33 ms | ClickThrough=True | LutLoaded=True | Tex Fail=0`**, `SM=1/0/2/3/0` & `CC=0.00/0.00/0.00/0.00/0.22`, `DYN_BONES groundOff=0.000m`, spotless `lit`, `bonesy_closeup`, `ui_play`, `ui_locker`, `ui_picker`, `ui_styles`, `ui_wraps`, `ui_instruments`, `ui_bwheel`.
  - `Vega_Terrain` (`v4.2.53` shaders verified on live GL 4.6 driver): **`EXIT=0 | FailedTex=0 | PeakRAM=6,373 MB (-502 MB vs v4.2.44)`**, `farm_wheat_close=430.9 FPS (GPU 2.26ms, Water=13 DCs)`, `waterfall_l0_water=685.3 (GPU 1.35ms)`, `high_overview_hlod=638.4 (GPU 1.57ms)`, `dense_town_fence=626.3`, `camera_turn_sweep=553.3 (ShadowRebuilds=0)`.

## [4.2.53] - 2026-12-27

### Phase 2B: Real UE5 `UTextureCube` HDR IBL Panorama Pipeline
- **Reused CUE4Parse `CubemapConverter.ToPanorama()` (`SceneEnvironmentLoader.cs`, `TextureCache.cs`, `Scene.cs`):**
  - Extracts `AmbientCubemap` (+ `AmbientCubemapIntensity`) from `PostProcessVolume` and `Cubemap` from `SkyLightComponent`.
  - Decodes real cooked `UTextureCube` assets into mipmapped **`Rgba16f`** equirectangular panoramas bound to free texture unit **`27`** (`Scene.EnvPanoramaUnitIndex`), with clean `DeleteTexture` disposal via `ResetEnvCubeCache(disposeTexture: true)`.
  - Added `TextureCache.PackageCubeTextureLoader` wired into both `LoadScene` (`CharacterAndAnimation.cs`) and `LoadMapTerrain` (`Terrain.cs`) plus `BlueprintActor.cs`.
- **Optional zero-cost shader sampling (`Shaders/common_brdf.glsl`, `MeshRenderer.cs`, `StaticMeshRenderer.cs`):**
  - Added `uHasEnvCube`, `uEnvCubeTex`, and `uEnvCubeIntensity` inside `sampleEnvIBL(...)` (roughness-mapped `textureLod(uEnvCubeTex, eqUv, rough * 6.0)` with seamless horizontal `Repeat` wrap).
  - Stays strictly bypassed (`0` cost) in `LegacyLightingAndPostProcess` mode or when no cubemap is present.
- **Verification note:** Built cleanly (`4.2.53.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`, 0 errors); live GPU visual verification deferred while user games in background.

## [4.2.52] - 2026-12-27

### Phase 3B: Locker `WRAPS`, `INSTRUMENTS & JAM TRACKS`, `AURA` Picker & `1,176` Live Loading Screen Backplates
- **Real catalog & VFS-verified discovery (`LobbyCosmeticHelper.cs`):**
  - Added lazy, session-cached live VFS discovery (`PopulateFromVfs`, `CleanAssetLabel`, `IsExcludedCatalogStem`) matching verified Fortnite paths: **`wrap`** (`/Items/Cosmetics/ItemWraps/`), **`aura`** (`/Items/Auras/ItemDefs/`), **`instrument`** (`/SparksCosmetics/Content/Items/Cosmetics/`), and **`jamtrack`** (`/SparksSongTemplates/Content/Items/`).
  - Added **`LoadLoadingScreenTextureAsync`** extracting `BackgroundImage` / `LargePreviewImage` / `PreviewImage` from any of the **`1,176` real `LSID_*` Loading Screens** already indexed in `item_catalog.json.gz`.
- **New Locker sub-pages & live integrations (`LobbyUiOverlay.axaml`, `LobbyUi.cs`, `LobbyLoadouts.cs`, `LobbyEmoteWheel.cs`):**
  - Added left-rail icons & sleek `LobbyTheme` sub-pages for **`WRAPS`** and **`INSTRUMENTS & JAM TRACKS`**.
  - Added **`SCREENS`** button inside `LOCKER -> BACKGROUNDS` to browse and apply any of the `1,176` real Loading Screens directly onto the live 3D Lobby backplate (zero temp disk writes).
  - Connected `LOCKER -> CHARACTER` Row 1 Col 2 **Aura** tile to open the real `"Aura"` picker, and wired `B` Emote Wheel **`JAM TRACKS`** pill to open the `"JamTrack"` picker.
- **Verification note:** Built cleanly (`4.2.52.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`, 0 errors); live GPU visual verification deferred while user games in background.

## [4.2.51] - 2026-12-27

### Phase 1 & 2A: Shared `common_shadows.glsl`, `shader_mdi_opaque.frag` `acesFilm` Fix & `sRGB/Normal Y/Aniso` Audit
- **New `Shaders/common_shadows.glsl` (strictly 7-bit ASCII, zero runtime overhead):** Deduplicated `SHADOW_POISSON_DISK`, `sampleCascadeNear`, `sampleCascadeFar`, and `calcCascadedShadow` across `landscape.frag`, `shader.frag`, `shader_mdi.frag`, and `shader_mdi_opaque.frag` (~260 lines removed, preserving exact per-shader offsets & biases).
- **Fixed stale `acesFilm` in `shader_mdi_opaque.frag`:** Replaced local copy (missing UE5 highlight desaturation `hiRoll`) with `#include "common_aces.glsl"` so opaque MDI meshes tonemap highlights identically to skeletal, non-MDI, translucent, foliage, and terrain shaders.
- **Completed `sRGB/Linear`, `Normal Y-flip` & Anisotropy audit:** Confirmed DirectX `-Y` -> OpenGL `+Y` flip across `shader.frag`, `shader_mdi.frag`, `shader_mdi_opaque.frag`, `landscape.frag`, and `common_scatter_frag.glsl`; verified linear normal/mask flags in `TextureCache.cs`; and verified `8×` diffuse (`>=512px`) / `2×` non-diffuse anisotropy in `Texture2D.cs`.
- **Verification note:** Built cleanly (`4.2.51.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`, 0 errors); live GPU shader compile & visual pass deferred while user games in background.

## [4.2.50] - 2026-12-27

### Phase 3A: Backbling/Pickaxe `+` Style Badges, `RichColor` Swatch Chips & Outfit Swap Re-Attach Fix
- **Corner `+` style badges on `LOCKER -> CHARACTER` (`LobbyTheme.axaml`, `LobbyUiOverlay.axaml`):** Added `Button.fnTileBadge` on Outfit, Backbling, and Pickaxe tiles (matching Fortnite reference `(41396).png`), opening `LobbyStylePicker` when an item has multiple visual styles.
- **Extended `ModelPreviewWindowModel.LobbyStyles.cs` & `LobbyLoadouts.cs`:**
  - Tracked `ActiveBackBlingId` / `ActivePickaxeId` and `HasMultipleBackBlingStyles` / `HasMultiplePickaxeStyles` via unified `RefreshSlotStyleCountAsync(targetMode, itemId)`.
  - Wired `"backbling"` and `"pickaxe"` into `OpenStylePickerAsync` and `SelectLobbyStyleOptionAsync` (live 3D re-attach with remembered `selectedStyles`).
  - **Bug fix in `ReplaceStagedExports`:** Unsubscribes dangling `_attachedSocketHandlers` before destroying old `LobbyCharacterRoot` on outfit/style swaps, and automatically re-attaches active Backbling and Pickaxe (with saved styles) onto the new rig.
- **`FortCosmeticRichColorVariant` swatch chips (`LobbyCosmeticHelper.cs`, `LobbyStylePicker.axaml`):** Parses `RichColorOptions` / `InlineVariant.RichColorOptions` / `ColorOptions` (`CustomColor`/`Color`/`SwatchColor`/`PreviewColor`) and displays circular sRGB color swatches (`SwatchBrush`) instead of fallback palette icons.
- **Verification note:** Built cleanly (`4.2.50.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`, 0 errors); live GPU visual verification deferred while user games in background.

## [4.2.49] - 2026-12-27

### Phase 2B (`SceneEnvironmentLoader` + `.umap` LUT) & Phase 4 Universal `UNiagaraSystem` Translation Layer
- **Modular `ExportContext.Niagara.cs` (split out of `ExportContext.Unreal.cs`, removing ~294 lines):**
  - Parses real `NiagaraSpriteRendererProperties` (`SubImageSize`, `Alignment` velocity stretch), `NiagaraRibbonRendererProperties` (stretched ribbon/streak kind `7`), and `NiagaraMeshRendererProperties` (override material proxy fallback) across up to 6 material parent levels.
  - Replaced substring `"White"`/`"Black"` rejection with exact `IsPlaceholderVfxTexture` matching so real atlases like `T_FX_WhiteSmoke_SubUV` and `T_BlackSmoke_4x4` bind cleanly.
  - Reads `ScalarParameterValues` & HDR `VectorParameterValues` (`EmissiveStrength`/`Intensity`/`Boost`/`Brightness`, `Opacity`/`Density`, `PlayRate`/`Speed`, `SizeMul`/`Scale`), preserving perceptual HDR **`EmissiveGain`** instead of clamping fire/sparks down to `1.0`.
  - Added 3 new motion kinds to `NiagaraBillboardRenderer` (`InstanceData` `loc 4` `ExtraParams`, 64 B/instance) & strictly 7-bit ASCII `niagara_billboard.{vert,frag}`: **`5=snow/ash/falling`**, **`6=spark/burst`**, and **`7=ribbon/trail/beam`**, keeping emissive kinds bright at night.
  - Wired **standalone `UNiagaraSystem` / `UNiagaraEmitter` preview** in `ModelPreviewWindowModel.CharacterAndAnimation.cs` (`TryExtractStandaloneNiagaraSystem`, auto-enables `ShowVfxParticles` and frames cleanly at `(0, 1.35, 6.2)`).
- **Single-source-of-truth `SceneEnvironmentLoader.LoadColorGradingLut` + `.umap` world wiring:**
  - Moved LUT loading out of `BlueprintActor.cs` into `SceneEnvironmentLoader.cs` (`LoadColorGradingLut` / `ResetLutCache(disposeTexture: true)`), avoiding duplicate logic, preventing redundant uploads, and disposing old GPU LUT textures on scene clears.
  - Wired `SceneEnvironmentLoader.Extract` into `LoadMapTerrain` (`ModelPreviewWindowModel.Terrain.cs`) for `.umap` `PostProcessVolume`, `ExponentialHeightFog`, `DirectionalLight`/`SkyLight`, and `CameraActor`, auto-loading the map's `ColorGradingLutPath` when present, and reset `Scene.ActiveSceneEnvironment = null` on scene unload/clear.
- **Documentation cleanup:** Removed stale note claiming BC7 chroma heuristic returned `(false, 0.5f)` (`Texture2D.cs` already decodes BC7 modes `0..7`).
- **Verification note:** Built cleanly (`4.2.49.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`, 0 errors); live GPU visual verification deferred while user games in background.

## [4.2.48] - 2026-12-27

### Phase 2B: Universal `SceneEnvironmentLoader` & Optional UE5 `PostProcessVolume` Grading
- **New `Systems/SceneEnvironmentLoader.cs`:** Universal data-driven extractor scanning `.umap` / Blueprint exports for `PostProcessVolume`/`PostProcessComponent` (priority/unbound selection, `AutoExposureBias`, `BloomIntensity`/`Threshold`, `VignetteIntensity`, `WhiteTempK`, `FilmSlope`/`Toe`/`Shoulder`/`WhiteClip`, `ColorSaturation`/`Contrast`/`Gamma`/`Gain`/`Offset`, `ColorGradingLUT` path), `ExponentialHeightFogComponent`, `Directional`/`Sky`/`Point`/`Spot`/`Rect` lights, and `Camera`/`CineCamera` actors.
- **Wired into `Scene.cs`, `BlueprintActor.cs`, `SceneFramebuffer.cs`, and `Shaders/fxaa.frag`:** Resets `Scene.ActiveSceneEnvironment` on lobby stage init and applies extracted exposure, bloom, vignette, color grading, and filmic curve **only** when `!LegacyLightingAndPostProcess` (zero-cost bypass when `uUseScenePpv == 0`, preserving Legacy Style defaults).
- **Verification note:** Built cleanly (`4.2.48.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`, 0 errors); live GPU visual verification deferred while user games in background.

## [4.2.47] - 2026-12-27

### Phase 3A: Universal Visual Cosmetic Style Picker (`LobbyStylePicker.axaml`)
- **Extended `LobbyCosmeticHelper` (`GetStyleOptions`, `ExportForLobbyAsync`):** Reads real UE5 variant channels across `PartOptions`, `MaterialOptions`, `ParticleOptions`, `MeshOptions`, `MorphTargetOptions`, and `LoadoutTagDrivenVariant`, exposes lazy-decoded `PreviewImage` icons (`DecodeStylePreviewBitmap` / `PreviewPath`), and combines multi-channel `selectedStyles` cleanly on 3D re-export.
- **Modular `Controls/Lobby/LobbyStylePicker.axaml` & `ModelPreviewWindowModel.LobbyStyles.cs`:** Right-side channel-grouped visual style tile grid (reusing `LobbyTheme.axaml`, yellow active border + check badge, `ESC BACK`) wired to **`STYLES`** buttons on `LOCKER -> CHARACTER` (Outfits) and `SIDEKICKS` (live 3D swap, per-item channel state remembered in `_selectedStylesByItem`).
- **Verification note:** Built cleanly (`4.2.47.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`); live GPU visual verification deferred while user games in background.

## [4.2.46] - 2026-12-27

### Phase 3A: Emote Foot Grounding, Real `USkeletalMeshSocket` Offsets & `DynamicBoneSolver` Shoulder/Arm Colliders
- **Emote foot grounding (`SkeletalPoseEvaluator.cs`):** Cached human foot/ball bones (`foot_l`, `foot_r`, `ball_l`, `ball_r`, skipping quadrupeds/props) and computed rest-pose floor baseline `_footRestMinY`. During `Evaluate(frame)`, smoothly applies clamped vertical grounding offset `[-0.30 m, +0.18 m]` to `_modelMatrices`, `_modelPose` (`Z` in UE cm), and `_skinMatrices` so stance feet stop floating or sinking during emotes/crouches.
- **Real `USkeletalMeshSocket` offsets (`SkeletalPoseEvaluator.cs`, `MasterSkeletonPose.cs`, `SkeletalMeshRenderer.cs`, `ModelPreviewWindowModel.LobbyLoadouts.cs`):** Extracted shared `SkeletalPoseEvaluator.AppendSockets(...)` (eliminated duplicate parsing inside `MasterSkeletonPose`), loaded both `USkeleton.Sockets` and `USkeletalMesh.Sockets` in `SkeletalMeshRenderer`, and switched Backbling/Pickaxe Lobby attachment to `TryGetSocketTransform(...)` (with `spine_05`/`spine_03`/`pelvis` fallback).
- **Shoulder & upper-arm `DynamicBone` colliders (`DynamicBoneSolver.cs`):** Added orientation-invariant `clavicle_l`/`clavicle_r` (`0.085 m`), `upperarm_l`/`upperarm_r` (`0.075 m`), and slightly fuller `spine_03` (`0.125 m`) spheres to reduce hair/cape/backbling clipping.
- **Verification note:** Built cleanly (`4.2.46.0`, `GLSL_ASCII_OK`, `VFS_BUILD_OK`); live GPU visual verification deferred while user games in background.

## [4.2.45] - 2026-12-27

### Phase 3B: Modular `Controls/Lobby/` UI, Unified `B` Emote Wheel (`41414`), 3-Col Icon Picker (`41397`) & `SPORTS CAR` (`41405`)
- **Modularized Lobby UI (`Controls/Lobby/`):** Split `LobbyUiOverlay.axaml` (975 -> 364 lines) into reusable zero-overhead components backed by one shared style sheet:
  - `LobbyTheme.axaml` (shared tokens, zero-clip italic `<TextBlock>` overhang rules, `dark` pie-wedge variant, `fnPickerTile`).
  - `LobbyTopNav.axaml`, `LobbyBottomBar.axaml`.
  - **`LobbyEmoteWheel.axaml` (+ `.cs`)** — **ONE** unified 8-slice radial pie wheel reused in `LOCKER -> CHARACTER` (mini dimmed preview), `LOCKER -> EMOTES` (editor), and the **full-screen live `B` Emote Wheel overlay** matching real Fortnite `(41414).png` (dark translucent veil over `PLAY`/nav, `EMOTES | JAM TRACKS` pill, radial outer labels anchored on `ItemsControl` `ContentPresenter`, active white inner ring + dark center disc, `R VIEW COLLECTION`, `1-8 QUICK USE`, and `CLOSE`).
  - **`LobbyCosmeticPicker.axaml` (+ `.cs`)** — right-side **3-column icon-tile grid** matching `(41397).png` / `(41399).png` with live count, Search, `DEFAULT / A-Z` sort toggle, and `ESC BACK` (keeps live 3D character visible on left).
- **Split `ModelPreviewWindowModel.LobbyUi.cs` (1,386 -> 455 lines)** into focused partials: `LobbyUi.cs`, `LobbyEmoteWheel.cs`, and `LobbyLoadouts.cs`.
- **Keyboard shortcuts (`LobbyUiOverlay.axaml.cs`) & `SPORTS CAR` page (`41405`):** Added `B` (toggle wheel), `1–8` (quick-use slots), `R` (jump to emote collection picker), and `ESC` (close modal), ignored while typing in a `TextBox`. Upgraded `LOCKER -> VEHICLES` to the 5-slot `SPORTS CAR` layout (`BODY`, `DECAL`, `WHEELS`, `TRAIL`, `BOOST`).
- **Verified (`BP_Season4410Lobby`, `1042×694`):** `UI_OFF=120.0 | UI_ON=120.2 FPS | GpuMs=1.34 ms | ClickThrough=True`, visually verified `ui_bwheel.jpg`, `ui_emotes.jpg`, `ui_picker.jpg`, `ui_cars.jpg`, `ui_locker.jpg`, `ui_play.jpg`.

## [4.2.44] - 2026-12-27

### Real `EMaterialShadingModel` Uber-Bitmask Fix (Removed Plastic ClearCoat), `MSM_Hair` Anisotropic Strands, `MSM_Cloth`/Fur Sheen & `MSM_Eye` Cornea
- **Killed bogus `ClearCoatWeight = 0.85` lacquer on character bodies, cloth, props & fur (`Ue5MaterialAnalyzer.cs`):**
  - `dump-props` proved `M_FN_Character_MASTER` (`ShadingModelField = 822`), `M_CharacterParent_2023` (`310`), and `M_FurParent_2025` (`310`) are `MSM_FromMaterialExpression` **uber-materials** with multiple optional bits set simultaneously (including `MSM_ClearCoat`). Previously `v4.2.42` treated any set bit as active on the whole material, coating cotton hoodies, sweatpants, Bonesy's fur, and bandanas in glossy clearcoat.
  - Restricted `IsSubsurface`, `IsSubsurfaceProfile`, `IsHair`, `IsCloth`, `IsEye`, and `IsClearCoat` on `MSM_FromMaterialExpression` masters to single-bit (`BitOperations.PopCount(shadingMask) == 1`) dedicated shading models (added `IsUberShadingModels` diagnostic field).
- **Zero-VRAM `ShadingModelId` routing (`Material.cs`, `BindlessTextureManager.cs`, `Material.BaseParser.cs`, `Material.InstanceParser.cs`):**
  - Packed 3-bit `ShadingModelId` (`0=DefaultLit`, `1=SubsurfaceProfile`, `2=Hair`, `3=Cloth/Fur`, `4=Eye`, `5=ClearCoat`) into free bits `27..29` of `GpuMaterialData.emissivePad.y` (160-byte `std430` struct unchanged, `0` extra VRAM) and cached `uShadingModel` uniform in `Material.cs`.
  - Recognized real Fortnite hair parents (`M_FN_Character_Hair_MASTER`, `CharacterShader_Hair`) -> `SM=2`, separated fur masters (`M_FurParent_2025`, `M_Companion_Fur`) -> `SM=3` (velvet fur sheen instead of wig hair/lacquer), kept `Companion` eyes protected (`CC=0.22`), and logged `SM=` / `CC=` in `SelfTestRunner.AssetRender`.
- **New modular GLSL shading library (`Shaders/common_shading_models.glsl`, `common_brdf.glsl`, `shader.frag`, `shader_mdi_opaque.frag`):**
  - Added strictly 7-bit ASCII `evaluateHairAnisotropic(...)` (calibrated dual-lobe Kajiya-Kay strands, tightly shadow-gated), `evaluateClothSheen(...)` (Ashikhmin/Charlie grazing microfiber sheen across all roughness values), and `MSM_Eye` wet cornea clearcoat (non-Companion). Deduplicated `shader.frag`'s `clearCoatLobe` by reusing shared `computeClearCoatLobe(...)`.
- **Measured `Vega_Terrain` (`1042×694`, `OVERALL_VERDICT: PASS`):** `waterfall_l0_water 640.7 -> 708.1 FPS (+10.5%, 1% Low +153%)`, `high_overview_hlod 607.0 -> 663.2 FPS (+9.3%, GPU 1.76 -> 1.46 ms -17%)`, `camera_turn_sweep 545.0 -> 583.3 FPS (+7.0%, ShadowRebuilds=0)`, `sky_only 1838.1 -> 1967.2 FPS (+7.0%)`, `farm_wheat_close 463.0 FPS (1% Low 296.8 -> 318.9 +7.4%, Opq 0.49 -> 0.45 ms)`, `PeakRAM 7173 -> 6875 MB (-298 MB)`. Lobby `BP_Season4410Lobby`: `UI_OFF=120.0 | UI_ON=120.0 FPS | GpuMs=1.23 ms`.

## [4.2.43] - 2026-12-27

### `BP_Season4300Lobby` Real Desert Sand & Pads, `CREW` Italic Clip Fix, Kicks on `CHARACTER`, Backbling Socket Parent Fix & `v43.12` Missing-Mip Diagnostics
- **`BP_Season4300Lobby` (`v43.12`) fixed (`Material.BaseParser.cs`, `BlueprintActor.cs`):**
  - Rebound both `MI_BackplateFloor_Season4300` and base `M_BackPlate_Floor` (`ov=0` sand mounds/fake floor) to Fortnite's real Season 43.00 desert textures (`T_Hera_Sand_A_D_s4300`, `T_Hera_Sand_A_N_s4300`, `T_Hera_Sand_A_S_s4300`, warm tint `(0.96, 0.88, 0.74)`), removing all Winterfest snow patches.
  - Lifted the 4 `SM_LobbyLightDisc_Floating` squad pads + character spawn (`Desert4300PadLiftCm = 15.0f` via single-source-of-truth `GetLobbyCharacterStageOffset`) so pads and feet sit cleanly above the dunes.
  - Logged explicit `[CMS_BACKPLATE]` notice when an external CDN desert+ship backdrop is absent (falls back cleanly to real `.pak` desert dunes + sky).
- **Root-caused `v43.12` (`43.20 bak`) low-res cosmetics (`64×32` / `64×64`) & added loud diagnostic (`TextureCache.cs`, `CUE4ParseService.cs`, `SelfTestRunner.PakCatalogAndSearch.cs`):**
  - Confirmed via mip/VFS dump that all 5 `pakchunk40` archives mount (`pc40U=[]`), yet `Mip[0..4]` have `bulkLen=0` in `43.20 bak` (inline `Mip[5]` only — whereas `v44.10` contains full `Mip[0..4]` bulk payloads `1,048,576..4,096 B`). Added capped `[LOW_RES_MIP]` warning (max 5/session) and `VFS_SUMMARY` + `dump-props` `UTexture2D` mip inspection.
- **Fixed `CREW` / top-nav `~4 px` italic right-clip & active pill contrast (`LobbyUiOverlay.axaml`):**
  - Replaced ineffective `ContentPresenter > TextBlock` selector (and removed a global `ContentTemplate` that broke icon-only buttons) with explicit `<TextBlock Text="..." Padding="0,0,7,0" ClipToBounds="False"/>` inside the 7 text nav buttons plus explicit `Foreground="#F2FFFFFF"` (`fnNav > TextBlock`) and `Foreground="#081629"` (`fnNavActive > TextBlock`).
- **Moved `KICKS` to `LOCKER -> CHARACTER` (`LobbyUiOverlay.axaml`):**
  - Aligned the `CHARACTER` grid with real Fortnite reference (`Row 0`: Outfit, Backbling, Pickaxe, Glider; `Row 1`: **Kicks**, Contrail, Aura — Sidekick stays on its dedicated paw rail tab).
- **Fixed Backbling / Pickaxe 3D socket parenting & callback leak (`ModelPreviewWindowModel.LobbyUi.cs`):**
  - Parented attached cosmetic holder directly under `_primarySkeletalActor` (inheriting pedestal position, yaw, scale & drag via `SpatialComponent.WorldMatrix`), added `spine_05` fallback for `"backpack"`, and tracked/unsubscribed `AfterAnimationUpdate` callbacks in `_attachedSocketHandlers`.

## [4.2.42] - 2026-12-27

### Ground Scatter Optimization (`farm_wheat_close +20.2% FPS`, `Sct GPU -35.5%`), Real `EMaterialShadingModel` Routing (`MSM_Hair` / `MSM_ClearCoat` / `MSM_Eye` / `MSM_Cloth`) & Benchmark Resolution Guard
- **Ground Scatter optimization (`GroundScatterRenderer.cs`, `ModelPreviewWindowModel.Scatter.cs`, `MeshRenderSystem.cs`):**
  - Sorted cross-tile scatter batches strictly `LOD0 -> LOD1` and nearest-first (`MinDistSq`, `LodTier`) before `glMultiDrawElementsIndirect` dispatch for better hardware Early-Z rejection.
  - Lowered `Wheat` `MaxDistance` from `240 m -> 145 m` (seamlessly blends into `landscape.frag`'s matching `FlowerColorProjection_Ch8` field bed), eliminating sub-pixel wheat draw in `high_overview_hlod` (`0.19 -> 0.00 ms`, `FolTris 127.2K -> 0.0K`).
  - Tightened `scatterLodDist` (`Wheat 34 -> 18 m`, `Wildflowers 22 -> 14 m`, `FallenLeaves 24 -> 14 m`, `Pebbles 16 -> 12 m`) cutting `farm_wheat_close` `FolTris 536.4K -> 373.4K` (`-30.4%`) with identical visual richness verified on `world_Vega_Terrain_lit.jpg`.
  - Kept `runScatterZPrepass = true` after apples-to-apples `2204×1268` A/B profiling proved Ground Scatter is **overdraw/fragment-bound** (scales `~3.1×` with pixel count).
  - Measured on `Vega_Terrain` (`1042×694`): **`farm_wheat_close 397.9 -> 478.1 FPS (+20.2%)`**, **`1% Low 266.9 -> 296.8 (+11.2%)`**, **`P95 3.39 -> 2.67 ms (-21.2%)`**, **`Ground Scatter GPU 0.62 -> 0.40 ms (-35.5%)`**; **`dense_town_fence 663.2 -> 712.2 FPS` (`1% Low 380.1 -> 485.3`, `+27.7%`)**; **`high_overview_hlod 569.6 -> 607.0 FPS`**; **`camera_turn_sweep 476.2 -> 545.0 FPS (+14.4%)`**.
- **Real `EMaterialShadingModel` routing (`Ue5MaterialAnalyzer.cs`, `Material.BaseParser.cs`, `Material.InstanceParser.cs`):**
  - Extended `Ue5MaterialAnalyzer` to decode `MSM_Eye`, `MSM_Cloth`, `MSM_Hair`, `MSM_ClearCoat`, and `MSM_SubsurfaceProfile` directly from `ShadingModels` bitmasks / `ShadingModel` overrides.
  - Wired `MSM_Hair` -> `isHairOrFur` / two-sided, and `MSM_ClearCoat` -> default `ClearCoatWeight = 0.85f` (excluding `Companion` assets so Sidekick `0.80×` matte-calibrated eyes stay untouched).
- **Benchmark resolution transparency (`SelfTestRunner.PerfBench.cs`):** Added `ViewportWidth`/`ViewportHeight` (`Res={w}x{h}`) to `PerfBenchReport` and stdout log so window-size changes never produce misleading regression diffs.

## [4.2.41] - 2026-12-27

### `stat gpu` Click-Through Fix, `STAT GPU [ADV]` Bottleneck Hunter + Smoothness Profiler, Water MDI Batching (`72 -> 13` DCs) & Grass/Scatter/Terrain Opts
- **Fixed `stat gpu` blocking camera rotation (`LobbyUiOverlayWindow.cs`, `ModelPreviewWindow.axaml.cs`):**
  - Applied Win32 `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE` via `GetWindowLongPtr`/`SetWindowLongPtr` (`GWL_EXSTYLE`) and `IsHitTestVisible = false` whenever `!ShowLobbyUi`, passing all mouse clicks/drags straight through to `RenderingXControl` underneath. Added `IsClickThrough` / `HasWin32TransparentExStyle` verification in `SelfTestRunner.AssetRender`.
- **Upgraded `stat gpu` -> 3-State Profiler (`OFF / BASIC / ADVANCED`, `F3` cycles, `Shift+F3` toggles `ADV`) (`GpuProfiler.cs`, `RenderingXContext.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`, `LobbyUiOverlayWindow.cs`):**
  - Split `FoliageAndScatter` into `3D Terrain Grass`, `Ground Scatter`, and added `SSR Color+Depth Blit` (`Count = 16`).
  - Added auto bottleneck diagnosis (`GPU-BOUND`, `CPU-BOUND`, `FENCE-WAIT`, `SWAP/DWM-WAIT`, `CMD-STALL`, `GC-PAUSE`, `RAM-LIMIT`, `VRAM-LIMIT`, `FRAME-STUTTER`, `CAM-JUDDER`, `VSYNC-CAP`).
  - Added active `ViewMode` / `RenderPath` / `Culler` / feature flags, **Camera & Frame Pacing Smoothness** (`Jitter`, `Stut/3s`, `Smooth%`, `Cam Step`, `Rot`, `Jump x`), **UI & App CPU timings** (`Update`, `Inspect`, `Cmd+Q`, `Fence`, `Swap`, `Pace`, `StatsPoll`, `UiApply`, `OverlaySync`), detailed **polygon & culling breakdown**, **GC pause ms/s**, **vendor-safe OpenGL 4.6 Core VRAM query** (`GL.GetStringi` for NVIDIA `NVX` & AMD `ATI`), and a crisp 5 Hz live refresh timer (0 cost when OFF).
  - Enriched `FrameSpike` log entries with `Cmd/Fence/Swap/TerZ/TerC/Fol/Wat/Tr/GC`.
- **Water GPU MDI Batching (`WaterRenderer.cs`, `MeshRenderSystem.Water.cs`, `MeshRenderSystem.cs`):**
  - Cached world-space AABBs/spheres for all `_waterEntries` & `_waterStaticEntries` (0 per-frame `GetWorldAabb`), added projected pixel-size pond culling, lowered SSR blit trigger `600m -> 320m`, and packed all local `WaterRenderer` bodies (`wb=65`) into 1 idempotent world-space mega-VAO drawn via **`glMultiDrawElementsIndirect`** ring (`1-4` calls instead of `65`; avoided NVIDIA client-side pointer stall seen with `glMultiDrawElementsBaseVertex` `3.41 ms -> 0.02 ms`!).
  - **`Water` DCs dropped `72 -> 13` (`-82%`)**; total `farm_wheat_close` DCs **`177 -> 110` (`-37.9%`)**.
- **3D Grass, Ground Scatter & Terrain Optimizations (`TerrainFoliageRenderer.cs`, `GroundScatterRenderer.cs`, `common_scatter_frag.glsl`, `ground_scatter_prepassed.frag`, `StaticMeshRenderer.cs`, `landscape.frag`, `water.frag`):**
  - Fixed `GroundScatterRenderer` indirect ring wrapping (`4 -> 24` slots across 5 scatter layers!) and `TerrainFoliageRenderer` (`4 -> 12`), removing redundant per-frame `GL.BufferData` orphan calls.
  - Gated opaque discard-free 3D grass Z-prepass (`HasGrassAlphaCutout`), cutting `3D Terrain Grass` **`0.09 -> 0.03 ms` (`-67%`)** and `Terrain Z-Prepass` **`0.22 -> 0.05 ms` (`-77%`)**.
  - Added discard-free `Early-Z` `ground_scatter_prepassed.frag` (sharing `common_scatter_frag.glsl`), tightened `scatterLodDist`, and skipped scatter normal-map sampling past `26 m`.
  - Gated `landscape.frag` 16-tap farm hole closer (`camDist < 240m`), bumped fringe layer thresholds `0.01 -> 0.025`, cached terrain `uTileWeightArray` / LOD / morph / IBO binds across tiles, assigned `LastTerrainTriangles`, and tuned `water.frag` SSR (`12 -> 10` steps, `1.30x` stride, fade `135..200m`).

## [4.2.40] - 2026-12-27

### Phase 2 (Part 1): `BP_Season4400Lobby` Fixes, `0.80×` Sidekick Eyes, `Skin / SSS Softness`, `AO -30%` Speedup & `Legacy Style` Toggles
- **`BP_Season4400Lobby` fixed (`BlueprintActor.cs`, `MeshRenderSystem.cs`, `ModelPreviewWindowModel.CharacterAndAnimation.cs`):**
  - Spawned real `SM_Lobby_Floor` universally across ALL `BP_Season*Lobby` stages (deep satin indigo `#0E1135` for `4400 Infinity`, snow for Winterfest, neutral slate for other versions) so floating squad pads never hang in empty space.
  - Added `skipShadow = true` for all Lobby backdrop meshes (`BackPlate`, `OpaquePlane`, `InfinityBackplate`, `InfinityFogPlate`, `InfinityRibbon`, `FogCube`, `GroundMist`) eliminating giant shadows cast across characters.
  - Fixed camera distance & FOV (`CameraFov = 34°`, `pos = (-0.22, 1.12, 3.85)`) + deep indigo/violet/gold Infinity lighting override.
- **Sidekick eye brightness `0.80×` (`Material.CompanionTextures.cs`):** Darkened baked companion eye output to `0.80×` perceptual sRGB so eyes look warm and natural instead of chalky/bright.
- **`Skin / SSS Softness` slider & dual-lobe specular (`RenderSettings.cs`, `MeshRenderer.cs`, `common_sss.glsl`, `shader.frag`, `ModelPreviewWindow.axaml`):**
  - Added `Skin / SSS Softness` (`0.0–1.0`, default `0.50`) blending sharp sculpted normal-map ridges toward the smooth geometric normal, widening the Burley/Jimenez RGB wrap, and softening dual-lobe specular + velvet peach-fuzz sheen.
- **30% faster Half-Res SSAO (`ssao.frag`, `ssao_blur.frag`):**
  - Reduced from 3 rings × 4 pairs (24 depth + up to 24 alpha taps) to 2 rings × 4 pairs (16 depth taps, alpha check skipped on non-world Lobby scenes) and 9-tap to 7-tap Gaussian bilateral blur.
  - Measured on `BP_Season4410Lobby`: **`AO / SSAO + Blur`: `0.57 ms -> 0.40 ms` (`-30%`)**, **`GpuMs`: `1.46–1.55 ms -> 1.28 ms` (`-32%` vs `v4.2.38`'s `1.89 ms`!)**, **`RAM`: `3,455 -> 3,254 MB`**, **`UI_OFF=120.1 | UI_ON=120.0 FPS`**.
- **`Legacy Style` preservation toggles (`RenderSettings.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`):**
  - Added collapsible `Legacy Style (Classic Look Toggles)` section with 6 individual switches (`Legacy Sky`, `Legacy Atmosphere`, `Legacy Clouds`, `Legacy Fog`, `Legacy Water`, `Legacy Lighting / PostProcess`).
- **Gizmo polish (`DebugGizmoRenderer.cs`):** Offset non-world `KeySun` off character chest axis and skip camera frustum gizmos `< 0.5 m` from the active viewer lens.

## [4.2.39] - 2026-12-27

### Phase 1: Modularity, GLSL Safety & Hot-Reload, `stat gpu` Profiler, `FortniteVersionCompat` & Upgraded Gizmos
- **GLSL 7-bit ASCII Safeguard & Live Hot-Reload (`Scripts/build-release.ps1`, `ShaderProgram.cs`):**
  - Build script fails loudly if any `.glsl`/`.frag`/`.vert` contains non-ASCII bytes (`> 0x7F`), preventing OpenTK `GL.ShaderSource` truncation forever.
  - Added compile-time ASCII check, `\r\n -> \n` normalized hash (`shader_bins_v2`), and **`Ctrl+Shift+R`** disk Hot-Reload (swaps program handle atomically only on successful link).
- **Shared Zero-Cost GLSL `#include` Modules & C# Split (`Shaders/common_*.glsl`, `MeshRenderSystem.PlanarReflection.cs`):**
  - Extracted `common_ao.glsl` (4-level alpha AO contract shared by `ssao.frag` and `fxaa.frag`), `common_material_decode.glsl`, `common_sss.glsl`, and `common_lights.glsl`.
  - Split Lobby planar mirror pass out of `MeshRenderSystem.cs` into `MeshRenderSystem.PlanarReflection.cs`.
- **UE-Style Green `STAT GPU` Overlay (`GpuProfiler.cs`, `LobbyUiOverlayWindow.cs`, `ModelPreviewWindow.axaml`, `F3`):**
  - Non-blocking 4-frame `GL_TIMESTAMP` ring showing per-pass GPU ms (`Shadows`, `Planar Reflections`, `Terrain Z-Prepass`, `Opaque/Mask Z-Prepass`, `Terrain`, `Opaque MDI`, `Masked`, `Foliage & Scatter`, `Water`, `Translucent & VFX`, `AO / SSAO + Blur`, `Bloom`, `FXAA / GodRays / LUT`, `Gizmos`), CPU timings, DC breakdown, tris, textures (`BC`/`CPU`/`Sync`/`Fail`), mipmap mode, RAM, and active version. Zero GPU calls when OFF.
  - Fixed non-overlapping `Bloom` / `SSAO` / `PostProcess` pass timestamps so `Passes Sum` is exact.
- **Upgraded UE5-Style `Lights & Cameras` Gizmos (`DebugGizmoRenderer.cs`):**
  - Two-pass depth-aware rendering (dimmed X-ray behind geometry + crisp foreground lines), sun emitter disc & parallel rays, point-light orthogonal rings & dashed attenuation sphere, spot-light inner + outer cones, rect-light softbox frame, and camera body + lens barrel + 16:9 frustum + UP indicator.
- **`FortniteVersionCompat`, Extended `Inspect (I)` & `missing-report.ps1`:**
  - Centralized version detection (`v44.10` primary vs `IsPre44` `v43.12`) logging `.usmap`/`EGame` mismatches automatically in `CUE4ParseService.cs`.
  - Extended `FormatInspectProbe` with PBR/coat/skin/flags/version details, created `Scripts/missing-report.ps1`, fixed `:0.1` formatting typo in `ModelPreviewWindowModel.AtmosphereAndUi.cs`, and refreshed `CODEBASE_MAP.md` & `docs/INDEX.md`.
- **Performance verified:** `BP_Season4410Lobby` **`UI_OFF=120.0 FPS | UI_ON=120.0 FPS | GpuMs=1.47–1.57 ms`** (vs `1.89 ms`); `Vega_Terrain` **`OVERALL_VERDICT: PASS`** (`P95 -15% to -22.5%`, `DC -4.5% to -44.4%` vs `v4.2.31` baseline).

## [4.2.38] - 2026-12-26

### Critical `7 → 120 FPS` MDI Fix, 8-Slice Radial Emote Wheel, Ruby Skin & Sidekick Eye Calibration, 3-Way Foliage AO Split & Workspace Cleanup
- **Fixed `139.8 ms` (`7.0 FPS`) shadow pass regression (`common_brdf.glsl`, `shader_mdi.frag`, `foliage.frag`):**
  - Removed 3 UTF-8 em-dash (`—`) characters inside GLSL comments that caused OpenTK's `GL.ShaderSource` length mismatch to truncate `shader_mdi.frag` before its closing `}` (`error C0000: unexpected $end at token "<EOF>"`), forcing all static meshes onto the unbatched fallback path (`144.8 ms` shadow pass).
  - Restored full OpenGL 4.6 MDI + Bindless execution: **`UI_OFF = 120.0 FPS | UI_ON = 119.9 FPS | GpuMs = 1.89 ms | Shd = 0.07 ms`** (`~74×` faster GPU frame!).
- **Ruby warm skin tone, matte clothing & softer Sidekick eyes (`shader.frag`, `common_aces.glsl`, `common_brdf.glsl`, `Material.CompanionTextures.cs`, `BlueprintActor.cs`):**
  - Restored the cooked UE5 `Skin Boost Color` range (`Ruby Body = (0.52, 0.36, 0.33)`) and eased `acesFilm` highlight desaturation (`0.74..1.0 * 0.14`) so Ruby's stomach/body matches her face naturally without chalky white blowout.
  - Lowered Sidekick eye gloss (`M_Companion_Eyes_Parent`: `ClearCoatWeight = 0.22`, `ScalarRoughness = 0.24`) eliminating marble-like glare; tuned `ActiveLutStrength = 0.28f` and softer winter moonlight.
  - Fixed Bonesy close-up camera framing (`bTarget.y = 0.56f`) to inspect eyes directly.
- **3-Way Ambient Occlusion split (`RenderSettings.cs`, `SceneFramebuffer.cs`, `ssao.frag`, `fxaa.frag`, `GroundScatterRenderer.cs`, `ground_scatter.frag`, `foliage*.frag`, `shader*.frag`, `ModelPreviewWindow.axaml`):**
  - Encoded 4 AO categories in the existing zero-cost `_sceneColorTex.a` byte (`1.00`=solid, `0.67`=trees/bushes, `0.33`=3D grass, `0.00`=wheat/crops).
  - **Default ON:** `AO on Trees & Bushes` (`true`). **Independent toggles, default OFF:** `AO on 3D Grass` (`false`), `AO on Wheat & Crops` (`false`).
- **Fortnite-faithful `LOCKER` UI, 8-slice radial Emote Wheel & atomic overlay positioning (`LobbyUiOverlay.axaml`, `LobbyUiOverlayWindow.cs`, `ModelPreviewWindowModel.LobbyUi.cs`):**
  - Replaced separate overlay `Position`/`Width`/`Height` calls with one atomic Win32 `SetWindowPos` call (`LayoutUpdated` guarded by `targetRect == _lastPhysRect`) and wrapped top nav inside a `Viewbox`.
  - Fixed HarfBuzz/Skia italic glyph clipping inside inner `ContentPresenter > TextBlock` without bloating button width.
  - Built a true connected 8-slice SVG radial pie wheel (`WedgeGeometry` + active center ring `1`–`8`) reused cleanly in `LOCKER → EMOTES` (removed raw search/text list below!) and miniature dimmed preview in `LOCKER → CHARACTER`; fixed `OpenLockerPicker("Emote")` routing to real emotes/poses instead of outfits; wrapped long right-corner titles in a `Viewbox`.
  - Restyled bottom pills to frosted translucent sky-blue matching real v44.10 references (`SAVE LOADOUT | VIEW ALL LOADOUTS | CHAT` on `LOCKER`; `LVL 29 | ♪ | CHAT | B EMOTE | HIDE UI` on `PLAY`); cleared `SEASON` to `"Currently nothing here."`.
- **Workspace cleanup & UI reference indexing:**
  - Indexed all `27` real v44.10 UI screenshots in `docs/references/UI/INDEX.md` and added `docs/references/INDEX.md`.
  - Consolidated VFS Explorer into `_VFS explorer\` and safely moved old archives (`~2.1 GB`), stale audits, older backups, and `311` old debug logs into `_Nepotrebne\`.

## [4.2.37] - 2026-12-26

### 15 FPS Lobby UI Fix, Trilinear `texelFetch` `T_LUT_Vibrant02`, Cooked Local Lights, Universal Multi-Season Lobbies & Clickable Backgrounds
- **Fixed `15 FPS` Lobby UI lag (`RenderingXContext.cs`, `LobbyUiOverlayWindow.cs`, `ModelPreviewWindow.axaml.cs`):**
  - Registered the owned transparent `LobbyUiOverlayWindow` HWND (`OwnedOverlayHwnd`) with `IsViewportWindowForeground()`, wired shared `UpdateLifecycleFocusState()` across owner + overlay `Activated`/`Deactivated`, and replaced unconditional `LayoutUpdated` `SetWindowPos` polling with dirty-rect guards on `SizeChanged`/`EffectiveViewportChanged`.
  - Measured on `BP_Season4410Lobby`: **`UI_OFF = 120.0 FPS | UI_ON = 120.0 FPS`** (`8×` faster than the previous `15 FPS` stall!).
- **Disabled Tree Wind WPO globally by default & exposed scene controls in Lobbies (`RenderSettings.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`):**
  - Set `EnableTreeWpo = false` by default everywhere (`TreeWpoDefault=False` verified).
  - Exposed Foliage WPO, Tree Canopy WPO, WPO Max Distance, Translucent Window Glass, and VFX & Particles inside 3D Lobbies via `ShowSceneEnvironmentControls`, keeping strictly terrain/grass/water settings map-only.
- **Real cooked UE5 `T_LUT_Vibrant02` Color Grading LUT (`BlueprintActor.cs`, `SceneFramebuffer.cs`, `fxaa.frag`):**
  - Properly uploaded `T_LUT_Vibrant02` (`256×16` strip) using `PixelFormat.Bgra` matching `CUE4Parse`'s `PF_B8G8R8A8` decode output.
  - Replaced bilinear `texture()` lookup with exact 8-corner trilinear `texelFetch(..., 0)` to eliminate 1px red/blue iso-contour speckles caused by `b0 = floor(bSlice)` derivative jumps across adjacent 16×16 slices.
- **Universal multi-season 3D Lobby loader & cooked local lights (`BlueprintActor.cs`, `LobbiesViewModel.cs`, `common_brdf.glsl`, `shader.frag`, `shader_mdi_opaque.frag`, `MeshRenderer.cs`, `StaticMeshRenderer.cs`, `ssao.frag`):**
  - Added universal discovery prioritizing `BP_Season4410Lobby`, `BP_Season4400Lobby`, `BP_Season4300Lobby` (`v43.12`), `CozyLodge`, and `Lobby_Default`.
  - Generalized `AddRealSquadLobbyPads(..., useWinterfestStageCoords)` for all `BP_Season*Lobby` stages and wired cooked `SpotLight`/`PointLight` PBR evaluation (`evaluateLobbyLocalLights` — verified `4` cooked lights on `BP_Season4400Lobby`, `1` on `BP_Season4410Lobby`).
  - Strengthened non-world grounded contact AO (`maxAo: 0.44 -> 0.54`, `gain: 1.35 -> 1.45`).
- **Clickable `LOCKER → BACKGROUNDS` & live 3D attachments (`ModelPreviewWindowModel.LobbyUi.cs`, `LobbyUiOverlay.axaml`):**
  - Added clickable CMS background switching + `"DEFAULT"` reset chip (`SetCustomBackplateTexture`) and live 3D `Backpack`/`Pickaxe` socket attachment (`AttachCosmeticToLobbyCharacterAsync`).

## [4.2.36] - 2026-12-26

### Additive `UPoseAsset` Fix (Bonesy Face), UE5 `PostProcessVolume` & `SS_HeroSkin_02`, Lobby Skybox & TOD, Persistent Emote Wheel Editor & User Defaults
- **Fixed creepy Bonesy face animations (`FacialPoseEvaluator.cs`, verified against UE5 `PoseAsset.cpp:519-531` & `DogFace_poses_001_PoseAsset`):**
  - UE5 additive `UPoseAsset` stores `Scale3D` deltas around `(0, 0, 0)`, NOT `(1, 1, 1)`. Removed the erroneous `- FVector.OneVector` subtraction that collapsed facial bones to `0` scale under active curves (`l_smile_pose`, `l_brow_in_up_pose`, etc.), canonicalized `rot.W < 0` for shortest-arc `Slerp`, and matched `qDelta * lp.Rotation` multiplication order. Verified in close-up (`BP_Season4410Lobby_bonesy_closeup.jpg`).
- **Extracted UE5 Winterfest Color Profile & Dual-Lobe Skin SSS (`shader.frag`, `fxaa.frag`, `BlueprintActor.cs`, `SceneFramebuffer.cs`):**
  - Applied real `SS_HeroSkin_02` (`BoundaryColorBleed=(1.0,0.3454,0.224)`, `FalloffColor=(1.0,0.5889,0.50)`) to skin subsurface scattering across all characters.
  - Added lobby-only shadow saturation richness (`1.18×`) and subtle warm midtone balance matching `PostProcessVolume-Global` & `PostProcessVolume-Lobby2` (`ColorContrast=1.09`, `EnvExposureGain=1.03`).
- **Vega Skybox + Live Time-of-Day in Lobbies (`RenderSettings.IsLobbyScene`, `GridRenderer.cs`, `AtmosphereUbo.cs`, `Scene.cs`, `ModelPreviewWindowModel.cs`):**
  - Enabled the `sky.frag` atmospheric skybox and live Day/Night presets + auto-cycle inside 3D Lobbies (defaulting `BP_Season4410Lobby` to **Night `01:30`**) while keeping Studio Dark asset preview neutral.
- **Applied user default settings (`RenderSettings.cs`, `ModelPreviewWindowModel.cs`):**
  - `EnableFoliageAmbientOcclusion=true`, `AmbientOcclusionStrength=1.0f`, `EnableFoliageWpo=true`, `EnableTreeWpo=true`, `ShowVfxParticles=false`.
- **Separate Locker Sub-Pages, Persistent 8-Slot Emote Wheel Editor & UI Polish (`LobbyUiOverlay.axaml`, `ModelPreviewWindowModel.LobbyUi.cs`, `LobbyCosmeticHelper.cs`):**
  - Fixed right-edge italic glyph clipping (`EMOTES`, `CHARACTER`, etc.) and low-contrast pale active rail icon (`#081A33` on white).
  - Simplified top-right (`LVL 0 | PB 1`) and bottom (`LVL 29`) level indicators; cleared `SHOP`, `PASSES`, `CREW`, and `QUESTS` to minimal `"Currently nothing here."` empty states (`SEASON` keeps the real CMS 4K gallery).
  - Separated all 7 Locker rail sub-pages (`CHARACTER`, `EMOTES`, `SIDEKICKS`, `KICKS`, `BACKGROUNDS`, `VEHICLES`, `LOADOUTS`).
  - Added dedicated `EMOTES` Wheel Editor backed by all `2,020` real `EID_*` emotes (`LoadEmoteMontageAsync`) + lobby poses with atomic persistence to `%LocalAppData%\FortnitePorting\lobby_emote_wheel.json`, dark-navy selected-slot icon contrast, and right-aligned category tags.

## [4.2.35] - 2026-12-26

### Unified 7-Tab Lobby UI, Real `17.4K` Catalog & Icons Fix, Universal Sidekick Blinking, Floppy Ears & Shared Quadruped Animations
- **Fixed silent `item_catalog.json.gz` PascalCase bug (`LobbyCosmeticHelper.cs`):**
  - Read `Category`, `Id`, `DisplayName`, `IconPath`, `LargeIconPath`, `VfsPath`, and `Rarity` case-insensitively (previously checked lowercase keys and skipped all `17,400+` outfits/sidekicks/pickaxes/gliders/kicks!), enabling live swapping of all 3,000+ mounted outfits and 94 sidekicks with O(1) `VfsPath` lookup.
  - Added bounded in-memory `.pak` thumbnail caching (`LoadIconByPathAsync`, `SemaphoreSlim(4)`) displaying real icons across Locker picker rows, `SHOP` catalog cards, and `PASSES` reward track cards.
- **Unified, Aligned & Functional 7-Tab Lobby UI (`LobbyUiOverlay.axaml`, `.axaml.cs`, `ModelPreviewWindowModel.LobbyUi.cs`, `ModelPreviewWindow.axaml.cs`):**
  - Locked every tab to the exact same `48 / * / 42` px header/content/footer shell (`min scale = 1.0`, `1.5×` at 1080p, `2.0×` at 1440p, `2.2×` at 4K) so nothing jumps or clips when switching tabs.
  - Moved `Picker` and `Loadouts` modals to the global layer so `Search`, `Heart`, and Avatar work from **any** tab; added `Escape` close, 3.5s auto-dismiss toast, `Prev`/`Next` promo carousel arrows, loadout delete button, Sidekick `STYLE` cycler, and `Deactivated` focus grace (stops overlay flicker when clicking buttons).
  - Replaced the duplicate wallpaper placeholder with 5 distinct functional views: `SEASON` (CMS 4K gallery), `SHOP` (live searchable catalog, click to equip in 3D), `PASSES` (horizontal reward track with icons), `CREW` (active Outfit + Sidekick spotlight), and `QUESTS` (live interactive checklist).
  - Preserved matching male/female lobby montage when live-swapping outfits instead of dropping into T-pose.
- **Universal Sidekick Blinking, 71 Facial Poses, Dynamic Floppy Ears & Shared Animations (`ModelPreviewWindowModel.WorldStreaming.cs`, `DynamicBoneSolver.cs`, `LobbyCosmeticHelper.cs`):**
  - Fixed plugin mount-path suffix matching (`/{seg[-2]}/{seg[-1]}/`) for sibling `*_PoseAsset.uasset` discovery across `CosmeticCompanions` & `BRCosmetics` — verified `SitPlant_Quadruped` loads **`71` real facial poses (`blinks=True`)**, `F_MED_Angel_Head_01` (`59`, `blinks=True`), and `F_MED_Street_Fashion_Red_FaceAcc` (`59`, `blinks=True`).
  - Added ear dynamic keywords (`ear_l`, `ear_r`, `_ear`, `ear_`, `ears`, `floppy`) and bypassed `"head"` exclusion for ear bones — verified `SitPlant_Quadruped` has **`19` live dynamic bones** (ears + tail).
  - Added safe `Quadruped`-only fallback sharing `SitPlant_RCT_NonDance_Lp` / `SitPlant_COR_Stand_Pose` for Sidekicks that ship no own core idles (`TreeMutt`, `ViperBucket`, `AutoMeow`, etc.).
- **Verified:** All 7 UI tabs visually inspected (`BP_Season4410Lobby_ui_{play,locker,season,shop,passes,crew,quests}.png`), `exit 0` in `25s`, all 5 version manifests synced to `4.2.35`.

## [4.2.34] - 2026-12-26

### True Planar Mirror Pedestals, Airspace-Free Minimal Lobby UI, Universal Sidekick Re-Bake & Fur, Shadow Acne Fix & `Lights & Cameras` View
- **True Planar Reflection Pass (`MeshRenderSystem.RenderPlanarReflectionPass`, `Material.IsPlanarReflective`, `shader.frag`):**
  - Added a half-resolution (`max 960×540`) single-pass horizontal planar reflection FBO for non-world Lobby scenes containing `M_Lobby_Pad_Floating` pedestals, reflecting the real 4K backplate, cabin, mountains, blue night sky, candy canes, snow pines, presents, mist, Ruby, and Bonesy with brushed-chrome Fresnel and foot-shadow grounding (zero allocations per frame via cached `_mirrorCam`/`_mirrorCamActor`, zero double-gamma washout by blending post-ACES/gamma, exact `vec4(fPosition, 1.0) * uPlanarReflVP` row-vector math).
  - Kept `SM_Lobby_Floor` reverted to the clean matte `v4.2.33` snow appearance (`IsMatteNaturalSurface = true`, `BaseColorTint = key * sky`) to eliminate uneven bright patches.
- **Airspace-Free Minimal Fortnite Lobby UI & Responsive Scaling (`LobbyUiOverlayWindow.cs`, `LobbyUiOverlay.axaml`, `.axaml.cs`, `ModelPreviewWindowModel.LobbyUi.cs`):**
  - Moved the live Lobby UI into a borderless transparent owned Avalonia `Window` synced to `ViewportHost` so OpenGL (`NativeControlHost`) never hides it.
  - Added `<LayoutTransformControl x:Name="UiScaleHost">` dynamic vector scaling (`1.0×` at 720p, `~1.59×` at 1080p, `~2.12×` at 1440p, `2.5×` at 4K) with full edge-to-edge background gradients.
  - Enabled `RenderOptions.TextRenderingMode="Antialias"` on both `LobbyUiOverlay` and `LobbyUiOverlayWindow` to eliminate jagged black ClearType RGB fringes on white text over transparent pixels.
  - Matched authentic Fortnite `LOCKER` layout: heavy italic `SFDisplayBlack` (`CHARACTER`, `EMOTES`, `OUTFIT - FORTNITE STYLE`, `RUBY` left-aligned above bottom pills), inline `•••`, borderless cornflower-blue `4×2` tiles, Trophy/Shield icons & cyan snowflake, separate rail archive button, and soft bottom-fading 8-node `EMOTES` ring (zero clipped text).
- **Camera Reset (`R` key + `Reset Cam` button):** Restores exact initial Lobby/asset camera pose and FOV (`ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`).
- **Universal Sidekick Color Re-Bake, 3D Shell Fur & Live Looping Animation (`Material.CompanionTextures.cs`, `MaterialCache.cs`, `SkeletalMeshRenderer.cs`, `LobbyCosmeticHelper.cs`):**
  - Stored `CompanionRootMic` so color style overrides (`Base: Fawn`, `Accent: Fawn`, etc.) re-bake cleanly from neutral greyscale textures across both `Assets -> Sidekicks` and `Lobbies`.
  - Added real 5-shell GPU extruded fur pass (`UseFurShells`, `T_SitPlant_FurShell_Map` × `T_Companion_FurPattern`).
  - Expanded `LoadCompanionPoseAsync` priority chain to prefer real multi-frame looping clips (`_Idle_Lp` -> `_COR_Idle` -> `_Antic_Lookaround` -> `_Antic_` -> `_RCT_NonDance_Lp` -> `_RCT_Happy_01_M` -> `_COR_Stand_Pose`), fixing frozen Bonesy (`SitPlant_RCT_NonDance_Lp`).
- **Universal Legacy Head Facial Animations & Natural Blink (`ModelPreviewWindowModel.WorldStreaming.cs`, `FacialPoseEvaluator.cs`):**
  - Added sibling `*_PoseAsset.uasset` + `Fortnite_Base_Head_FacialPose_Export_PoseAsset` fallback for Legacy `faceAttach` heads (verified `F_MED_Angel_Head_01`: `59` poses, `blinks=True`) and broadened `IsBlinkPoseName` matching.
- **Curved Sidekick Shadow Acne Fix (`ShadowMap.cs`, `shader.frag`, `shader_mdi*.frag`):**
  - Switched `calcShadow` to geometric normal `Ng_shadow = normalize(fNormal)` with non-world cascade 0 `PolygonOffset(1.9, 3.0)` and increased bias (`mix(0.028, 0.009, NdotL)`), eliminating jagged shadow patches on `Direwolf Pup` (`Companion_ViperBucket`).
- **Balanced Winterfest Night-Blue Lighting & `_MRS` Specular Fix (`BlueprintActor.cs`, `Material.BaseParser.cs`, `Material.InstanceParser.cs`):**
  - Balanced neutral-warm `EnvKeyColor=(1.58,1.54,1.52)` so Ruby's skin stays warm and crisp (no chalky blue blowout), paired with cool night-blue sky/horizon/fill/rim tint and softer snow-bounce shadows (`EnvShadowLift = 0.19f`).
  - Added universal `_MRS` filename detection (`SpecularMaskLayout = 5`) fixing `T_S4410_L_CandyCane_D_MRS` and `FlattenMaterial` props, plus clearcoat glaze on candy canes and holiday presents.
- **`Lights & Cameras` Debug View Mode (`ERenderViewMode.LightsCameras = 17`, `DebugGizmoRenderer.cs`):**
  - Renders Directional/Point/Spot/Area lights and cooked camera frustums in a single `PrimitiveType.Lines` draw call.
- **Verified:** All 5 version manifests synced to `4.2.34` (`0` errors); visually verified `BP_Season4410Lobby` with Ruby (`CID_527_Athena_Commando_F_StreetFashionRed`) + Bonesy (`Companion_SitPlant`, `Athletic Ace`) in `lit`, `PLAY`, `LOCKER`, and `LightsCameras`, plus spotless `Companion_ViperBucket`.

## [4.2.33] - 2026-12-26

### Bilateral Half-Res SSAO, Grounded Shadows (Zero Hair Leak), Universal Sidekick Baker & Live v44.10 Lobby UI Overlay
- **Silky-smooth half-res bilateral-blurred SSAO (`ssao.frag`, `ssao_blur.frag`, `SceneFramebuffer.cs`, `fxaa.frag`):**
  - Fixed flat-floor diagonal zebra striping (caused by unblurred `hemiTerm` + IGN rotation on tilted planes) using slope-invariant `1/z` tangent-plane 3-ring Horizon AO at half resolution (`R8`) + separable H+V edge-preserving Gaussian depth-bilateral blur (`1` bilinear tap in `fxaa.frag`, `0` VRAM/cost when AO is OFF).
- **Grounded shadows & zero hair light leak (`shader.frag`, `shader_mdi_opaque.frag`, `shader_mdi.frag`, `ShadowMap.cs`, `BlueprintActor.cs`):**
  - Locked non-world `L_key` strictly to `ShadowMap.SunDirection`, lowered `keyShadowFloor` to `0.16` (lobby) / `0.20` (world), removed `wrapKey` on hair/clothes/props, gated fill/rim/IBL by `shadowVisibility * matAo`, and balanced Winterfest lighting (`EnvExposureGain = 1.00`, `EnvShadowLift = 0.16`).
- **Universal Sidekick (`CosmeticCompanions`) pipeline (`Material.CompanionTextures.cs`, `LobbyCosmeticHelper.cs`, `LobbiesViewModel.cs`, `LobbiesView.axaml`):**
  - Added real material baking for `M_FurParent_2025`, `M_Companion_Parent_2025`, and glossy UV `M_Companion_Eyes_Parent` (`ClearCoatWeight = 0.95`), real style variants (e.g. `Athletic Ace` on Bonesy), pose animations (`_COR_Stand_Pose` / `_COR_Sit_Pose`), shared `GetLobbyCompanionStageOffset`, and guarded emote playback so Outfit emotes never overwrite Sidekicks.
- **Interactive Fortnite v44.10 Lobby UI Overlay (`LobbyUiOverlay.axaml`, `ModelPreviewWindowModel.LobbyUi.cs`):**
  - Live overlay over the OpenGL viewport (`PLAY`, `SEASON`, `SHOP`, `LOCKER`, `PASSES`, `CREW`, `QUESTS`) with live 3D Outfit/Sidekick swap, emote wheel, atomic loadout save/load (`%LocalAppData%\FortnitePorting\lobby_loadouts.json`), and `LOCAL ARCHIVE` offline tags.
  - Uses **real Fortnite `.pak` icons** (fixed `SKColorType.Rgba8888` R↔B channel swap on Ruby, Bonesy & V-Bucks; added official `T_UI_Empty_Backbling`, `T_UI_Empty_Pickaxe`, `T_UI_Empty_Glider`, `T_UI_Empty_Contrail`, and `T_UI_Empty_Aura`).
  - Tuned `LOCKER` blue gradient scrim (ends at `60%` width so the live 3D character stays crisp and un-washed) and camera framing (`SAVE LOADOUT` clears sneakers cleanly).
- **Verified:** Built `v4.2.33` with all 5 version manifests synced (`0` errors), verified `BP_Season4410Lobby` + Ruby + `Athletic Ace` Bonesy (`PLAY` & `LOCKER` UI composites) + `BP_Season4400Lobby`, and confirmed clean interactive GUI launch/shutdown (`Responding=True`, `301.9 MB`, clean exit).

## [4.2.32] - 2026-12-25

### `VfsExplorer v2` (20 Bookmarks, Multi-Version Profiles, Real UE Reference Viewer & Texture Gallery), `PERF_HISTORY.md` & `vfs-explorer` Skill
- **Upgraded `tools/VfsExplorer` into a pro standalone Asset Explorer + Reference Viewer (no `FortnitePorting` launch needed):**
  - **20 curated version-aware bookmarks** (`map-br`, `map-content`, `megawall`, `edl`, `maps-older`, `lobby`, `frontend-maps`, `ui-hud`, `outfits`, `sidekicks`, `kicks`, `vehicles`, `weapons`, `sky-tod`, `water`, `vfx`, `materials`, `audio`, `datatables`, `lego-creative`) with `v44.10` Vega + `v43.10` Delilah path fallbacks and live counts.
  - **Multi-version profile switcher (`ProfileManager.cs`):** read-only loader for `%APPDATA%\FortnitePorting\AppSettingsV4.json` with auto `Build.version` detection and on-demand per-profile index builder (`Build / Refresh Index`).
  - **3-tab Inspector (4-column dark UI + Flat View toggle):**
    1. *Instant Links* (0 ms, zero-data cross-folder filename heuristic matching paired `.ubulk`, `MI_`/`M_`, `T_`/`TD_`, `SM_`/`SK_`, `BP_`).
    2. *UE References* (lazy on-demand `CUE4Parse` real `.uasset` Reference Viewer: materials + parent chain, `StaticSwitchParameters`, vectors/scalars, `TD_*` tints, ALL linked `UTexture2D`s, and raw UE5 `ImportMap` packages).
    3. *Textures* (live in-memory PNG thumbnail gallery decoded directly from `UTexture2D` with click-to-zoom).
  - Expanded `scripts/vfs-query.ps1` CLI (`-Profiles`, `-Bookmarks`, `-Bookmark <id>`, `-Related`, `-Refs`, `-PreviewTex`, `-BuildIndex`).
- **Global skill, perf history & proportional verification rules:**
  - Added global skill `vfs-explorer` (`~/.gemini/config/skills/vfs-explorer/SKILL.md`).
  - Created `docs/PERF_HISTORY.md` with verified `v4.2.30` and `v4.2.31` benchmark tables, updated `docs/PROJECT_MEMORY.md`, `docs/INDEX.md`, and added `PERF_HISTORY.md` + proportional-testing rules to `GEMINI.md`.

## [4.2.31] - 2026-12-25

### Zero-Data `VfsExplorer`, 3-Tier Project Memory, `v44.10`/`v43.10` Docs, 360° Camera-Centered CSM & AABB Culling
- **Zero-data, read-only `tools/VfsExplorer` (WPF GUI + instant CLI):**
  - Native .NET 10 WPF tree browser (`Start VfsExplorer.bat`) with lazy virtualized folder tree, debounced async multi-token/regex search, category filter, related-siblings lookup, and 1-click copy for VFS path, UE5 mount path, `inspect-assets`, and `test-asset` commands (zero disk writes, zero asset payloads).
  - Instant CLI wrapper (`scripts/vfs-query.ps1`: `-Info`, `-Tree`, `-Search`, `-Related`) reading compressed `TestOutput/pak_catalog/vfs_index.txt.gz`.
- **Upgraded `pak-catalog` & `pak-search` (`SelfTestRunner.PakCatalogAndSearch.cs`):**
  - Auto-detects Fortnite `BranchName`, `UE` version, and `Changelist` from `Engine/Build/Build.version` (`++Fortnite+Release-44.10`, `UE 6.0.0`, `CL 61568780`).
  - Exports atomic compressed path-only `vfs_index.txt.gz` and fixes `-Plugin` filtering to match both `GameFeatures/<Plugin>` and direct `Plugins/<Plugin>` (`Season44_BRLobby`, `FortWater`, `FortUILibrary`).
- **3-tier knowledge architecture & deeper game-file docs:**
  - Added per-project `docs/PROJECT_MEMORY.md`, global `unreal-engine-viewers` skill, and slimmed `GEMINI.md` well under the `24 KB` cap (`15.3 KB`).
  - Added `docs/game-files/asset-relationships.md` (Mermaid Map/Lobby graphs, Actor→Material→Texture chain, suffixes, naming rules, UE5 parity roadmap) and expanded `maps-and-world.md` / `lobby-and-ui.md` with live `v44.10` Vista/Clouds/Trees/Season44_BRLobby anatomy plus `v43.10` (`Delilah`) version notes.
- **Rendering & performance optimizations:**
  - Converted world-scene CSM cascades (`ShadowMap.cs`, `Scene.cs`) to **symmetric 360° camera-centered texel-snapped** bounds (`near 52–96 m`, `far` centered on camera) — eliminates shadow-map rebuild hitches on pure camera rotation.
  - Upgraded terrain, 3D grass, and ground scatter frustum culling (`MeshRenderSystem.cs`) from bounding spheres to tight **World-AABB** checks, gated translucent depth copies strictly to depth-sampling materials (`IsVolumetricOverlay`/`IsVfxMaterial`), fixed `LastObjectsOnScreen` static water count, and added `DumpLastFrameCulprits` diagnostics to `perf-bench`.

## [4.2.30] - 2026-12-25

### Codebase Decomposition, Modular Game-Files Atlas, Debug/Perf Toolbelt & Workspace Cleanup
- **Monolith `partial class` decomposition (4 monoliths → 21 focused modules):**
  - Split `Material.cs` into `src/FortnitePorting.Rendering/Materials/` (`Material.cs`, `Material.Mappings.cs`, `Material.InstanceParser.cs`, `Material.BaseParser.cs`).
  - Split `MeshRenderSystem.cs` into `src/FortnitePorting.Rendering/Systems/MeshRender/` (`MeshRenderSystem.cs`, `MeshRenderSystem.Hlod.cs`, `MeshRenderSystem.Mdi.cs`, `MeshRenderSystem.Water.cs`, `MeshRenderSystem.InspectAndDebug.cs`).
  - Split `ModelPreviewWindowModel.cs` into `src/FortnitePorting/WindowModels/ModelPreview/` (`ModelPreviewWindowModel.cs`, `ModelPreviewWindowModel.Terrain.cs`, `ModelPreviewWindowModel.FarmTextures.cs`, `ModelPreviewWindowModel.Scatter.cs`, `ModelPreviewWindowModel.WorldStreaming.cs`, `ModelPreviewWindowModel.AtmosphereAndUi.cs`, `ModelPreviewWindowModel.CharacterAndAnimation.cs`).
  - Split `SelfTestRunner` into `src/FortnitePorting/Services/SelfTest/` (`SelfTestRunner.cs`, `SelfTestRunner.ScopedDispatcher.cs`, `SelfTestRunner.PakCatalogAndSearch.cs`, `SelfTestRunner.AssetRender.cs`, `SelfTestRunner.PerfBench.cs`, `SelfTestRunner.WorldAudits.cs`, `SelfTestRunner.LegacyAudits.cs`).
- **Modular, token-efficient documentation (`FortnitePorting/docs/`):**
  - Added 1-page master router `docs/INDEX.md` and updated `docs/CODEBASE_MAP.md` to the new split module layout.
  - Added 5 focused architecture docs under `docs/codebase/` (`ARCHITECTURE.md`, `RENDER_PIPELINE.md`, `MATERIALS_AND_SHADERS.md`, `WORLD_AND_TERRAIN.md`, `DEBUG_AND_TOOLS.md`).
  - Added 7 focused Fortnite VFS atlas docs under `docs/game-files/` (`INDEX.md`, `maps-and-world.md`, `cosmetics-and-characters.md`, `lobby-and-ui.md`, `gameplay-items-weapons.md`, `vfx-materials-audio.md`, `gamefeatures-plugins.md`) grounded in a live scan of `3,069,085` VFS files and `1,331` GameFeature plugins.
- **Reusable Debug, Asset Inspection & Performance Toolbelt (`scripts/` + CLI `--test-scope=...`):**
  - Added 4 new CLI scopes: `pak-catalog`, `pak-search`, `asset-render` (standalone & world-pos snapshot captures), and `perf-bench` (6-scenario uncapped GPU benchmark with JSON baseline regression diffing).
  - Upgraded `asset-inspect` to dump `UDataTable` rows, `UNiagaraSystem` emitters/renderers, `UTexture2D`, and `USkeletalMesh`, and removed hardcoded test output paths (`--test-out=`).
  - Added 7 portable PowerShell wrappers in `../scripts/` (`build-release.ps1`, `backup-source.ps1`, `update-pak-catalog.ps1`, `find-asset.ps1`, `inspect-assets.ps1`, `test-asset.ps1`, `perf-bench.ps1`).
  - Fixed `perf-bench` FPS cap lookup (`TargetFpsMode == 3` Unlimited FPS instead of falling back to `Mode 6` = 144 FPS cap), `asset-render` camera yaw convention (`Atan2(dir.Z, dir.X)`), UI-thread `InitializeContext()` dispatch, and added `IsLoading` wait after `LoadScene`.
- **Workspace cleanup:**
  - Consolidated 14 duplicate legacy backups from `FortnitePorting/backups/` into `../backups/_legacy_v4.1_to_v4.2.8/`.
  - Archived 178 loose root files from `TestOutput/` into `TestOutput/_archive_legacy/` and refreshed the root workspace `README.md`.

## [4.2.29] - 2026-12-25

### Universal Inland Underwater Overlay, WPO Overhaul + Visualizer, Real Cooked Scatter LODs, Two-Sided Opaque MDI, Blue Fence Tarp Fix & Dirt-Road End Feathering
- **Universal Underwater Overlay across ALL water bodies (`WaterRenderer.cs`, `Scene.cs`, `MeshRenderSystem.cs`, `SceneFramebuffer.cs`, `fxaa.frag`):**
  - Retained compact local water mesh geometry for O(1) AABB reject + exact 2D XZ barycentric surface height sampling (`TrySampleSurfaceY`), checked alongside static water meshes (`_waterStaticRenderers`) and ocean level every frame (`Scene.ActiveWaterSurfaceY`, `ActiveUnderwaterDepth`, `ActiveUnderwaterIsSlurp`).
  - Submerged cameras in elevated inland rivers, lakes, pools, and glowing Slurp rivers (`SurfY=22.72 m`, `ActiveDepth=1.35 m`, `ActiveSlurp=True`) now get full underwater overlay, strong radial vignette, Beer-Lambert depth fog, and animated world-space Voronoi caustics (`0.00 ms` above water).
- **WPO Overhaul — OFF by default, Separate Toggles, Distance Culling & WPO Visualizer (`RenderSettings.cs`, `BindlessTextureManager.cs`, `Material.cs`, `TerrainFoliageRenderer.cs`, `GroundScatterRenderer.cs`, `StaticMeshRenderer.cs`, `MeshRenderSystem.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`, 12 shaders):**
  - Disabled Foliage WPO (`EnableFoliageWpo = false`) and Tree Canopy WPO (`EnableTreeWpo = false`) by default (`0 ALU` when off or beyond `WpoMaxDistance = 90 m`, slider `20–260 m`).
  - Audited and enabled `CanUseTreeWpo` (`emissivePad.y` bit 24) across all tree canopy/bush/foliage species on `Vega_Terrain` (`69+` unique canopy materials, `50` bark/trunk materials excluded, VFX/tarps/fences/buildings excluded) with bit-identical `invariant gl_Position` wind math across color, masked Z-prepass, and masked shadow shaders.
  - Added **`ERenderViewMode.WpoDebug = 16` (`WPO Distance (Green / Red)`)**: bright green = WPO active (`< WpoMaxDistance`), red = WPO culled (`>= WpoMaxDistance`), dark neutral grey = static geometry.
- **Real cooked UE5 Scatter LOD pairs + Longer Switch Distances + Field Occlusion (`GroundScatterRenderer.cs`, `ground_scatter.frag`, `MeshRenderSystem.cs`, `ModelPreviewWindowModel.cs`):**
  - Deleted procedural `UV=(0..1)` crossed-card `LOD1` (which broke `SM_Hermes_Wildflower_A_A` `V=[0.01..0.50]` into blocky atlas squares >14 m and mismatched `LOD0`/`LOD1` wheat brightness).
  - Extracted real cooked UE5 LOD pairs (`TryExtractScatterMeshPair`): `Wheat` (`L1=177t -> L2=84t` at `58 m`/`78 m`), `Wildflowers` (`L1=173t -> L2=51t` at `34 m`/`48 m`), `FallenLeaves` (`L0=115t -> L1=63t` at `34 m`), `Gravel/Sand` (`L1=268t -> L2=134t` at `24 m`) + upward-blended thin-blade shading normal (`mix(N, up, 0.42)`) and warm `LayerTint=(1.06, 1.02, 0.96)` (`FoliageMs=0.03 ms`, `DrawMs=0.07 ms`).
  - Fixed `BuildFoliageOcclusionGridSnapshot()`: excluded tall overhanging farm equipment (`Harvester`, `Irrigator`, `Sprinkler`, `Windmill`, `Sign`, `Arch`, `Gate`, `Banner`) so `Asteria_Farm_AutomatedHarvester_A_C` no longer carves an empty yellow rectangle in wheat fields, and re-enabled occlusion for raised `DirtMound`/`PepperPuzzle_Mound` (even when `IsTerrainRock=true`) so wheat stops poking through soil heaps.
- **Two-Sided Opaque MDI bucket + SlurpFalls Waterfall Arch verification (`Material.cs`, `MeshRenderSystem.cs`):**
  - Added dedicated `_mdiOpaqueTwoSidedCmds` bucket (`GL.Disable(EnableCap.CullFace)` in both Z-prepass & Opaque Color pass) and marked `IsHlodFlatten` (`BaseFlattenMaterial*`) two-sided; verified both `HLOD-only` and `L0-loaded` SlurpFalls waterfall views (confirming the full enclosed secret vault behind the waterfall when SlurpFalls `MainGrid_L0` cells are loaded).
- **Fixed Neon Purple Chain-Link Tarp Fences (`MaterialCache.cs`, `ExportContext.Unreal.cs`, `Material.cs`):**
  - Gated legacy `TD.TintColor` (`#FFB0F3` artist placeholder on `TD_ChainLink_Fence_A/B`) on `P_FN_Base_2022` materials by real UE5 `SFX Layers (Tint)` switch (`HasSfxTint`).
  - Prevented parent Blueprint `TextureData` propagation onto SCS cloth/tarp/banner child components (`TarpMesh_GEN_VARIABLE`) and honored `Modulate Base Color` + `Base Color Multiplier` on `S_ChainLink_Tarp`, restoring authentic blue tarps (`(0.37, 0.79, 1.00)`) and galvanized grey chain-link fences.
- **Dirt-Road End Feathering & Asphalt Overlap Separation (`Material.cs`, `BindlessTextureManager.cs`, `shader_mdi.frag`, `ModelPreviewWindowModel.cs`):**
  - Packed `DirtPathEndMode` (`emissivePad.y` bits `25..26`) from real UE5 `IsEnd` / `InvertEnd` switches (`M_DirtPath_Vega_End`, `_End_Inverted`) for smooth organic end-cap feathering, and widened spline separation (`asphalt +0.38 m` vs `dirtPath +0.12 m`) so dirt triangles never poke through asphalt roads.

## [4.2.28] - 2026-12-25

### Unified Colored 3D Wheat, Underwater Overhaul, Waterfall Tunnel Water Fix, Real Soil DirtMounds, Z-Prepass Foliage & Overdraw Parity
- **Unified per-bed colored 3D wheat across yellow, red, orange & green farm beds (`GroundScatterRenderer.cs`, `ground_scatter.frag`, `ModelPreviewWindowModel.cs`, `MeshRenderSystem.cs`):**
  - Replaced `RedCrops`/`GreenCrops` (`SM_Vega_Grass_ScatterPepper_B/_C`) with ONE unified `Wheat` layer (`SM_Vega_Grass_Wheat_A_A`, `MaxDistance=240m`, `maxCap=68k`, `maxPerTri=52`, 3-plane 60° star-sheaf `LOD1`), tinted per instance from cleaned `FlowerColorProjection_Ch8` + `T_Vega_BiomeC_FieldGuide_512` (sRGB LUT + `90%` chroma normalization + `1.72×` sky ambient lift).
  - Exact `landscape.frag` `gravelPathCut` parity eliminates gravel-path leaks; `4-connected BFS` bed unification in `CreateCleanedFieldGuideTexture` eliminates wavy horizontal bed seams; circular yellow wheat field renders hole-free.
  - Added `2-tier` scatter LOD (`LOD0 -> 6-tri star-sheaf LOD1` at `22m`/`32m`), cutting wheat draw cost to **`FoliageTris=155,038` (`FoliageMs=0.04ms`, `DrawMs=0.10ms`)** vs `2.12–3.66M` tris previously.
- **Clean, optimized underwater overhaul (`SceneFramebuffer.cs`, `fxaa.frag`, `water.frag`):**
  - Added `uInvViewProj` + `uWaterLevel` uniforms (only computed when submerged) for exact world-space position reconstruction (`clipP * uInvViewProj`).
  - Replaced screen-space vertical stripes with clean blue-turquoise underwater overlay, stronger smooth radial navy vignette, true exponential underwater distance fog (bright Snell's window preserved above surface), and dual-layer animated **world-space Voronoi seabed caustics** locked onto submerged sand/terrain/rocks (`0.00ms` cost above water).
  - Smoothed `water.frag` underwater surface looking up (`evaluateUe5SkyColor`, cleaner Snell's window transition, subtle ripple glint).
- **Fixed waterfall tunnel pitch-black HLOD river floor (`Material.cs`, `BindlessTextureManager.cs`, `shader_mdi_opaque.frag`):**
  - Flagged `BaseFlattenMaterial*` proxies via `IsHlodFlatten` (`emissivePad.x` bit 7) and restored opaque black-baked `SingleLayerWater` horizontal faces (`rawMax < 0.088`, `N.y > 0.60`) into animated reflective river water with matched roughness/specular and soft shadow fill.
- **Fixed `DirtMound`, `MI_Camper`, `CompiledSectionMIC_3` snow, Z-prepass foliage, SSAO exemption & camera-turn shadows:**
  - Predecoded real soil diffuse+normal (`T_Hermes_ForestFloor_A_D`/`_N`) inside `LoadDeferredWorldMaterialsAsync` before deferred material compilation (plus `PackageTextureLoader` fallback and warm earthy brown tint) so `DirtMound` / `DirtMound_Darker` render textured soil instead of flat untextured brown/purple.
  - Restored `MI_Camper` (`BG Diffuse Texture` -> `T_Camper_D 512x512`) and `CompiledSectionMIC_3` snow via world-space `uRvtMap` snow mask; verified visually with dedicated audit shots (`v4228_rv_camper.jpg`, `v4228_snow_compiled_section.jpg`).
  - Added real `invariant gl_Position` Z-prepass (`foliage_zprepass.frag`, `ground_scatter_zprepass.frag`) for `Smart Foliage Overdraw Reduction`, fixed Overdraw parity across `GroundScatter` / `foliage_alpha` / `NiagaraBillboard` (**`DeltaR = -62.87`** Raw → Effective), disabled SSAO on all vegetation/crop materials when `EnableFoliageAmbientOcclusion == false`, and relaxed CSM shadow-turn thresholds (`12×18°` sweep: `4` rebuilds, `P50=28.4ms`, `P99=29.4ms`).
- **Reusable targeted inspection & `v4226-audit` improvements (`SelfTestRunner.ScopedTests.cs`, `MeshRenderSystem.cs`, `scripts/inspect-assets.ps1`):**
  - Fixed `":0.1"` C# format bug → `":0.0"`, added `Pos`/`Rot` to `Inspect (I)` clipboard output, added `requiredCellTokens` & auto shallow-seabed underwater camera placement, and synced `vm.WireframeUseCulling` alongside `s.WireframeUseCulling` in overdraw audits.

## [4.2.27] - 2026-12-25

### Close-Up Scatter, FieldGuide/FlowerColorProj Fixes, Center-Rectangle VFX Fix, Post-Process Upgrades, ScatterPepper Crops & Underwater Surface
- **Fixed centered yellow/white rectangle bug permanently (`NiagaraBillboardRenderer.cs`):**
  - `ShaderProgram.GetOrCreate("niagara_billboard")` was called without `.Generate(); .Link();`, leaving `_handle = 0` so OpenGL drew instanced `QuadVerts = [-0.5, 0.5]` untransformed right in the center of the viewport (`25%–75%` X/Y). Calling `Generate()`/`Link()` eliminated the rectangle across all 28 `2204×1268` captures.
- **Fixed Niagara VFX emitters disappearing after terrain load (`MeshRenderSystem.cs`, `ExportContext.Unreal.cs`, `NiagaraBillboardRenderer.cs`, `ModelPreviewWindowModel.cs`, `shader_mdi.frag`, `shader.frag`):**
  - Removed erroneous `_vfxBillboards.ReleaseAll()` from `RebuildRenderList()` (kept only in `ReleaseMemory()` / `ClearCaches`).
  - Added SCS/ICH/template traversal & `IsLikelyVfxActorName` extraction before early actor skipping, raising `Vega_Terrain` VFX stats from `0` -> **`Emitters=12 Particles=144 Batches=3`**.
  - Added soft-particle `uSceneDepthTex` fade, atmosphere fog on alpha sprites, alpha-before-additive sorting, and `uIsUnlit` / additive VFX parity fixes.
- **Eliminated field mosaic swirls, 4 green/brown diamond holes & path leaks (`ModelPreviewWindowModel.cs`, `landscape.frag`):**
  - Fixed `T_Vega_BiomeC_FieldGuide_512` `G` axis encoding (`[0, π]` instead of `[0, 2π]`), switched to `texelFetch`, centered furrows on each bed's own `BA` center UV, and added CPU `CreateCleanedFieldGuideTexture` to flood clean directions over baked ridge pixels.
  - Added CPU `CreateCleanedFarmColorProjTexture` (3-pass morphological hole closing + DXT1 dark-bleed repair + `ClampToEdge`/`Linear`/`MaxLevel=0`) repairing interior `(0,0,0)` holes in `FlowerColorProjection_Ch8` with zero extra shader taps — removing all 4 green diamonds and their dark-brown bilinear outlines.
  - Tightened farm bed edges with `gravelPathCut = 1 - smoothstep(0.16, 0.44, baseW.y - wSampleMeta.x * 1.15)` (so `Gravel` paths stay spotless without hollowing out field interiors where `Asphalt_LayerInfo` sits over `Gravel`).
- **Close-up graphical detail & real `LGT_*` `GroundScatterRenderer` (`GroundScatterRenderer.cs`, `ground_scatter.vert/frag`, `ModelPreviewWindowModel.cs`):**
  - Upgraded core terrain textures to native `2048px` with lossless per-pixel GPU `uTileWeightArray` (`unit 25`), `T_Vega_CropDetail_256` (`unit 26`), and `T_Vega_Wheat_A_N` (`unit 27`).
  - Instanced real Fortnite scatter layers (`GravelPebbles=242,503`, `SandPebbles=221,710`, `Wildflowers=164,244`, `Wheat=47,359`, `FallenLeaves=1,414`), including denser **full-bed golden wheat** (`4.20/m²`, `maxPerTri=64`, `maxCap=56k`, `MaxDistance=135m`) matching real Chapter 8 `Ponto Picante` references.
- **Restored real pepper farm crops & soil RVT blend (`ExportContext.Unreal.cs`, `ModelPreviewWindowModel.cs`, `Material.cs`, `shader_mdi_opaque.frag`):**
  - Removed `meshes.Count == 0` guard for `UInstancedStaticMeshComponent` inside `BlueprintCreatedComponents` and exempted `ScatterPepper`/`CropRow`/`PepperFarm`/`PepperPuzzle`/`Wheat_A` from `IsGroundFoliageMesh` (**`ScatterPepperActors=89`**).
  - Added `uAllowRvt == 10` (`doSoilRvt`) to softly blend tilled crop mounds into `uRvtMap`.
- **Lightweight atmosphere & post-process defaults (`RenderSettings.cs`, `AtmosphereUbo.cs`, `SceneFramebuffer.cs`, `common_atmosphere.glsl`, `fxaa.frag`, `ModelPreviewWindow.axaml`):**
  - Applied user defaults (`AO=2.00`, `FoliageAO=False`, `Fog=3.50`, `Mist=2.50`, `GroundMist=0.45`, `Rim=0.55`, `Clouds=1.80`, `Weather=Partly Cloudy`, `Shadows=560 m`, `Post=True`, `Bloom=0.22@0.94`, `Streaks=0.14`, `GodRays=0.38`, `Vignette=0.18`).
  - Added `AtmosphereUbo` slot `61` (`groundMistStrength`), radial jittered God Rays in both `Performance` and `Volumetric` modes, subtle Vignette, brighter billowing `LowCloudCover` / `LowCloudUnderFog` behind `MegaWall`, and **underwater Snell's Window + total internal reflection** in `water.frag`.
- **Saved Chapter 8 reference screenshots & expanded `v4226-audit` (`docs/references/chapter8_vega/`, `SelfTestRunner.ScopedTests.cs`):**
  - Saved 8 real-game reference screenshots and added Battle Bus, golden wheat + silos, `MegaWall` frontal compare, and underwater up/down captures.

## [4.2.26] - 2026-12-23

### Calibrated Farm Alignment, `b/r` Crop Filtering, Ocean Cloud-Seam Fix, HolidayTree & Ornaments Fix, HLOD 1.12×, 505m/15m Defaults & Render Optimizations
- **Calibrated `Vega_Terrain` minimap alignment & added `--test-scope=farm-align` (`ModelPreviewWindowModel.cs`, `MapViewModel.cs`, `SelfTestRunner.ScopedTests.cs`):**
  - Published `Vega_Terrain` API metadata (`MapInfo`) carried copy-pasted `Hera_V2` numbers `(0.0146, -80, 0)`, shifting farm colors off the beds (`37.6%` recall / `22.8%` bleed).
  - Built reusable `--test-scope=farm-align` + `align_farm.py` optimizer to dump real `ALandscapeProxy` weights and `Apollo_Terrain_Minimap`, proving exact alignment **`(scale=0.013580, xOff=-122.0, yOff=-2.0)`** (`85.7%` recall, `3.6%` bleed, `83.4%` coastline match).
- **Replaced minimap crop guessing with 100% real UE5 game textures (`Scene.cs`, `ModelPreviewWindowModel.cs`, `StaticMeshRenderer.cs`, `Texture.cs`, `landscape.frag`):**
  - `--test-scope=farm-pak-audit` uncovered Epic's real farmland assets referenced directly by `MI_Vega_LS_FarmLandPaint`: **`FlowerColorProjection_Ch8`** (`256×256` linear RGB, bound on `TextureUnit 22`), **`T_Vega_BiomeC_FieldGuide_512`** (`R=SDF`, `G=axis angle`, bound on `TextureUnit 23` with exact `MF_Vega_BiomeC_CropPattern` `CenterCM=(-85120, 13568)` & `SizeCM=(68480, 68480)`), and **`T_Vega_Wheat_A_D`** (`TextureUnit 24`).
  - Expanded `Texture._boundTextureHandles` from `24` → `32` so units `22/23/24` bind cleanly.
  - Inside `T_Vega_BiomeC_FieldGuide_512` SDF (`fgSdf == 0` on real asphalt roads!), every `Asphalt_LayerInfo` bed (all red chili plots, orange pepper strips, golden wheat ovals, AND every eastern green/olive plot!) plus the 2 vertical `Mud_LayerInfo` pepper rows receive exact game colors (`pow(1/2.2)` from linear `FlowerColorProjection_Ch8` + olive fallback just past its right edge), real `T_Vega_Wheat_A_D` relief, and nearest-`texelFetch` neighbor-checked field-angle furrows (`0%` grey holes, `0%` leaks, `0%` Voronoi seam moiré).
- **Fixed pitch-black `BP_Winterfest_HolidayTree_A_Llama` & tinted ornaments (`Material.cs`, `MaterialCache.cs`, `StaticMeshRenderer.cs`):**
  - Excluded pre-colored `Ornament` materials (`MI_Hermes_HolidayTree_Ornaments_B_F`) from `GetOrCreateWithCustomColor` CPD tinting so ornaments remain `tint=(1.000, 1.000, 1.000)`.
  - Lifted crushed-dark pre-colored foliage textures (`AverageSrgbLuma < 0.24`, e.g. `T_Hermes_HolidayTree_Leaf_D` `0.142` sRGB) toward `0.33` sRGB (cap `2.45×`: `(2.319, 2.226, 1.809)` non-snow, `(2.041, 2.203, 2.319)` snow), and prevented `SyncImpostorTintFromLeafSlot` from copying `> 1.05×` dark-texture lifts or `Ornament` tints onto normally exposed octahedral impostors.
- **Fixed ocean cloud-reflection horizontal seam (`water.frag`):**
  - Added smooth `cloudFade = 1.0 - smoothstep(380.0, 620.0, camDist)` and removed the discrete `uWaterLodTier < 2` cutoff inside `sampleWaterSkyReflection` so LOD tile boundaries never slice white cloud reflections across the water.
- **Dimmed HLOD building boost (`shader_mdi_opaque.frag`, `Material.cs`):**
  - Reduced non-tree/non-road/non-rock/non-grass/non-glass HLOD proxy brightness from `1.68×` → **`1.12×`** (`~0.67×`), keeping `SM_MegaWall_Wall_Top_A_A` matched identically (`C/R ~ 1.000`) to neighboring `HLOD_5`/`HLOD_19`.
- **Updated HLOD defaults (`ModelPreviewWindowModel.cs`, `RenderSettings.cs`, `ModelPreviewWindow.axaml`, `MeshRenderSystem.cs`, `SelfTestRunner.cs`):**
  - Set default `HLOD Switch Distance` to **`505 m`** and default `HLOD Small Size Tolerance` to **`15.0 m`**.
- **Resilient AES key fallback during API `502` outages (`CUE4ParseService.cs`, `MapViewModel.cs`):**
  - Added fallback chain: `api.fortniteporting.app` → `fortnite-api.com/v2/aes` → local atomic `aes_keys_cache.json`, plus null guard on `mapResponse?.Entries`.
- **Shader, SSR, water & foliage performance optimizations (`water.frag`, `landscape.frag`, `fxaa.frag`, `TerrainFoliageRenderer.cs`, `MeshRenderSystem.cs`):**
  - `water.frag`: horizon/distance early-outs, skipped dead refraction/caustics at LOD ≥ 2 / deep / sky depth, and linear clip-space SSR raymarch (`2` mat4 muls vs `14`, division-free `invZ` binary search).
  - `landscape.frag`: `cliffGuaranteed` early-out skipping ground noise & biome atlas taps, triplanar `textureGrad` + `triW > 0.02` + distant single-axis fallback, hoisted `uViewMode == 5` UV checker, deferred `pow(2.2)` past debug returns, and guarded GGX specular behind `uEnableCelShading == 0 && NdotL > 0.001`.
  - `fxaa.frag`: guarded depth/AO alpha taps and computed `sunFade` before the 12-tap god-ray loop.
  - `TerrainFoliageRenderer.cs`: coalesced per-tile indirect draws into **1 `GL.BufferSubData`/frame** with a `512 KB` 4-frame ring buffer and removed unused `_foliageFrameCmdOffset` (`CS0414`).
  - `MeshRenderSystem.cs`: deferred SSR snapshot past 3D grass and `_gridRenderer` sky dome when `ShowWater && EnableWaterSsr` (single accurate blit/frame), skipped SSR copy for plain `IsSplineRoad`, aligned `CullShadows` `minRadius`, guarded `_lastVisibleSnapshot` behind Inspect/`VfxDebug`, reused cached `view`/`proj`, and eliminated triple `_waterStaticRenderers` iteration.
- **Updated `--test-scope=v4226-audit` (`SelfTestRunner.ScopedTests.cs`, `MeshRenderSystem.cs`):**
  - Captures `farm_overview_before`, `farm_close_before`, exact user camera `farm_user_mode1` / `farm_user_mode3`, and `holiday_tree_compare` (with `"Street"` filtered from nearest-tree reference lookup), plus logs `POST_LOAD_LANDSCAPE_LAYERS`, `MAPINFO`, `TERRAIN_COLORS`, and `RVT_PARAMS`.

## [4.2.25] - 2026-12-21

### Road Depth Priority, MegaWall Tan Match, HLOD 1.68× Brightness, CypressTree Lift, Yellow/Red Farmland Fields & Calm BreakableGlass
- **Fixed spline road terrain poking & crossroad priority (`ModelPreviewWindowModel.cs`):**
  - Elevated `USplineMeshComponent` roads cleanly above terrain (`+0.20 m` for dirt/fade paths, `+0.34 m` for paved asphalt roads) without clip-space Z bias, so snow/gravel stops poking through and asphalt always wins depth over intersecting `M_DirtPath` / `TwoLane_Fade` roads without drawing over buildings.
- **Matched `SM_MegaWall_Wall_Top_A_A` to neighboring `HLOD_5`/`HLOD_19` (`Material.cs`):**
  - Replaced cool grey `TintColorA` with warm sandy tan (`0.705, 0.615, 0.554`, matching `TD_MegaWall_Trim_A_B` `TintColorB` after the shared `1.68×` HLOD boost), forced `IsMatteNaturalSurface = true`, `ScalarMetallic = 0.0`, `ScalarRoughness = 0.88`, and switched `SpecularMaskLayout = 1 → 3` so `T_MegaWall_Trim_A_A_S` specular `R` is no longer read as `AO = 0.22`.
- **Brightened HLOD buildings another `1.4×` (`shader_mdi_opaque.frag`):**
  - Increased non-tree, non-road, non-rock, non-grass, non-glass opaque HLOD proxy boost from `1.20×` → **`1.68×`** (`1.20 × 1.40`).
- **Fixed dark `BP_Vega_CypressTree_D_A_C` & impostor (`Material.cs`):**
  - Lifted `CypressTree` / `Vega_Cypress` grayscale foliage & impostor tint from `(0.38, 0.72, 0.28)` → **`(0.47, 0.79, 0.34)`** to match neighboring oak trees.
- **Restored golden-yellow & terracotta-red farmland fields (`landscape.frag`):**
  - Extended `farmlandMask` blending to include `colGravel` inside strong farmland cores (`smoothstep(0.30, 0.78, farmlandMask) * 0.65`) and replaced Voronoi edge-distance `camoMacro.y` with balanced `camoMacro.x + n0` so fields show distinct yellow (`0.86, 0.68, 0.20`) and red (`0.70, 0.28, 0.16`) patches instead of dull grey gravel or solid red.
- **Fixed blinding white `MI_BreakableGlass_XLCity` (`Material.cs`, `shader_mdi_opaque.frag`, `shader_mdi.frag`, `shader.frag`):**
  - Read real UE5 `Mobile Color` (`0.151, 0.237, 0.286` → sRGB `0.423, 0.519, 0.567`) into `glassTintVec` instead of hardcoded near-white `(0.76, 0.87, 0.95)`, raised `AlphaCutoff` to `0.34`, and toned down specular/sky reflection strength across all three paired glass shaders (`shader_mdi_opaque.frag`, `shader_mdi.frag`, `shader.frag`).
- **Added `--test-scope=v4225-audit` (`SelfTestRunner.ScopedTests.cs`, `MeshRenderSystem.cs`):**
  - Captures `farm_road_lit`, `snow_dirt_lit`, `wall_lit`, `wall_unlit`, and `cypress_lit` plus standalone `MI_BreakableGlass_XLCity` material verification.

## [4.2.24] - 2026-12-21

### Cloud Sea Fix, MegaWall Tint Match, DirtPath/TwoLane_Fade Blending, HLOD 1.2× Brightness, Extended Cliff/Conifer Ranges & Half-Res Water SSR
- **Fixed vanishing cloud sea behind MegaWall & added solid opaque under-fog floor (`MeshRenderSystem.cs`, `Material.cs`, `shader_mdi.frag`, `shader_mdi_opaque.frag`):**
  - `v4224-audit` revealed `SM_LowCloudCover_Vega` (`MI_LowCloudCover_Vega_V2`) and `SM_LowCloudUnderFog_Valley` (`MI_LowCloudUnderFog_Vega`) cook with a **`0.5 m` bounding radius**, causing `IsLargeFogOrCloud` (`radius < 60f`) to return `false` and AVX2 frustum culling to drop the entire 10 km cloud sea at `Z=39.5`!
  - Removed the `60 m` guard for `LowCloud`/`ContinentalCloud` so both always receive `FLAG_SKIP_FRUSTUM`, stay persistent (`neverCull=True`), and removed the `distSoft` close-range vanish fade in `shader_mdi.frag`.
  - Kept `MI_LowCloudUnderFog_Vega` **opaque** (`BLEND_Opaque`, matching real UE5 `M_LowCloudUnderFog`) with a dense `AtmosphereUbo`-aware fog-sea shader in `shader_mdi_opaque.frag` so you can never see through the bottom of the cloud sea.
- **Matched `SM_MegaWall_Wall_Top_A_A` to `StaticMesh_LargeIndestructible_HLOD_19` / `_HLOD_5` (`Material.cs`):**
  - Applied authentic `TD_MegaWall_Trim_A_B` / `A_C` `TintColorA Col(161,152,149,255)` with `TintAllLayers = true` when `M_4Layer_Vega_MegaWall` (`MI_MegaWall_Master_3Layer` / `MI_MegaWall_Pillar_*`) ships without per-instance `TextureData`.
- **Soft `M_DirtPath` & `MI_Vega_Roads_TwoLane_Fade` blending + no road HLOD↔LOD gaps (`Material.cs`, `MeshRenderSystem.cs`, `shader_mdi.frag`):**
  - Added `M_DirtPath` handling inside `Material(UMaterial)` (all 22 `M_DirtPath` spline meshes previously missed `IsSplineRoad`/`IsTranslucent` and rendered as sharp opaque brown strips).
  - Preserved `IsSplineRoad`/`IsTranslucent` on `MI_Vega_Roads_TwoLane_Fade` (`4` transition pieces) instead of resetting them inside the asphalt compositor block.
  - Added organic edge noise, softer lateral feathering (`0..0.24`), and gentle longitudinal end-feathering in `shader_mdi.frag`, raised translucent spline road distance cull from `115 m` → `480 m`, and kept loaded detail spline roads persistent past HLOD cell switches.
- **Brightened non-tree, non-road building HLODs `1.2×` (`shader_mdi_opaque.frag`):**
  - Applied `diffuseSample *= 1.20` strictly to `hlodTier > 0u` opaque proxies excluding roads (`bit 29`), rocks/cliffs (`uAllowRvt 1/4`), grass (`7/8/9`), glass, and fog sheets.
- **Extended view distances (`MeshRenderSystem.cs`, `lib.rs`):**
  - Tagged `SM_Vega_Cliff_Medium_A_A` (`92` meshes, `15..55 m`) and `SM_Vega_Cliff_Large_A_A` (`295` meshes, `11..91 m`) HLODs as `FlagStructural` regardless of radius.
  - Lowered tall impostor tree boost threshold (`14.0` → **`9.5 m`**) and boosted `SM_BorealConifer_PineTree_Bake` (`10.5..28.9 m`) + its impostor `2.75×` (`8.35×` total `base_td`, `2.75×` `eff_min_d` in `Smart Impostor Size Culling`).
- **Heavy Water & Foliage optimizations (`SceneFramebuffer.cs`, `water.frag`, `shader.frag`, `WaterRenderer.cs`, `MeshRenderSystem.cs`):**
  - Switched SSR color+depth copy FBO to **half resolution** (`Width/2 × Height/2`, `4×` less blit bandwidth, VRAM, and L2 cache traffic).
  - Cut SSR raymarch from `24+4` → **`12+2` steps** (`camDist < 240 m` ocean / `< 220 m` static water; skip on `WaterLodTier >= 2` and vertical waterfalls).
  - Skipped per-pixel cumulus cloud FBM reflections on distant water (`WaterLodTier >= 2 || camDist > 550 m`), skipped `CopyOpaqueToSsrTextures()` when nearest visible water `>= 600 m`, and culled tiny far ponds (`r < 14 m && d > 480–520 m`).
  - Replaced `Texture.ResetUnitBindCache()` in `WaterRenderer.EndWaterPass()` with targeted `InvalidateUnit(0..3)` and tightened 3D grass `LodDist` (`18→14 m` smart, `32→22 m` default).
- **UI alignment fix (`ModelPreviewWindow.axaml`):**
  - Vertically centered `Smart Impostor Size Culling` label and `ToggleSwitch` on the same horizontal row.
- **Added `--test-scope=v4224-audit`** (`SelfTestRunner.ScopedTests.cs`, `MeshRenderSystem.DumpV4224SceneAudit`).
- **Fixed GLSL compile bug caught by benchmark:** moved `texturesOn` check to `uUseTextures != 0` in `shader_mdi_opaque.frag:280` (restoring `62` MDI draw calls instead of `1,433` legacy fallback).

## [4.2.23] - 2026-12-21

### Authentic 4-Stripe Asphalt Roads, Brighter Slope-Aligned 3D Grass, Mipmap/Texture Bandwidth & 3× Scaling Optimizations
- **Fixed `AsphaltRoad1_rgb` stripe proportions (`Material.cs`):**
  - Channel dump (`AsphaltRoad1_G.jpg` / `R.jpg` / `B.jpg`) confirmed UE5 encodes **all 4 road stripes** (outer white edge lines + thin double yellow center lines) in **`G`**, the yellow-vs-white color selector band in **`R`**, and asphalt/tire-track wear in **`B`**.
  - Updated `asphalt_comp_v2` compositor (`1024 px`, single shared cached texture) to `lerp(col, lerp(EdgeLine, CenterLine, smooth(R)), smooth(G))`, matching the real Fortnite HLOD road cleanly (`load1_road_close.jpg`).
- **Brightened 3D grass (~`1.5×` global) & aligned tufts to terrain slope (`TerrainFoliageRenderer.cs`, `foliage.vert`, `foliage.frag`, `foliage_alpha.frag`):**
  - Repurposed the unused 4-byte `FoliageInstance.Pad` slot as `uint PackedSlope` (`sbyte nx, nz` at attrib `7`, **`0` extra bytes VRAM**!) and tilted tufts `65%` along the terrain normal via an orthonormal basis `(rotRight, terrainUp, rotFwd)` (`load1_grass_slope.jpg`).
  - Lifted grass lighting globally across all biomes (`baked.rgb` `0.96..1.24`, `rootAo` `0.92..1.16`, `sunColor * 1.48`, `skyAmbient * 1.52`, `foliageSss * 1.35`) in both `foliage.frag` and `foliage_alpha.frag`.
  - Reset static `_foliageOpaqueShader`/`_foliageAlphaShader` inside `ResetSharedResources()` for cross-context reload safety.
- **Mipmap, texture bandwidth & anisotropy optimizations (`shader_mdi_opaque.frag`, `shader_mdi.frag`, `Texture2D.cs`, `TextureCache.cs`):**
  - Upgraded `farLod` to skip **both** `normal` **and** `specular`/ORM fetches on distant/small meshes (`>340 m`, `sizeTier>=2 >110 m`, `sizeTier==1 >180 m` opaque; `>260 m` masked non-impostors) — `-66%` texture reads in distance.
  - Added `sampleHandleWithMipBias` with `+1.0` extra mip bias on `normal`/`specular` maps in world scenes and slightly stronger world `g_mipBias` (`18..180 m`, `* 2.5` + `sizeTier`), keeping opaque HLODs crisp at `-10.0`.
  - Tagged `Texture2D.IsNonDiffuse` in `TextureCache.UploadToGpu`; smart anisotropy keeps `8×` on diffuse `>=512 px` and drops to `2×` on non-diffuse & smaller textures.
- **3× object / 2× map CPU/GPU scaling (`MeshRenderSystem.cs`, `lib.rs`, `fxaa.frag`):**
  - Replaced `O(N log N)` comparison sort in `SortMdiListFrontToBack` with an **`O(N)` 64-bin logarithmic counting sort** (zero comparisons).
  - Skipped tiny shadow casters in `ExecuteShadowBatchesMdi` (`r < 0.85 m` Cascade 0, `r < 4.0 m` Cascade 1).
  - Raised `Balanced` distant pixel-size culling floor (`1.6 px @ 180 m` → **`2.2 px @ 140 m`** for non-structural clutter only) in `lib.rs` (DLL rebuilt for `v4.2.23`).
  - Tightened SSAO in `fxaa.frag` (`18..72 m`, `4`/`2` taps, skip foliage alpha reads beyond `42 m`).
- **Measured `Vega_Terrain` (`v4.2.22` → `v4.2.23`, `v4221-audit`):**
  - `0_GroundCity_Terr_Grass_Shad`: `685.9` → **`713.8 FPS`** (`+4.1%`), `1% low`: `399.6` → **`437.0`** (`+9.4%`), `Draw`: `0.22` → **`0.18 ms`** (`-18%`), `GPU`: `1.40` → **`1.34 ms`**.
  - `1_Cam1_Terr_Grass_Shad`: `1,027.5` → **`1,085.1 FPS`** (`+5.6%`), `1% low`: `541.4` → **`606.3`** (`+12.0%`), `GPU`: `0.88` → **`0.83 ms`**.
  - `5_Fly_Terr_Grass_Shad`: `Sh` (`×65`): `0.22` → **`0.11 ms`** (**`-50%`**), `1% low`: `285.2` → **`331.5`** (**`+16.2%`**).
  - `12_GroundCity_NoTerr_Shad`: `874.0` → **`901.1 FPS`** (`+3.1%`), `Draw`: `0.16` → **`0.13 ms`** (`-19%`).
  - `PeakRAM` Load #2: `7,056` → **`6,863 MB`** (`-193 MB`), `FailedTex=0`.
- **Version sync:** Bumped to `4.2.23` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`, and rebuilt `fortnite_viewer_native.dll` (Release).

## [4.2.22] - 2026-12-21

### Authentic Asphalt Spline Roads, Fast Window Glass, Smart Impostor Culling, MegaWall Multi-Layer Tints, Vista Matte Fix & Cross-Context Cleanup
- **Fixed spline roads drawing on top of buildings & trees (`shader_mdi.vert`):** Removed the legacy `gl_Position.z -= 0.00008 * gl_Position.w;` bias that pulled roads 5–50 m forward and broke `invariant gl_Position` parity with `zprepass_mdi.vert`.
- **Fixed spline road textures (`Material.cs`, `TextureCache.cs`):**
  - `MI_Vega_Roads_TwoLane_Straight` (`M_Vega_Roads_Base`) uses `T_Hera_Scree_A_D` only as fallback `PM_Diffuse`; real asphalt lines live in root `UMaterial` `Road Line Mask` (`AsphaltRoad1_rgb`: `R` = yellow center line, `G` = white edge lines, `B` = asphalt pavement mask) and `Road Line Normal` (`AsphaltRoad1_normal`).
  - Added `MatchesWholeToken(srcName, "Roads")`, `TwoLane`, root `UMaterial` `CMaterialParams2` extraction, and `TextureCache.GetOrCreateSynthetic(...)` to composite authentic linear-to-sRGB road textures (`CenterLine`, `EdgeLine`, `Mobile Asphalt Color 1/2`), routing opaque roads cleanly into the 1-draw-call MDI opaque pass (`load1_road_close.jpg`, `01_day_valley_wall.jpg`).
  - Fixed `"Trail"` substring false positive that previously flagged `MI_Flatbed_Trailer_02` as `IsSplineRoad = true`.
- **Optimized translucent windows & added opaque far glass fallback (`MeshRenderSystem.cs`, `BindlessTextureManager.cs`, `shader_mdi_opaque.frag`):**
  - Routed single-material `IsArchWindowGlass`, `M_FarLights`, and standard translucent props into MDI (`_translucentRenderers` dropped **`2,449` -> `5` objects**, `TransMs` **`0.12–0.27 ms` -> `0.01 ms`**) and skipped `CopyOpaqueToSsrTextures()` when only glass is present.
  - Added zero-alloc `SplitFarWindowBatches` (`lodTier = 4`, packed `emissivePad.x` bit `4`) so distant windows and `EnableTranslucentWindows = false` render as crisp opaque light-blue Early-Z glass instead of disappearing.
- **Extended `BorealConifer_PineTree_Bake` distance & added Smart Impostor Size Culling (`lib.rs`, `NativeCuller.cs`, `RenderSettings.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`):**
  - Boosted tall impostor tree view distance another `1.5×` (`3.0375×` total for `r > 14 m`, `2.25×` standard) and added UI controls (`EnableImpostorSmallCulling`, `ImpostorSmallCullDistance = 1200 m`, `ImpostorSmallCullMinPixels = 3.5 px`).
  - Enabled `EnableSmallObjectCulling = true` (`SmallObjectCullMaxRadius = 1.35 m`, `140 m`) by default plus a gentle `1.6 px` distant pixel-size floor beyond `180 m` in `Balanced` mode for 3× object scaling.
- **Fixed MegaWall multi-layer tinting & Vista `tripo_mat_*` specular (`MaterialCache.cs`, `Material.cs`, `shader_mdi_opaque.frag`, `shader_mdi.frag`):**
  - Added `TintAllLayers` (`emissivePad.x` bit `5`) when `UBuildingTextureData` v2 tints match across layers (`M_4Layer_Vega_MegaWall`).
  - Rejected bogus diffuse-as-specular (`sp0.AssetPath == df0.AssetPath`) and forced matte roughness (`0.85`) on `M_VegaVistaMountain` / `tripo_mat_*` Vista assets (`specL=1 -> 0`, `s0=1x1`).
- **Optimized SSAO & texture unit invalidation (`fxaa.frag`, `NiagaraBillboardRenderer.cs`, `SceneFramebuffer.cs`, `MeshRenderSystem.cs`):**
  - Tightened `fxaa.frag` sky check (`0.99992`), fade (`22..90 m`), `pxRadius` (`6.5`), adaptive `tapCount` (`4` near / `2` far), skipped foliage-alpha reads beyond `55 m`, and reused `lumaM`.
  - Replaced remaining full `Texture.ResetUnitBindCache()` calls with targeted `Texture.InvalidateUnit(...)`.
- **Hardened 2nd+ window/context reload safety (`GridRenderer.cs`, `Material.cs`, `StaticMeshRenderer.cs`, `RenderingXContext.cs`, `SceneFramebuffer.cs`):**
  - Replaced static `GridRenderer._shader/_skyShader` with `ShaderProgram.GetOrCreate(...)`, added `GL.Disable(EnableCap.ScissorTest)` in `BeginScenePass`, and reset `Material._cachedMatShader`, `StaticMeshRenderer._cachedInstancedShader`/`_cachedShadowShader`, `SharedDefaultMaterial`, `DefaultDiffuse/Normal/Specular`, and `Texture.ResetUnitBindCache()` on teardown.
- **Added `--test-scope=v4222-audit` & `--test-scope=v4222-pak` (`SelfTestRunner.ScopedTests.cs`, `MeshRenderSystem.DumpV4222SceneAudit`).**
- **Measured `Vega_Terrain` (`v4221-audit` / `v4222-audit` / `atmosphere-verify`):** `Translucent=2,449 -> 5` (`TransMs=0.01 ms`), `1_Cam1=1,027.5 FPS` (`GPU=0.88 ms`), `5_Fly=635.6 FPS` (`Obj=3,664`, `DC=24/89`, `Sh=0.22 ms`), `0_GroundCity=685.9 FPS` (`v4.2.21: 748.9`, `+0.12 ms` with MDI `M_FarLights`/opaque windows & `3.0375×` `BorealConifer`), `PeakRAM` Load #1 -> #2 flat (`7,091 -> 7,056 MB`), `FailedTex=0`.
- **Version sync:** Bumped to `4.2.22` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`, and rebuilt `fortnite_viewer_native.dll` (Release).

## [4.2.21] - 2026-12-21

### Restored Mega Wall & HLODs, Fixed 2× HLOD Duplication & Terrain+City / Shadow Stutters
- **Fixed giant backdrop AABBs suppressing Mega Wall & 20+ HLOD0/HLOD1 cells (`MeshRenderSystem.cs`):**
  - `persistentStructuralAabbs` previously included kilometer-wide `CompiledSection`/`VistaMountain`/`LowCloud` AABBs (`r > 180 m`, `yMax = 578.5 m`), causing `IsOverlappedByPersistentDetail` to mark ~25+ valid `HLOD0`/`HLOD1`/`LargeIndestructible_HLOD_*`/`SM_MegaWall_Pillar_*` proxies as `FlagShadowProxy` (`cid=-1`).
  - Now excludes giant backdrop/cloud/`MeshPartition` meshes (`pr > 180 m` or footprint `> 320 m`) and tracks `IsMacroWall` so cliffs/rocks never suppress Mega Wall HLOD proxies. Visually verified in `TestOutput/v4221_audit/cam1_lit.jpg` and `cam2_lit.jpg` (continuous Mega Wall, aligned pillars, both tunnel portals, compound & cabins restored).
- **Fixed 2× `HLODInstancedStaticMeshComponent` instance duplication across entire maps (`ExportContext.Unreal.cs`):**
  - `MeshComponent(ismComp)` already populated `template.Instances` before `SplitAndAddIsmWithCustomData` added them again. Added `template.Instances.Clear();` after the empty guard.
  - On `Vega_Terrain`: `Instances` dropped `43,584 -> 24,243` (`-44.4%`), `Total Tris` dropped `121.70M` (`129.93M` in HUD) `-> 66.87M` (`-45%` to `-48.5%`), `Commit` dropped `8,269 MB -> 5,090 MB` (`-3.18 GB`), `Working Set` dropped `5,649 MB -> 3,968 MB` (`-1.68 GB`), `TDs` `703 -> 359`, `UniqueMats` `1,861 -> 1,592`.
- **Fixed Terrain + City microstutters & GPU pipeline stalls (`TerrainFoliageRenderer.cs`, `foliage.frag`, `foliage_alpha.frag`, `landscape.frag`, `Texture.cs`, `StaticMeshRenderer.cs`):**
  - Replaced the single un-orphaned `_foliageMdiCmdBuf` (overwritten at offset 0 up to 128×/frame) with a **4-frame orphaned ring buffer** with sequential per-frame offsets.
  - Split `discard;` out of `foliage.frag` into `foliage_alpha.frag` (used only when `HasGrassAlphaCutout == true`) so standard 3D grass retains 100% hardware Early-Z/Hi-Z rejection.
  - Replaced 7× `snoise2DGrad` + 2× 9-cell Voronoi loops in `landscape.frag` with `fastValueNoise` in `Real Game Textures` mode (non-cel).
  - Added targeted `Texture.InvalidateUnit(unit)` to replace 3×/frame full `Texture.ResetUnitBindCache()` calls, and cached `(lod, morph)` between `RenderTerrainDepthFast` and `RenderTerrainTileFast`.
- **Staggered Cascade 1 shadow updates & added per-stage perf telemetry (`Scene.cs`, `MeshRenderSystem.cs`, `RenderingXContext.cs`):**
  - Widened Cascade 1 steady-flight thresholds (`max(halfExtent * 0.12, 36 m)`, `31°` turn, `> 120 m` teleport bypass, cooldown `5`) so shadows no longer churn during camera pans/flight.
  - Added per-stage timing (`TZ/OZ/TC/OC/MC/Fol/Wat/Tr/Sh` + `ShadowPassCounter`/`ShadowMsAccumulator`) and upgraded `_gpuTimerQueries` to a **4-slot ring buffer** (`_gpuTimerInFlight[]`) so `LastGpuFrameMs` never freezes at a stale sample at 1,000+ FPS.
- **Added `--test-scope=v4221-audit` (`SelfTestRunner.ScopedTests.cs`):** Captures `cam1`/`cam2` (`lit`, `only_hlods`, `no_hlods`, `lod_debug`, `no_terrain`), dumps HLOD cells/entries/`PEAK_AND_WALL_BOX_DUMP`, and runs an uncapped perf matrix incl. `0_GroundCity_Terr_Grass_Shad` (`748.9 FPS`, `1%=504.2`, `p95=1.67 ms`) vs `12_GroundCity_NoTerr_Shad` (`921.9 FPS`, `1%=457.0`, `p95=1.53 ms`).
- **Known remaining item:** The crumpled jagged square patch on Cam 1's snowy peak belongs to raw Epic `CompiledSection_UAID_0AFFCA95039BCA1703_1099072676_MeshComponent_0` (`hlod=0`, `105,997` tris, `M_Vega_MeshPartition`) with zero shader vertex displacement.
- **Version sync:** Bumped to `4.2.21` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md` (Rust DLL unchanged since no `.rs` edits were made).

## [4.2.20] - 2026-12-21

### Real Rock Multipliers, Clean Slurp Eye Cones, Far Horizon Haze, BC7/MDI PBR Parity & Sky/Shadow Polish
- **Fixed dark RVT rocks, cliffs & Slurp Falls statue (`Material.cs`, `shader_mdi_opaque.frag`, `shader_mdi.frag`, `shader.frag`):**
  - `deep-90-audit` confirmed `T_Vega_Rock_Classic_A_A_D` averages only `(0.277, 0.296, 0.308)` while UE5 brightens rocks via `* L2 | Detail - Color - Multiply` (`Lin(2.30, 2.30, 2.30)` on `MI_Vega_Cliff_Baked_SlurpMask`, `Lin(1.30, 1.165, 1.008)` × `1.80` × `Primary Color` on `MI_Vega_Rock_PARENT`). Now extracted and applied cleanly via `BaseColorTint` (`1.55x` on the crying statue, `(1.18, 1.09, 0.98)` on rocks).
  - Softened overly aggressive outdoor shadow wall darkening (`caveWall` `0.55` -> `0.22`, `caveOcc` floor `0.28` -> `0.54`, `groundAmbient` `0.45` -> `0.65`, `Lo_fill` `0.35` -> `0.58`, `Lo_key` rock floor `0.44`) consistently across all 3 paired lighting shaders.
- **Fixed hard-edged translucent blue eye cones on Slurp Falls (`Material.cs`, `BindlessTextureManager.cs`, `shader_mdi.frag`):**
  - `M_Env_SlurpFalls_Eyes_Glow` is a root `UMaterial` (`BLEND_TranslucentGreyTransmittance`, `MSM_Unlit`) and previously missed the `IsAdditive` flag in `Material(UMaterial)` (only `FarLights` was checked). Added proper glow/cone detection + `EmissiveColor` derivation, and packed a genuine `HasRealDiffuse` flag into `GpuMaterialData.EmissivePad.x` bit `3` so untextured cones no longer report `true` due to `1×1 DefaultDiffuse` and fade cleanly with Fresnel + UV + depth fade (`07_closer_front_lit.jpg`).
- **Stronger far-horizon aerial haze & real Vista UV scaling (`common_atmosphere.glsl`, `shader_mdi_opaque.frag`):**
  - Added layered distant aerial haze (`500–4200 m`) and slightly stronger valley mist band so distant `Vista` mountains and the Mega Wall blend naturally into the sky while nearby POIs (`<500 m`) stay razor sharp (`02_day_start_island.jpg`, `04_sunset_golden.jpg`).
  - Updated `MeshPartition` triplanar cliff tiling to match `MI_Vega_MeshPartition_Vista` real world scales (`Cliff_01_Scale=75 m`, `Cliff_02_Scale=65 m` -> `0.0154 /m` + `0.0068 /m` macro) with stronger geological bump and snowline matching `Snow World Z Start = 80 m`.
- **Fixed lingering giant stale Cascade 1 shadows (`Scene.cs`):** Tightened Cascade 1 move threshold (`0.16` -> `0.08` half-extent), turn threshold (`44°` -> `25°`), cooldown (`8` -> `1..3` frames), and allowed immediate refresh on camera jumps/turns > `25 m` / `25°` instead of blocking on `&& !nearMoved`.
- **Sky cloud polish & cloud-sea BC5 fix (`common_atmosphere.glsl`, `Material.cs`, `shader_mdi.frag`):**
  - Replaced the blurry oval cumulus swirl in `Performance` mode with higher-frequency painterly cumulus banks and crisp horizon decks (`01_day_valley_wall.jpg`).
  - Stopped binding `T_LowCloud_Billows_Mobile` (`PF_BC5` 2-channel XY slope map) as `Diffuse[0]`; `ContinentalClouds_v2` cloud sea now synthesizes multi-octave `atmBillowShape` billows cleanly.
  - Added missing `Load<UTexture2D>()` fallback for `Surface Cracks` / `Param` / `WhiteWaterMain_Texture` (`MI_Vega_FrozenLake_A_A`, `M_SplashFlipbook_InstMask`, `M_MergedDropSmoke_Inst1`).
- **Wave 1–5 engine upgrades:** Sparse `BC7` chroma/luma decoder + alpha-aware `BC3` skip (`Texture2D.cs`), zero-cost `EmissivePad` PBR parity (`SpecularMaskLayout` 0..6 incl. `SwizzleRoughnessToGreen`, ClearCoat, scalar Metallic/Roughness, `IsVehicleLightMask`), fixed-timestep `DynamicBoneSolver`, zero-clone struct pose evaluation in `SkeletalPoseEvaluator`, moved SSR/water texture units to `18..21` (`Scene.cs`), scrolling textured waterfalls (`shader.frag`), lightweight GPU-instanced `NiagaraBillboardRenderer` scaffold, off-UI-thread `MapViewModel.LoadMapsAsync`, `AddWithColocatedOverlays` in `SelectCellsForCameras`, and expanded `deep-90-audit` (`ChannelDescs`, texture avg RGB, background/Vista/SVT inventory, Niagara/MegaWall scans).
- **Measured `Vega_Terrain` (`atmosphere-verify`):** `Draw=0.17ms` (`DC=31/130`, down from `0.52ms` in `v4.2.19`), `Terrain=4,662ms`, `FailedTex=0`, `Meshes=26,148`, `PeakRAM=7,004MB`, `SKY_DIAG err=NoError`.
- **Version sync:** Bumped to `4.2.20` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md` (Rust DLL unchanged since no `.rs` edits were made).

## [4.2.19] - 2026-12-21

### `WorldGridMaterial` + `Secondary` `TextureData` Fix, Time-of-Day Waterfalls & Glass, Low-Cloud Routing & Map Audits
- **Fixed missing `WorldGridMaterial` + `Secondary` `TextureData` monuments & props (`MaterialCache.cs`):**
  - `BSG_SlurpFalls_Mask_A..J` (the giant crying stone face statue at Slurp Falls) and any similar `WorldGridMaterial`-based actors using `OverrideTextureDataSlot = Secondary` (`TD[0]` without `OverrideMaterial`, `TD[1]` with `OverrideMaterial`) previously kept `WorldGridMaterial` as their base (`IsShadowProxy = true`) and vanished completely from `L0` rendering (`MeshRenderSystem.cs:2031`).
  - Updated `GetOrCreateWithPreparedTextureData`, `GetOrCreateWithTextureData`, and `GenerateTextureDataKey` to fall back to the lowest `layerIdx > 0` `OverrideMaterial` when the base material is `WorldGridMaterial` / `IsShadowProxy`, and to clear `material.IsShadowProxy = false` whenever a `WorldGridMaterial` clone receives real non-default diffuse textures. Visually verified via `slurp-cliff-audit` (`01_default_lod_lit.jpg`, `02_lod0_aggr05_lit.jpg`, `04_no_hlods_lit.jpg`).
- **Connected static waterfalls & glass reflections to `AtmosphereUbo` (`shader.frag`, `shader_mdi.frag`):**
  - Replaced hardcoded midday sun `(0.55, 0.78, 0.45)`, blue-white sky, and white foam in `shader.frag` (`uAllowRvt == 3`) with `getAtmosphereSunDir()`, `getAtmosphereNightFactor()`, ToD-tinted foam/lighting, and `applyUe5AtmosphereFog()` — fixing blinding white waterfalls at night (`12_slurp_river_night.jpg`) and on the Mega Wall gate (`08_rain_storm.jpg`, `13_megawall_gate_dusk.jpg`).
  - Added tangent-aligned multi-scale vertical water ribbons for vertical waterfalls (`waterfallMask = 1.0 - smoothstep(0.42, 0.76, abs(normalize(fNormal).y))`) with smooth blending over curved waterfall lips and no chunky zebra bands.
  - Replaced hardcoded daytime blue-white glass reflection fallbacks in `shader.frag` and `shader_mdi.frag` with ToD-aware `uAtmSkyHorizon.rgb` / `uAtmSkyZenith.rgb` attenuated at night.
- **Fixed `ContinentalClouds_v2` opaque routing (`Material.cs`):** Forced `IsTranslucent = true; IsMasked = false; IsVfxMaterial = true;` for `LowCloudUnderFog`, `LowCloudCover`, and `ContinentalCloud` so `MI_LowCloudUnderFog_Vega` / `MI_LowCloudCover_Vega_V2` route into `_translucentRenderers` (`shader_mdi.frag`) instead of opaque `shader_mdi_opaque.frag`.
- **Fixed live `TimeOfDayLabel` refresh during `AutoCycleTimeOfDay` (`ModelPreviewWindowModel.cs`):** Syncs `TimeOfDayHours` and `TimeOfDayLabel` from `Scene.EffectiveAtmosphere.TimeOfDayHours` inside `_activeFpsHandler` (`AUTOCYCLE_LABEL: '12:30' -> '16:03'`).
- **Added `--test-scope=remaining-audit`, `slurp-cliff-audit`, and `missing-audit` (`SelfTestRunner.ScopedTests.cs`, `ExportContext.Unreal.cs`):**
  - Audits real `Vega` asset inventory (`5,841` `.uasset`), `MPD_Vega_Vista`/`StarterIsland` `Texture2DArray` decoding, 150-cell skipped/hidden/PCG/Spline/SimpleDestructiblePropGroup checks (`6,350` actors, `Skipped=200` with `withStaticMesh=0`), `WorldGridMaterial` checks, `13_megawall_gate_dusk.jpg`, `AUTOCYCLE_LABEL`, and standalone `TERRAIN_TOGGLE_OK`.
  - Documented honest limitations: `CUE4Parse` lacks `MeshPartition`/`CompiledSection` export parsers (so `Texture2DArray` slices decode cleanly as `PF_BC4` -> `PF_B8G8R8A8` weights, but `slice[i]` → biome mapping remains unavailable), `PCGPartitionGridActor` (`e0=None`) and `LandscapeSplineActor` return `ExportCount=0`, and VFX eye-beam cones (`M_Env_SlurpFalls_Eyes_Glow`) render with flat translucent edges.
- **Version sync:** Bumped to `4.2.19` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md` (Rust DLL unchanged since no `.rs` edits were made).

## [4.2.18] - 2026-12-21

### Real Sky/Clouds Fix, Time-of-Day/Weather/Volumetric Atmosphere, Slurp Water & Background Vista Cleanup
- **Fixed completely flat sky on World Partition maps (`MeshRenderSystem.cs`):** `GridRenderer` was previously placed into `_sortedRenderList` and assigned to HLOD cell `(0,0)`, causing Rust `hlod_tier_matches` to cull the sky & grid quad on every frame (`SKY_DIAG: never called`). Extracted `_gridRenderer` out of HLOD/`NativeCuller`/`OnlyHlods` and rendered it directly right after opaque/terrain/3D grass and **before** the SSR copy so Early-Z rejects occluded pixels in 0 cycles and water reflects the real sky, sun, moon, and clouds (`SKY_DIAG: calls=1200 linked=True err=NoError`).
- **Time of Day, Weather & Dual-Mode Clouds (`AtmosphereData.cs`, `AtmosphereController.cs`, `AtmosphereUbo.cs`, `common_atmosphere.glsl`, `fxaa.frag`, `ModelPreviewWindow.axaml`):**
  - Added full `00:00–24:00` Time-of-Day presets (`Map Default (TODM)`, `Dawn`, `Day`, `LateAfternoon`, `Sunset`, `Dusk`, `Night`, `Custom`), sun azimuth, auto-cycle, Weather presets (`Clear`, `Partly Cloudy`, `Overcast`, `Foggy`, `Rain / Storm` with wet road/roof sheen and diagonal rain streaks), valley/horizon mist, fog color tint, and `Reset Atmosphere`.
  - Upgraded `Performance` sky with crisp Fortnite Chapter 8 billow cumulus banks, clear royal-blue sky gaps, high cirrus wisps, sharper sun disk/corona, twinkling stars, and moon disk.
  - Upgraded optional `Volumetric` mode to smooth 12-step raymarched 3D slab clouds (Interleaved Gradient Noise + soft highlight rolloff to prevent grain and sunset clipping) plus 12-step radial sun god rays.
  - Wired real Chapter 8 `DaySequenceActor` (`DSA_BR_Ch8S1`) extraction in `MapAtmosphereExtractor.cs` and glowing cyan Slurp rivers/lakes (`uIsSlurpWater` handling Epic's `SlrupWater` typo) in `WaterRenderer.cs` / `water.frag`.
- **Eliminated duplicate `FarFieldMeshComponent` Vista mountain overlay (`ExportContext.Unreal.cs`):** Added `FarFieldMeshComponent` filtering alongside `VirtualTextureFallbackMeshComponent` so 10× coarser low-poly proxies (`21,909` tris) no longer render over `MeshPartitionStaticMesh_0` (`207,755` tris).
- **Refined `MeshPartition` Start Island & Vista shading (`shader_mdi_opaque.frag`):** Replaced neon-green grass with natural olive-meadow to alpine-moss elevation blend, dual-scale triplanar rock detail, irregular geological layering (removed horizontal zebra stripes), organic noise-warped snowline, and subtle rock bump normal relief.
- **Added `--test-scope=atm-audit`, `vista-audit`, and `atmosphere-verify` (`SelfTestRunner.ScopedTests.cs`):** Audits real `DaySequenceActor`, `ContinentalClouds_v2`, `MPD_Vega_Vista`, `CompiledSection`, `Texture2DArray`, and Slurp waterbodies directly from game paks, and captures 12 automated atmosphere/water verification screenshots.
- **Version sync:** Bumped to `4.2.18` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.17] - 2026-12-20

### Seamless `MeshPartition` Biome Shading, Zero-Water Sky Culling & Direct `LoadMapTerrain` Integration
- **Seamless world-space `MeshPartition` terrain shading (`BindlessTextureManager.cs`, `shader_mdi_opaque.frag`, `shader_mdi.frag`):** Tagged `CompiledSectionMIC*` / `MeshPartition` materials via `EmissivePad2 = -3.0f` (with narrowed `isVfxMat` / `isFogCloud` bounds) and replaced raw per-tile `512x512` `MeshPartitionChannelTexture_0` (128 m seams, brownish-gray look) with seamless world-space meadow grass, coastal sand, rocky cliff slope, and high-peak snow blending.
- **Eliminated `WaterTris = 4,588` when looking up at the sky (`MeshRenderSystem.cs`):** Added exact `minRayDirY` frustum check (`fwdY - |upY|/M22 - |rightY|/M11 > 0.002f && wMax.Y < camPos.Y`) to eliminate 6-plane SAT false positives on giant `5.3 km` cooked ocean AABBs. `sky_up_lit.jpg` now reports **`WaterTris = 0`**, `TotalDC = 12`, `Draw = 0.07 ms`.
- **Direct `TerrainGrid` / `CompiledSection` loading in `LoadMapTerrain()` (`ModelPreviewWindowModel.cs`):** Discovers `MeshPartition` worlds during the `RuntimeStreamingData` / `StreamingObject` scan, caches them in `_cachedMeshPartitionWorlds`, and spawns any `CompiledSection` tiles not already present in `PreviewRoot` directly into `_terrainRoot` so Start Island terrain appears even when toggling `Show 3D Terrain` without cell streaming.
- **Version sync:** Bumped to `4.2.17` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.16] - 2026-12-20

### Start Island & `MeshPartition` Terrain Fix (`Vega_Map`)
- **Root-caused missing Start Island terrain on `Vega_Map`:** Discovered that Fortnite Chapter 8 (`Vega_Map`) uses UE5 `MeshPartition` (`CompiledSection` actors inside `TerrainGrid` cell `3QOTWURGWRA2SP0XHF2SCD81N`, `Always=True`, `pos=(-2184.6, 1746.6, -20.0) m`) rather than `ALandscapeProxy` for the Start Island, main island patches, and Vista rings.
- **Exempted `MeshPartition` / `CompiledSection` terrain from HLOD cell suppression (`ModelPreviewWindowModel.cs`):** Previously all 76 `CompiledSection` terrain tiles were assigned to regular 256 m `HlodCell`s with `HlodLevel = 0`, causing the HLOD switcher to hide the entire Start Island terrain at distance. Now marked `NeverDistanceCull = true` and `HlodCellId = -1` (matching `ALandscapeProxy`).
- **Deduplicated `VirtualTextureFallbackMeshComponent` (`ExportContext.Unreal.cs`):** Each `CompiledSection` exported both `MeshComponent_0` and an identical `VirtualTextureFallbackMeshComponent_0` pointing to the same `MeshPartitionStaticMesh_0`. Filtering it halves `MeshPartition` draw geometry and removes Z-fighting.
- **Updated `--test-scope=wave-verify` (`SelfTestRunner.ScopedTests.cs`):** Enabled `includeHlodCompleteness: true` so `AlwaysLoaded` `TerrainGrid` cells load during automated verification and logged `CompiledSection/MeshPartition` scene count.
- **Verified visually (`start_island_lit.jpg`):** Full Start Island ground, hills, shoreline foam, runway road, ruins, and sunken pool render properly (note: `CompiledSectionMIC_*` / `MI_Vega_MeshPartition_StarterIsland` still renders the grayscale/rock channel texture with tile seams instead of blended biome colors).
- **Version sync:** Bumped to `4.2.16` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.15] - 2026-12-20

### Foliage MDI, Water AABB Frustum Culling, Honest Shadow DC & Start Island `StreamingObject` Landscape Scan
- **Converted `TerrainFoliageRenderer` chunk drawing to `glMultiDrawElementsIndirect`:** Collapses up to `192` per-chunk `DrawElementsInstancedBaseInstance` calls/tile into `1–2` MDI calls per tile (`Draw` dropped from `0.49 → 0.29 ms` in dense cities, `0.17 → 0.06 ms` at valleys, `0.15 → 0.06 ms` in fog debug).
- **Switched `WaterRenderer` frustum culling from sphere to world AABB (`IsAabbInFrustum`)** to avoid flat ocean sheets poking vertically into sky frustums.
- **Wired `_lastShadowDrawCalls`** into `MeshRenderSystem.ExecuteShadowBatchesMdi` so `TotalDC` accurately includes shadow cascade passes (and removes CS0649 warning).
- **Extended `LoadMapTerrain` to scan UE5.5+ `CellToStreamingData` and external GameFeature `StreamingObject` packages** (`_Generated_/StreamingObject*`) for out-of-PersistentLevel `ALandscapeProxy` tiles (e.g. Start/Lobby Island).
- **Version sync:** Bumped to `4.2.15` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.14] - 2026-12-20

### Wave C: SpecularMaskLayout 3-bit, Shadow Mip-0, Foliage Stride 24 Fix, Leak Cleanup & `wave-verify` Probe
- **Fixed 2-bit `SpecularMaskLayout` truncation in MDI (`BindlessTextureManager.cs`, `shader_mdi.frag`, `shader_mdi_opaque.frag`):** Packed bit 2 of `SpecularMaskLayout` into unused `GpuMaterialData.emissivePad.x & 1u`, preserving layouts `4–6` (`SwizzleRoughnessToGreen`, `Valet MRS`, `RMA`) with zero risk to existing `mat.flags` bits.
- **Fixed `shadow_mdi.frag` distant canopy erosion:** Switched alpha-mask shadow sampling to `textureLod(sampler2D(h), fTexCoord, 0.0)`.
- **Fixed `TerrainFoliageRenderer.cs` stride `23 → 24` bug:** Offsets `19` (`Asphalt`) and `21` (`Farmland`) were reading `morphDelta.w` and `SlurpBleed` instead of `20` and `22` — now grass placement respects exact asphalt roads and farmland masks. Also cleared static CPU arrays (`_customGrassVerts`, `_customGrassIndices`, `_accentVerts`, `_accentIndices`) inside `ResetSharedResources()`.
- **Fixed `shader.frag` static water SSR cutoff:** Added `camDist < 420.0` matching `water.frag`.
- **Fixed `common_atmosphere.glsl` local fog integral overflow/cancellation:** Clamped exponents to `±12` and handled small vertical ray slopes analytically.
- **RAM / VRAM leak cleanup (`SceneFramebuffer.cs`, `MeshRenderSystem.cs`, `Ue5MaterialAnalyzer.cs`, `RenderingXContext.cs`):**
  - Lazily allocated `_ssrCopyFbo` / `_ssrColorTex` / `_ssrDepthTex` on first `CopyOpaqueToSsrTextures()` call.
  - Cleared HLOD/detail/cell buffers (`_hlodCells`, `_hlodGridLookup`, `_loadedDetailBounds`, `_cellActiveTiers`, `_terrainOccBuf`, `_lastFrameCellVis*`) in `MeshRenderSystem.ReleaseMemory()`.
  - Added `Ue5MaterialAnalyzer.ClearCache()` and invoked `MaterialCache.Clear()`, `Ue5MaterialAnalyzer.ClearCache()`, and `ShaderProgram.ClearCache()` during `RenderingXContext` teardown.
- **Added reusable `--test-scope=wave-verify` (`SelfTestRunner.ScopedTests.cs`):** Audits `StreamingLevels`, `RuntimeHash`, and `Provider.Files` for Start Island terrain, measures sky-view `WaterTris` & `TotalDC`, and captures all 4 new visualizers (`TerrainLodDebug`, `OceanLodDebug`, `FogCloudDebug`, `DensityDebug`).
- **Version sync:** Bumped to `4.2.14` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.13] - 2026-12-20

### Wave B: Ocean Frustum Culling & Variable LOD, Pacing & `1% Low` Telemetry, Occluder/MegaWall/Fog Fixes & 4 New Visualizers
- **Ocean & water optimization (`WaterRenderer.cs`, `water.frag`, `MeshRenderSystem.cs`, `ModelPreviewWindowModel.cs`):**
  - Enabled real per-body frustum culling for all `WaterRenderer` meshes (removed blanket `SkipFrustumCull` so looking up at the sky renders `0` water triangles and skips the full-res SSR blit).
  - Replaced the `128×128` (`32,768` tris) fallback ocean and `7,680`-tri `OuterOceanRing` with coarse frustum-cullable quadrants (`~224` tris total for the 16 km horizon ring and `1,152` tris fallback) and removed aggressive CPU midpoint subdivision on flat cooked ocean/lakes/rivers (`maxTriangles: 4500/1200`).
  - Added shared `WaterRenderer.BeginWaterPass`/`EndWaterPass` to eliminate 48× per-frame uniform/texture rebinds and `Texture.ResetUnitBindCache()`.
  - Gated `CopyOpaqueToSsrTextures()` strictly on `EnableWaterSsr` and actual frustum-visible water.
- **Dense-POI fluidity, pacing & honest telemetry (`RenderingXContext.cs`, `MeshRenderSystem.cs`, `ModelPreviewWindowModel.cs`, `ModelPreviewWindow.axaml`):**
  - Tightened per-frame `ProcessCommands` upload budget to `1.5 ms` during active flight/mouse-look (`3.5 ms` idle) so background streaming never drops 120 Hz VBlanks.
  - Replaced hard `±40%` `deltaTime` snapping with tight `±18%` lock + gentle EMA smoothing, cached `IsViewportWindowForeground()` once per frame, skipped blocking `GL.ReadPixels` hover picks while flying, and fixed `FrameSpike FPS=1` after `Context.Resume()`.
  - Added live rolling `1% Low FPS`, `p99`/`max frameMs`, `Objects on Screen`, and honest `TotalDC` (counting Z-prepass, water, translucent, and post passes) to the HUD bar and Performance panel.
  - Dirty-checked `AtmosphereUbo.Update` (skips unchanged 928 B uploads), skipped `UpdateHlodCellTiers` when camera moved `< 1 m`, and cleaned duplicate clears in `ReleaseMemory()`.
- **Occlusion flicker, `BSG_WallProto`, Fog/Clouds, Start Island & Tree distance (`lib.rs`, `MeshRenderSystem.cs`, `BindlessTextureManager.cs`, `ModelPreviewWindowModel.cs`):**
  - Added AABB compactness checks (`minExt >= 4 m`, `maxExt <= minExt * 2.2`, `minExt >= radius * 0.42`) plus tall/thin actor exclusions in `IsOpaqueStructuralOccluder`, and tightened `stamp_occluder_scaled` (`0.30×`, `depth_push=1.25`, `margin_w=2.0+0.055*w`) to stop floating spheres from hiding already-loaded neighbors.
  - Extended `IsMacroWallOrFortress` (`BSG_WallProto` / `WallProto` / `MegaWall` / `Dam_`) and relaxed `IsOverlappedByPersistentDetail` (`300 m` span, `0.12` coverage for curved walls) to stop LOD0/HLOD z-fighting on massive curved walls.
  - Pinned large map fog/cloud meshes (`LowCloud*`, `ContinentalCloud*`, `FogCover*`) with `FlagSkipFrustum | FlagStructural`, `isPersistentWorldActor`, and bypass of the `115 m` / `192`-item translucent eviction cap so they never vanish up close.
  - Extended `LoadMapTerrain` to scan `world.StreamingLevels` and `WorldPartition.RuntimeHash.RuntimeStreamingData` (deduplicated by path) for out-of-PersistentLevel `ALandscapeProxy` tiles (e.g. Start Island).
  - Boosted `FLAG_IMPOSTOR_TREE` draw distance by `1.5×` (`eff_td *= 1.5`, relaxed `px_thresh / 1.5`) so `SM_BorealConifer_PineTree_Bake [HLOD0]` and tall conifers stay visible `1.5×` farther.
- **Terrain LOD aggressiveness & 4 new visualizers (`RenderSettings.cs`, `ModelPreviewWindow.axaml`, shaders):**
  - Raised default `TerrainLodAggressiveness` by `1.5×` (`2.0f → 3.0f`, slider max `6.0x`).
  - Added `TerrainLodDebug (12)`, `OceanLodDebug (13)`, `FogCloudDebug (14)`, and `DensityDebug (15)` (packed into free bits `26..27` of `DrawMaterialBuffer` with zero extra GPU buffers) plus terrain LOD coloring in `LodDebug (8)`.
- **Version sync:** Bumped to `4.2.13` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.12] - 2026-12-20

### Wave A: Faster Startup, Double-Buffered Material/TD Loading, Terrain Consolidation & Shader Binary Cache
- **Startup speedup (`HybridFileProvider.cs`, `FIoStoreTocResource.cs`, `IoStoreReader.cs`, `AbstractFileProvider.cs`, `CUE4ParseService.cs`):**
  - Parallelized `.pak`/`.utoc` registration in `HybridFileProvider.RegisterFiles` (bounded 4–8 workers) and replaced per-file `File.Exists` syscalls for `.uondemandtoc` dedupe with prebuilt `HashSet` lookups.
  - Eliminated double disk reads of every `.utoc` directory index by temporarily retaining the already-read slice in `FIoStoreTocResource` and releasing it immediately in `IoStoreReader.ProcessIndex`; added `Dispose()` to `FIoStoreTocResource` called from `IoStoreReader.Dispose()`.
  - Parallelized `.upluginmanifest` / `.uplugin` parsing in `AbstractFileProvider.LoadVirtualPaths`, fixed `"Assetregisty.bin"` typo, and removed unused `arregex`.
  - Added small atomic disk cache (`virtual_paths_v1.json`) in `CUE4ParseService.LoadVirtualPaths` keyed by VFS archive fingerprint (`CACHE_HIT` / `CACHE_MISS`).
- **Material & TD loading speedup (`ModelPreviewWindowModel.cs`, `Material.cs`, `MaterialMappings.cs`):**
  - Double-buffered Stage 1 (`UBuildingTextureData`) waves to overlap CPU predecode with GL upload.
  - Unified `TextureCache.ResolveNonDiffuseMaxSize` across `Material.cs` (`1192`, `1242`, `1332`, `1801`) and `MaterialMappings.cs:138`, and pinned shared parent MIC textures (`depth > 1`) with `waveId: 0` until end of Stage 2 to eliminate `GlSyncTex` cache-miss reloads.
  - Added error logging (`MAT_LOAD_ERR` / `MAT_UPLOAD_ERR` / `MAT_PREDECODE_ERR`) instead of silent `catch {}`.
- **Terrain loading & GC pacing (`ModelPreviewWindowModel.cs`):**
  - Coordinated `LoadDeferredWorldMaterialsAsync` and `LoadMapTerrain` with `_glHeavyLoadGate` so concurrent loads no longer fight over the single GL command queue and oversubscribe all 12 CPU threads.
  - Merged 3 full `Provider.Files` scans in `LoadMapTerrain` into 1 pass.
  - Switched `MeasureTextureAverageSrgb` and `biomeMaskAsset` QuadB check from full mip-0 `GetPixel` to `Decode(128)` with direct `SKBitmap.Bytes` span reads.
  - Raised LOH headroom modestly (`550 MB` materials / `700 MB` terrain on non-constrained PCs) and guarded `CompactLohFast()` with a lock + `2.5 s` cooldown (while keeping final `TrimWorkingSet()` synchronized via lock) to avoid back-to-back blocking Gen2 GCs without spiking RAM.
- **Shader binary cache (`ShaderProgram.cs`):** Added SHA-256 driver/source-keyed atomic `glProgramBinary` cache (`shader_bins_v1`) with transparent fallback to source compile, plus `ClearCache()` for clean teardown.
- **Version sync:** Bumped to `4.2.12` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.11] - 2026-12-20

### Honest Overdraw Heatmap, Front-to-Back MDI Sorting & Stronger Software Occluder
- **Honest Effective vs. Raw Overdraw Heatmap (`MeshRenderSystem.cs`, `WaterRenderer.cs`):** Enabled the hardware Z-Prepass in `Overdraw` mode when `WireframeUseCulling` is enabled (**Effective / Post-Z-Prepass Overdraw** — opaque terrain/buildings and masked foliage now show exact `1.0x` green instead of misleading unsorted white stacks). When `WireframeUseCulling` is disabled (**Raw Overdraw**), Z-Prepass is skipped and `DepthFunc.Always` is also applied consistently to static/dynamic water and translucent glass passes.
- **Zero-Allocation Front-to-Back Sorting (`MeshRenderSystem.cs`):** Sorted visible terrain tiles and opaque/masked MDI command batches near-to-far before Z-Prepass and Color passes to maximize hardware Early-Z / Hi-Z rejection.
- **Stronger Conservative CPU Software Occluder (`src/FortnitePorting.NativeRust/src/lib.rs`, `NativeCuller.cs`, `MeshRenderSystem.cs`):**
  - **Fixed root-cause NDC precision bug:** Software occlusion previously stored nonlinear NDC `z` (`[0..1]`) with a fixed `+0.004` tolerance, which exceeds the entire world beyond ~60 m at `near = 0.25 m` and caused `SwOcc = 0` everywhere. Switched `occ_depth` to **linear view-space depth in meters** (`cw + core_r * depth_push`) with a distance-scaled margin (`0.5 m + 2%`).
  - Upgraded the software depth buffer from `96x54` to `128x72` (`36 KB`).
  - Replaced double-shrunk occluder footprints (`0.36 * 0.70 = 0.25x`) with conservative linear-depth proxies (`0.38x` inscribed core pushed behind center by `+1.0 * core_r` up to `500 m`) and removed flat `128x128m` terrain-tile sphere proxies (true terrain occlusion belongs to GPU Hi-Z).
  - **Excluded composite HLOD proxies (`comp.HlodLevel > 0`, `IsImpostorOnly`), roads, floors, cranes, trees, and open/transparent materials (`Window`, `Glass`, `Fence`, `Bridge`, `Arch`, `Stair`) from `IsOpaqueStructuralOccluder`:** Prevents hollow city HLOD bounding spheres from falsely erasing visible buildings or cranes inside the block.
  - Raised `max_occ_r` conservatively (`7.5 m` Balanced / `14 m` Aggressive / `28 m` Ultra) and added `fv_last_occlusion_stats` to separate real software-occluded count from small-prop distance culling without breaking the existing `fv_cull_scene` ABI.
- **Added reusable `--test-scope=overdraw-verify` (`SelfTestRunner.ScopedTests.cs`):** Captures Lit, Effective Overdraw, and Raw Overdraw screenshots with pixel-level `1x/2x/3x/4+` breakdowns and live culling telemetry.
- **Version sync:** Bumped to `4.2.11` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.10] - 2026-12-20

### `UBuildingTextureData` v2 `TintColorA` Fix & Snow-Tree Frosting Polish
- **Fixed white `BREnv_Sets` / `M_4Layer` buildings across ALL maps & POIs:** Real `.umap` inspection (`--test-scope=farm-raw`) and `building-audit` revealed Chapter 6/7 `UBuildingTextureData` assets (`TD_BaseKit_Farm_*`, `TD_TempleRuins_*`, etc.) store their primary tint in `TintColorA`/`TintColorB` while legacy `TintColor` is `null`. Added a shared `MaterialCache.ExtractBuildingTextureDataTint(...)` helper using `td.TryGetValue(out FColor, ...)` (so CUE4Parse unwraps `FScriptStruct` cleanly) and respecting negative `TintMaskContrast` (e.g. `-16` on `TD_BaseKit_Farm_BarnWall_B_A`/`_C_A`/`_B_B`, which flips `M_4Layer` from placeholder `#7A34FF` purple to real barn red `#BF574C`), wired into both `PreparedBuildingTextureData` (`ModelPreviewWindowModel.cs`) and `ApplyTextureDataToMaterial` (`MaterialCache.cs`).
- **Fixed untextured dirt mound fallback (`M_HugeHotPepper_BirghtCalm_DirtMound_Darker`):** Added `"Dirt Mound Color Mult"` to `Material.cs` tint extraction so untextured dirt mounds keep their authored dark brown color instead of pure white.
- **Fixed false snow propagation on green trees (`StaticMeshRenderer.cs`):** `PropagateSnowOverrideToFoliageSlots` no longer treats Blueprint `Color` default alpha (`c1.A == 1.0`, e.g. `Vega_CypressTree`) as a snow slot; only explicit `HasTopSnow` or `_snow`/`Snow_`/`Winter` slots propagate snow.
- **Improved snow-frosted tree shading (`shader_mdi.frag` & `shader.frag`):** Changed foliage snow blend from `smoothstep(-0.15, 0.62, N.y)` / `mix(0.45, 0.88, upSnow)` to `smoothstep(0.08, 0.72, N.y)` / `mix(0.08, 0.78, upSnow)` so Winterfest / snow-covered pines keep dark green needles underneath instead of rendering as flat solid white cones.
- **Added reusable `--test-scope=farm-verify` and `--test-scope=farm-raw` in `SelfTestRunner.ScopedTests.cs`:** Captures real GPU screenshots and dumps live actor materials + raw `.umap` `TextureData`/`OverrideMaterials`/`MID_` properties.
- **Version sync:** Bumped to `4.2.10` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.9] - 2026-12-20

### Systemic Architectural Building Tints (`M_4Layer` & `SFX Layers (Tint)`)
- **Added `SFX Layers (Tint)` support across all `UBuildingTextureData` buildings:** Captured `SFX Layers (Tint)` switch into `Material.HasSfxTint` and extracted a shared `MaterialCache.ShouldApplyBuildingTint(...)` helper (eliminating duplicate swatch lists between `GetOrCreateWithPreparedTextureData` and `ApplyTextureDataToMaterial`). Now applies `td.TintColor` whenever a material enables `SFX Layers (Tint)` (e.g. `MI_Farm_BarnWall_A_A` barn red `(227,113,100)`) while keeping legacy `Estate` pink `FFB0F3` protection intact.
- **Added `M_4Layer` `L1 Tint Color A` / `L1 Tint Color` / `Basecolor_Tint` support:** Audited 250+ building MICs across `BREnv_Sets`, `Hera`, `Vega`, and `Asteria` via the new `--test-scope=tint-audit`; `Material.cs` now reads bounded non-HDR `L1 Tint Color A` / `Basecolor_Tint` values (`0.01..2.0`) and applies them (linear → sRGB) to non-foliage materials whose `Diffuse[0]` is null, placeholder (`T_BaseColor`), or low-saturation neutral (`TempleRuins`, `SigmaSanctum`, `Plaster`, `Stucco`, `Brick_Painted`, `WoodPanels`, `CinderBlock`).
- **Added reusable `--test-scope=tint-audit` in `SelfTestRunner.ScopedTests.cs`:** Scans hundreds of `UBuildingTextureData` assets and building MICs across multiple POIs to report dropped/applied tints and exact parameter names.
- **Version sync:** Bumped to `4.2.9` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.8] - 2026-12-20

### BorealConifer `_CS` Orange Color & Real-Data `building-audit`
- **Restored orange autumn tint on `BorealConifer_PineTree` `_CS` (both LOD/fallback and impostor):** `building-audit` confirmed `MI_BorealConifer_PineTree_fallback_leaf_CS` and `MI_SM_BorealConifer_PineTree_Impostor_CS` are pure grayscale `UseAsteriaColorSystem` assets; restored explicit orange tint `(0.76, 0.42, 0.14)` for `BorealConifer` `_CS` in `Material.cs:2701`, and `SyncImpostorTintFromLeafSlot` keeps both close LOD and distant impostor identically orange.
- **Fixed untextured emissive-colored props (e.g. `M_HugeHotPepper_BirghtCalm_Red`):** When a material has no diffuse or emissive texture and no base tint, `Material.cs` now derives a normalized sRGB `BaseColorTint` from `EmissiveColor` instead of leaving it white `(1,1,1)`.
- **Added reusable `--test-scope=building-audit` in `SelfTestRunner.ScopedTests.cs`:** Dumps real `UBuildingTextureData`, `TintColor`, `Format`, `SRGB`, `lowSat`/`luma`, `OverrideMaterial`, and MIC/UMaterial parameter chains directly from Fortnite paks.
- **Version sync:** Bumped to `4.2.8` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.7] - 2026-12-20

### Foliage, CornWalls & Tree Impostor Color Fixes
- **Fixed `SM_BorealConifer_PineTree_Bake` orange vs green mismatch:** Replaced raw substring `"Fall"` check in `Material.cs:2677` with `MatchesWholeToken(materialInstance.Name, "Fall")` so `"fallback"` in `MI_BorealConifer_PineTree_fallback_leaf_CS` no longer turns pine trees autumn orange.
- **Synced tree impostor tint with leaf slot:** Added `StaticMeshRenderer.SyncImpostorTintFromLeafSlot` so a tree mesh's octahedral impostor always inherits the same tint as its 3D/fallback leaf slot when no CPD override is present.
- **Fixed `BP_Farm_CornWalls_A_C` (`M_Cornwall`) solid black cutouts:**
  - Deferred generic `"Mask"` / `"MaskTexture"` resolution until after the root `UMaterial` resolves `BlendMode` / `ShadingModel` (`IsTwoSidedFoliage`).
  - Moved `_D` / `_M` suffix rejections inside the non-explicit branch so explicit `OpacityMask` / `Opacity` / `AlphaMask` parameters are never dropped.
  - Enabled `IsMasked = true` for `IsTwoSidedFoliage` materials that carry an extracted `OpacityMask`.

### Architectural Texture Fixes & Diagnostics
- **Fixed false `_N_` rejection on diffuse textures (`MaterialMappings.cs`):** Added `_BC`, `_Base_Color`, `_Diff`, `_Col`, and `_Color` to explicit diffuse suffix exemptions so variant names containing `_N_` are no longer dropped as normal maps.
- **Added `WHITE_MAT` & `WHITE_MAT_SUMMARY` logging in `DebugSessionLogger`:** Records up to 25 unique materials falling back to `1x1` `DefaultDiffuse` plus `TexFails` count after `LoadDeferredWorldMaterialsAsync` to pinpoint any remaining white LOD0 building pieces.

### Overdraw Mode Accuracy
- **Effective vs Raw Overdraw:** When **Wireframe / Overdraw Culling** is ON in *Overdraw Heatmap* mode, `MeshRenderSystem` now enables hardware depth testing (`DepthMask(true)` + `DepthFunc.Less`) so occluded geometry behind terrain and giant walls is rejected cleanly; when OFF, it preserves unfiltered **Raw Overdraw** (`DepthFunc.Always`).
- **Version sync:** Bumped to `4.2.7` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.6] - 2026-12-20

### Inspect Probe, Texture Metadata & Clipboard Feedback
- **Added `Texture2D.AssetPath` and `DebugName`:** `TextureCache.UploadToGpu` now populates `AssetPath` on every uploaded texture (including compressed BCn mips and impostor atlases), eliminating empty `'' 1024x1024` names in Inspect Probe output.
- **Upgraded `MeshRenderSystem.FormatInspectProbe`:** Now prints `TexturesEnabled`, `DeferredMaterialsPending`, `DeferredMatCount`, full material paths, all active layers (`Diff0..3`), pending deferred material paths when unloaded, and explicit `[FALLBACK_1x1]` markers.
- **Added visual clipboard feedback (`InspectStatusBadge`) & error logging:** `CopyInspectRowAsync` and `CopyInspectProbeAsync` now flash `"Copied!"` / `"Probe copied!"` / `"Copy failed"` next to the Inspect HUD buttons and log clipboard failures instead of silently swallowing exceptions.

### Foliage Suppression & Stylized Water Fixes
- **Fixed `M_Vega_MegaBananaTree_Trunk_N_A_A` disappearance regression:** Replaced the overly wide `±12m` HLOD0 tree suppression box in `MeshRenderSystem.cs` with tight trunk-center matching (`±4m`) and exempted split multi-part trunks (`_Trunk`) that have no standalone impostor proxy.
- **Fixed unnatural parallel water ripples (`water.frag`):** Attenuated straight sine waves when cooked UE5 water normals are active, added domain warping and rotated irrational octaves with softer close-up normal gains (`0.105 → 0.040`, `0.068 → 0.032`), softened harsh zebra sun specular (`specExp 280 → 118`, `specGain 1.15 → 0.58`), and broke up concentric shoreline `sin()` foam bands.

### Telemetry & Versioning
- **Fixed false `FrameSpike | 0 ms | FPS=15` spam:** Excluded minimized/idle-throttled `15 FPS` frames when CPU/draw time is under 2 ms and logged true `frameMs = 1000.0 / fps`.
- **Version sync:** Bumped to `4.2.6` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.5] - 2026-12-18

### Diagnostics, Telemetry & Inspect Tools
- **Live terrain, materials & frame-spike logging:** Added `DebugSessionLogger.LogSnapshot` hooks at the end of `LoadMapTerrain` and `LoadDeferredWorldMaterialsAsync`, plus throttled `FrameSpike` logging (max every 5s when frame time > 33 ms or FPS < 20).
- **Live `Cull / Batch / Draw` ms in Performance & LOD:** Added `FrameTimingText` to `ModelPreviewWindowModel` and `ModelPreviewWindow.axaml` showing per-frame `LastCullMs / LastBatchMs / LastDrawMs`.
- **Upgraded `HLOD↔Obj` for `CellId == -1`:** `MeshRenderSystem.ToggleUnloadOrRevealHlod` now falls back to `FindNearestCellIdByWorldPos` (192m radius) so objects without an attached cell ID can still reveal/restore their nearest HLOD cell.
- **Fixed `tree-gallery` parent CDO chain:** `SelfTestRunner.ScopedTests.cs` now walks `Template` up to 8 levels for `Color` and `Color_2` so gallery previews match real world tinting.

### Textures, Shaders & Materials
- **Preserved `Texture2D.IsSrgb` across all `TextureCache` paths:** Added `IsSrgb` to `CachedDecodedPixels` and assigned `texture.IsSrgb = decoded.IsSrgb` inside `UploadToGpu`.
- **Wired `isUnlit` in MDI shaders:** `shader_mdi.frag` and `shader_mdi_opaque.frag` now bypass PBR lighting (`color = albedo`) for unlit materials in Lit mode.
- **Fixed `skinned.vert` tangent transform:** Transformed `skinnedTangent` with `mat3(uTransform)` instead of inverse-transpose `normalMat`.
- **Fixed `common_atmosphere.glsl` `exp()` overflow risk:** Clamped `f0`, `f1`, and `fSum` to `[-16, 16]` so `exp(-fSum)` never approaches `exp(40)`.
- **Fixed `Material.cs` parent-chain `MaxLayer` reset & `HasRealSpecularMap`:** `CheckLayerUsage` now preserves child `Use 2/3/4 Materials/Layers` toggles instead of resetting `MaxLayer = 4` on every parent; clearing leaked diffuse textures from `SpecularMasks` now clears `HasRealSpecularMap` when no real specular maps remain.

### Networking, Threading, GC & UI
- **Reused `HttpClient` in `CUE4ParseService`:** `CreateManifestClient()` now shares a single `Lazy<HttpClient>` instance instead of creating a new one per call.
- **Made `ExportContext.ExportTasks` thread-safe:** Changed `List<Task>` to `ConcurrentBag<Task>` for `Parallel.For` exports.
- **Reduced `TrimWorkingSet()` pause time:** Removed duplicate blocking Gen2 `GC.Collect` + `WaitForPendingFinalizers()`.
- **Stopped 20 Hz `FpsUpdated(0f)` spam while minimized** in `RenderingXContext.cs`.
- **UI & build-detector fixes:** Removed duplicate `TerrainCliffStrength` slider in `ModelPreviewWindow.axaml`, moved `FavoriteCommand` from `Ctrl+F` to `Ctrl+D` in `AssetsView.axaml`, and replaced substring version matching in `FortniteBuildDetector.cs` with whole-version-token regex so `"3.1"` no longer matches `"33.10"`.
- **Version sync:** Bumped to `4.2.5` across `Directory.Build.props`, `FortnitePorting.csproj`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.4] - 2026-12-18

### Fixed ~36 GB Startup RAM Spike (CUE4Parse)
- **Fixed `FIoStoreTocResource.cs` AES-CTR v12 `.utoc` parsing bug:** Passed missing `(int)tocSectionIVCount` and switched `Ar` → `archive` for `TocSectionsIVs`, `IVSignature`, and `PatchFlags`; inverted `DecryptSections` guard so encrypted containers decrypt `_encryptedChunkIds` properly. Eliminates 210+ GB of bogus LOH array allocations across 33 encrypted `.utoc` files during startup.
- **Hardened `FArchive.ReadArray<T>(int, Func<T>)`:** Added negative-length and `CheckReadSize` guards before allocating arrays so corrupted/misaligned counts can never spike RAM.

### Foliage, HLOD0 Cyan Glitch, 3D Grass & Terrain Seams
- **Fixed cyan pinhole glitch on distant `[HLOD0]` trees (`BanyanTree_FB`, `BorealConifer`, `MegaBananaTree`):** Enabled gentle half-strength distance mipmaps on masked 3D foliage (`uAlphaMask != 0`) instead of forcing `g_mipBias = -10.0` (Mip 0), matched `g_mipBias` identically in `zprepass_mdi_masked.frag` so Z-prepass and color pass no longer punch sky-clear-color holes, and stopped `uViewMode == 9` (Mipmap Debug) from hiding masked foliage mip levels.
- **Fixed `_OSSR` foliage specular layout:** Mapped `_OSSR` textures to non-metallic layout `3` (`metallic = 0`) to eliminate shiny/metallic foliage sparkles.
- **Improved HLOD0 tree impostor harvesting & suppression:** Extended `unloadedTreeL0Cells` to `HierarchicalLevel <= 1` and widened suppression search radius for large/asymmetric canopies (`radius > 8m` → `±12m`).
- **Fixed dark `BP_Hera_Tree_BlackPine_Classic` `[LOD0]` (and sibling pre-colored trees):** Removed duplicate `* uBaseColorTint` multiplication in `shader_mdi.frag` and `shader.frag`, recalibrated `Material.cs` dark-leaf lift (`0.45 / luma`, cap `2.15f`), and prevented `MaterialCache.GetOrCreateWithCustomColor` from overwriting calibrated dark-leaf lifts (> `1.05f`) with darkening Blueprint CDO tints.
- **Fixed 3D grass color mismatch:** Unified `foliage.vert` and `foliage.frag` to sample `uRvtBiomeTex` at `fRootPos.xz` mip 0 with matching threshold `baked.a >= 0.24` (eliminating the `0.24–0.35` neon-green dead zone), guarded `uTerrainGrassBrightness`/`uTerrainSaturation`/`uTerrainBrightness` with `if (!usedBakedRvt)` (eliminating `1.44×` double brightness), softened double root-tip contrast, neutralized hardcoded green SSS tint, and suppressed grass on `localMud`/`localFarm`.
- **Fixed black dotted seams between terrain blocks (preserving `Mip 0..4` Auto LOD):** Flipped all 4 landscape skirt windings to outward CCW, increased solid-border skirt drop (`1.2m → 4.5m`, keeping `EdgeSpanSolid` protecting caves/cenotes), and prevented `landscape.frag` from inverting upward normals (`N.y < 0.0`) on exposed back-facing skirts.

### Inspect Tools & Safe Debug Logging
- **Upgraded Inspect HUD bar:** Added **Copy** (copies entire inspect row), **Probe** (copies & logs full texture/mip/sRGB/chroma/luma/HLOD/cell/lighting diagnostic dump), and **HLOD↔Obj** (unloads selected object and reveals its cell's HLOD, or restores detail from HLOD).
- **Added `DebugSessionLogger`:** Non-blocking background buffered logger writing startup `.utoc` stage timings, CPU%/App CPU%/RAM/Commit/GPU% telemetry, drawcall stats, and Inspect probes to `X:\_BACKUP\_KÓDOVÁNÍ\FortniteViewer\debug logs` (with automatic fallback to `%LocalAppData%`). Fixed 12h `hh` → 24h `HH` in `InfoService.cs`.
- **Stored `Texture2D.MipCount` and `IsSrgb`** for accurate Inspect Probe reporting. Added `DC` (draw calls) and `App CPU%` directly to the live viewport status bar.
- **Version sync:** Bumped to `4.2.4` across `FortnitePorting.csproj`, `Directory.Build.props`, `app.manifest`, `Cargo.toml`, `CHANGELOG.md`, and `README.md`.

## [4.2.3] - 2026-12-18

### Stability, AMD/Intel Compatibility & Shader Fixes
- **Fixed `ShaderProgram` compile/link checking:** Check `GL_COMPILE_STATUS` and `GL_LINK_STATUS` instead of throwing on harmless driver warning logs; properly dispose shader resource streams and handle missing resources/unsupported shader types.
- **Fixed GLSL NaN/UB hazards across MDI, legacy & water shaders:** Guarded `DistributionGGX`/`GeometrySchlickGGX` denominators in `shader_mdi_opaque.frag`, clamped `NdotV` before `pow(1.0 - NdotV, ...)` in `shader_mdi.frag`, `shader_mdi_opaque.frag`, `shader.frag`, and `water.frag`, and guarded degenerate tangent orthogonalization.
- **Fixed sRGB Octahedral Impostor Z-prepass mismatch:** Added missing `abs()` on `mat.baseColorTint.w` in `zprepass_mdi_masked.vert` so sRGB impostor atlases match the color pass under `DepthFunc.Equal`.
- **Fixed emissive color-space mismatch in MDI shaders:** Converted `emTex` from sRGB to linear HDR (`pow(..., 2.2)`) in `shader_mdi.frag` and `shader_mdi_opaque.frag` to match legacy `shader.frag`.
- **Fixed `Texture2D` upload safety:** Added `TextureMaxLevel = 0` on 1×1 fallback uploads, probed/clamped `GL_MAX_TEXTURE_MAX_ANISOTROPY`, and fixed BGRA channel order in `AnalyzeRgbaChromaAndLuma`.
- **Fixed `ShadowMap` zenith degeneracy** (`up = UnitZ` when sun is nearly vertical) and **Bloom/Glare uninitialized texture binding** in `SceneFramebuffer`.

### Rendering, Culling, Native Rust & Memory Leaks
- **Fixed missing shadows on mirrored (CW) meshes** in `ExecuteShadowBatchesMdi` and filtered non-shadow-proxy translucent meshes in `StaticMeshRenderer.RenderShadow`.
- **Fixed Rust `fv_build_render_batches` missing null checks** (`cx_ptr`, `cy_ptr`, `cz_ptr`, `radii_ptr`) and **fixed `fv_cull_foliage_chunks` dropping nearby chunks** when more than 192 chunks are visible by keeping the closest chunks before sorting.
- **Eliminated double SSR blit per frame** (skip redundant copy when `HasValidSsrCopy` is true and only copy in `Lit` mode) and **fixed Overdraw Heatmap** being flattened by Z-Prepass.
- **Fixed squared mouse sensitivity** (`Sensitivity²`) in `RenderingXContext` on both Windows and non-Windows input paths.
- **Fixed `SSBO<T>.Fill` per-frame GPU buffer reallocation** by using `GL.BufferSubData` when capacity is unchanged (fixes `SkeletalMeshRenderer` bone buffer churn).
- **Fixed `FindClosestRayAabbHit` cardinal ray bug** (`1e6f` → `float.PositiveInfinity`).
- **Fixed GPU/RAM/handle leaks:** Cleaned up `BakedRvt`, `AtmosphereUbo`, `MeshRenderSystem`, `BindlessTextureManager`, `StaticMeshGeometryCache` (including `ImpostorLodGeometry`), and `TextureCache` on render loop exit; fixed leaked texture on early return in `BakeRvtFromTerrain`; expanded `Texture._boundTextureHandles` to `24` and reset `_handle = 0` on `Delete()`; switched material SSBO to `DynamicDraw`; added `PdhCloseQuery` cleanup in `SystemStorageMonitor`; fixed `_activeDragHandler`/`_activeInspectHandler` leaks in `ModelPreviewWindowModel`.

### Loading, Material Classification, UI/UX & Settings
- **Fixed current-map terrain texture starvation** in `LoadMapTerrain` (`AddPrioritized` no longer drops current-map assets behind 10 unrelated maps) and **fixed HLOD static mesh cache-key mismatch** (`Contains(path, 0) || Contains(path, 1)`).
- **Fixed false-positive substring classification** using whole-token matching for ambiguous short words: `Fir` no longer matches `Fire`/`FirstAid`, `Tree` no longer matches `Street`, `Net` != `Planet`, `Ice` != `Office`/`Police`, `Wood` != `RedWood`, `Red` != `Weathered`/`Layered`/`Colored`, etc. Also fixed `Material.Bind()` fast-path check to include layers 2/3.
- **Fixed `SettingsService.Load()` aborting on first read-only property** (`return` → `continue`), added atomic temp-file writes, 24-hour `HH` backup timestamp, and `File.Exists` guard in `Reset()`.
- **Fixed `AppService` file/folder dialogs on non-ASCII/special paths** (using `TryGetLocalPath()`), fixed `Restart()` (`Environment.ProcessPath`), fixed `Program.cs` second-instance `IndexOutOfRangeException` on empty `args`.
- **Fixed UI/UX bugs:** `ScrubSlider` `PointerReleasedEventArgs` mismatch, `Free Unused RAM` no longer destroys an open 3D scene, `UnloadSceneAndFreeRamAsync` resets all stale HUD/state fields, `RefreshStorageMonitorAsync` manual/post-clear refresh bypasses 4s throttle, `AppWindow` modal click-through & scrollable stack traces, `AssetsView` inverted `GridSplitter`, `InstallationSettingsView` double spacebar, `ConsoleView` horizontal scrollbar for long errors, `WindowTitleBar` left-click guard + double-click maximize, `VirtualizingWrapPanel` division-by-zero when viewport < item width, `WindowBase.BringToTop()` restores minimized windows, `FortniteBuildDetector` excludes `.sig` and skips non-ready/non-fixed drives, and fixed `(+0.000;-0.000;0.000)` delta format in `SelfTestRunner.ScopedTests`.
- **Version sync:** Synchronized version to `4.2.3` across `FortnitePorting.csproj`, `Directory.Build.props`, `app.manifest`, `Cargo.toml`, and `README.md`.

## [4.2.2] - 2026-12-14

### Foliage, Impostors & Winter Snow Parity
- **Fixed `BP_Hera_Tree_BlackPine_Classic` foliage & impostor mismatch:** Added a luminance-calibrated pre-colored foliage lift (`0.32 / AverageSrgbLuma`, up to `1.58x`) so dark `T_Hera_BlackPine_Leaf_Fallback` LOD0 needles match their octahedral HLOD, and stopped `MI_SM_Hera_BlackPine_B_Impostor`'s near-white `BaseColor Multiplier` from chalk-whitening the pine impostor atlas.
- **Fixed sand/red-clay bleed on pre-colored impostors (`CoconutPalm_A_FB`, `BananaTree_D_A`, `BanyanTree_FB`):** Upgraded `Texture2D` saturation/luma analysis across 1024 compressed blocks and tagged pre-colored canopies (`GetRvtMode()` = `7`/`9`) plus per-texel neutrality checks in `shader_mdi.frag` so pre-colored palm, banana, and banyan impostors keep their natural green foliage regardless of underlying ground/sand/autumn colors while grayscale atlases (`Pine1`, `Oak`, `Alder`) still receive explicit and biome tints.
- **Fixed `T_Hera_BananaTree_Leaves_N_D` purple leaves:** Added `_D` to the explicit diffuse suffix allowlist in `MaterialMappings.IsLikelyNonDiffuseTextureName` before the `_N_` normal-map check so `Banana_Tree_D_A` LOD0 resolves its real green leaf texture.
- **Fixed winter snow frosting on `BP_Hera_Pine_Large_A_A_Boreal_C` & snow trees:** Propagated explicit snow trunk/material overrides (`MI_Pine_Trunk_snow_NonNanite`) across foliage and impostor slots on the same mesh (`StaticMeshRenderer.PropagateSnowOverrideToFoliageSlots` + `MaterialCache.GetOrCreateWithSnowOverride`), decoupled Blueprint CDO alpha (`1.0f`) from snow detection, and relaxed `uRvtMap` snow chroma/luminance thresholds for edge & cool-blue snow in both `shader_mdi.frag` and `shader.frag`.

### World Partition HLODs, Terrain LOD & Culling Performance
- **Fixed disappearing Vega MegaWall HLODs at distance:** Isolated indestructible macro HLOD0 structures (`LargeIndestructible`, `MegaWall`, `Waterfall`, `Dam_`, `NeverDistanceCull`) into dedicated persistent macro cells in `MeshRenderSystem` so `256m` building `HLOD1` tiers never silence them at long distances while still hiding them cleanly up close behind full-height loaded detail meshes.
- **Terrain Auto LOD Aggressiveness & Mip 4 Coarse LOD:** Expanded `PrepareLandscapeData`, `landscape.vert`, and `zprepass_terrain.vert` with 5 smooth geomorph levels (`Mip 0..4`, `steps = [1, 2, 4, 8, 16]`, `vec4 aMorphDelta`) and added the **Auto LOD Aggressiveness** slider (`1.0x–5.0x`, default `2.0x`) under Terrain Mesh Quality to drastically cut far terrain triangle counts.
- **Smart HLOD & Octahedral Tree Impostor Culling (Rust AVX2 + C#):** Extended `NativeCuller` / `lib.rs` with distance + screen-pixel culling for small HLOD props (`HlodSmallCullDistance = 1100 m`, `HlodSmallCullMaxRadius = 10.0 m`) and distant octahedral HLOD trees (`ImpostorTreeCullDistance = 1750 m`) via `_soaFlags` bits `6–7`, while keeping `MegaWall`/macro landmarks (`FlagStructural`) exempt.
- **Map & Camera Defaults:** Set `Vega_Terrain` default Sand Brightness to **`1.40x`** and doubled default `CameraFarClip` (`12,000 m -> 24,000 m`, max `60,000 m`, ortho `16,000 m`) so expansive map vistas render without premature far-clipping.

## [4.2.1] - 2026-12-13

### Terrain, RVT & Shader Fixes
- **Fixed invisible 3D terrain when `Backface Culling` is enabled:** Disabled backface culling in both Terrain Z-Prepass and Terrain Color Pass (`StaticMeshRenderer.BeginTerrainPass` / `EndTerrainPass`), and matched `PolygonOffsetFill(1.5, 2.5)` in Terrain Z-Prepass (`MeshRenderSystem`) so 100% of terrain fragments pass `DepthFunction.Lequal`.
- **Fixed `uViewMode == 10` collision:** Moved `ERenderViewMode.VfxDebug` from `10` to `11` across `RenderSettings` and all 5 shaders (`landscape.frag`, `shader_mdi_opaque.frag`, `shader_mdi.frag`, `shader.frag`, `foliage.frag`), reserving `uViewMode == 10` exclusively for `Scene.BakeTerrainRvt` — restoring authentic RVT grass/rock colors and snow-biome detection.
- **Calibrated snow-biome tree frosting:** Widened `uRvtMap` snow detection thresholds in `shader_mdi.frag` and `shader.frag` for both HLOD octahedral impostors and 3D LOD foliage while keeping warm beach sand un-frosted.

### Vega / Hera Materials, Foliage & Inspect UX
- **Fixed `MI_Vega_Rock_PARENT` wrong normal/AO texture:** Rejected non-diffuse (`*_N`, `*_MSK`, `*_ORM`) textures in `UBuildingTextureData` preparation (`ModelPreviewWindowModel`, `MaterialCache`) and promoted valid `TD[1]` tileable diffuse (`T_Vega_Rock_Classic_A_A_D`) to layer 0 when `TD[0]` only provides baked normal/mask maps.
- **Fixed `MI_Hera_BananaTree_C_FB_Bark` & `MI_Hera_BlackPine_B_F_Bark`:** Added `Trunk_BaseColor` / `Bark_BaseColor` / `Bark_Normal` / `Bark_Specular` mappings in `Material.cs` and populated `DiffuseTexName`/`NormalTexName`/`SpecularTexName` in the trunk pre-pass.
- **Brightened `BP_Hera_Tree_BlackPine_Classic` foliage (~1.7x):** Added a pre-colored 3D foliage brightness lift in `MaterialCache.GetOrCreateWithCustomColor` so dark pine needle textures are not crushed by dark instance tints.
- **Data-driven `BuildingTextureData` tinting:** Allowed `TintColor` on low-saturation (`IsLowSaturation`) `BuildingTextureData` diffuse textures without multiplying legacy tints onto already-colored textures.
- **Upgraded Inspect (`I`) Tool:** Replaced ray-AABB picking and 1px wire box with pixel-exact 5×5 GPU ID picking (`R32i`), live render-thread hover polling (`GLFW.GetCursorPos`), and screen-space `R8` silhouette outlines (pulsing cyan-white on hover, steady vivid gold-orange on selection).

## [4.2.0] - 2026-12-13
- Fixed HLOD world-space AABB cell switching (`GetWorldAabb`), persistent structural actor suppression, `DFX_*`/graffiti filtering, `VFX Debug` mode, `Inspect (I)` mode, `Backface Culling` default ON, and map-aware terrain brightness defaults.

## [4.1.0] - 2026-12-07

### Universal Data-Driven UE5 Terrain, Biomes & Materials
- **Removed hidden minimap blending:** `Real Game Textures (UE5 Files)` (now default) and `Procedural UE5` render strictly from authentic UE5 terrain textures, weightmaps, biome maps, and material parameters. Minimap projection only activates when explicitly selected (`Weightmaps + Minimap` or `Minimap Only`).
- **Map-native UE5 Biome Grass Color Maps (`T_*BiomeGrass01`):** Automatically discovers and binds real UE5 biome color maps (e.g., `T_HeraBiomeGrass01` for `Hera_V2` RedWoods/Desert/Archipelago/Chaparral and `T_HermesBiomeGrass01` for `Hermes` Sakura/Wetlands/Goldlands) using exact `BiomeTextureWorldUV` projection.
- **2x2 Quad Atlas & Single-Quadrant Biome Masks:** Automatically distinguishes modern 2x2 Quad Atlas biome masks (`T_Vega_BiomeMask` QuadA/B/C channels for Farmland, Coastal, Slurp, Boreal, Autumn, Yellow) from classic single-quadrant masks (`T_Delilah_BiomeMask` Cherry/Volcano/Desert) without hardcoded map checks.
- **Eliminated chalk-white roads and gravel:** Fixed UE5 linear-multiplier math (`ScreeColor_Grasslands`, `SandColor_Grasslands`) by multiplying against the measured real diffuse texture average, dropping non-snow chalk-white land pixels to `0.02%` across `Vega_Terrain`, `Hera_V2`, `Hermes`, and `Delilah_Terrain`.
- **Fixed 240-meter vertical terrain skirt walls:** Scaled landscape component skirts in world space (`1.2m`) and skipped skirts along `LandscapeVisibility` cave/POI hole cutouts (fixing underground Cenote interiors on `Vega_Terrain`).
- **Fixed `CMaterialParams2.Textures` resolution (`ILoadableObject`):** Resolved base `UMaterial` and MIC textures properly via `Load<UTexture2D>()`, cutting missing diffuse materials on `Vega_Terrain` from 28 to 12 and on `Hera_V2` to 5.
- **Improved snow slopes, foliage & water classification:** Snow blends naturally onto sloped mountain rock faces; `ULandscapeGrassType` (`LGT_*`) filename matching suppresses grass on snow/asphalt; `Watercraft`/`RiverSign` props are excluded from water-surface shaders; Alder bark diffuse textures ending in `_diffuse` are no longer filtered as normal maps.

### Stability, Performance & Automated Verification
- **Fixed native `0xC0000005` crash in `Texture2D.Generate()`:** Added buffer length validation, `fixed` pointer pinning for `GL.TexImage2D`/`GL.CompressedTexImage2D`, and safe 1x1 fallback.
- **Eliminated 87,500+ log warnings:** Changed `VectorPrimitiveDataIndexValues` deserialization from `short[]` to `int[]`, removing ~10 MB of redundant disk log spam per map load.
- **Automated Biome Ground-Truth SafeCheck (`biome_truth_comparison.png`):** Added side-by-side visual marker verification comparing our 0%-minimap 3D terrain bake against official UE5 minimaps / biome color maps plus chalk-white road detection.
