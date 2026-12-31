# Debug, Inspection & Performance Tools (`v4.2.30`)

## PowerShell Developer Toolbelt (`scripts/`)
All scripts resolve paths dynamically from `$PSScriptRoot` (no hardcoded machine paths) and must run `FortnitePorting.exe` **outside sandbox** (`Start-Process -Wait -PassThru` is built in).

```powershell
# 1. Build Release (+ optional Rust DLL + version sync check)
.\scripts\build-release.ps1 -CheckVersionSync

# 2. Clean source-only backup into backups/vX.Y.Z/
.\scripts\backup-source.ps1

# 3. Scan live Fortnite VFS -> TestOutput/pak_catalog/pak_catalog.{txt,json}
.\scripts\update-pak-catalog.ps1

# 4. Fast VFS search (~0.7–1.5 s, no 3D window)
.\scripts\find-asset.ps1 -Path "FortniteGame/Content/UI" -Depth 2 -Limit 40
.\scripts\find-asset.ps1 -Query "ChainLink_Tarp" -Class material
.\scripts\find-asset.ps1 -Plugin "Vega" -Class mesh -Query "MegaWall"

# 5. Deep pak inspection (Materials, SM, SK, BP/TD, LGT, DataTable, Niagara, Texture2D)
.\scripts\inspect-assets.ps1 -Assets "BP_AlleyTown_Fence_Barbed_Tarp_A_A_A,SM_Hermes_Wildflower_A_A" -Map Vega_Terrain -OutName fence_check.txt

# 6. Visual render check (standalone asset OR fast world-coordinate snapshot)
.\scripts\test-asset.ps1 -Assets "SM_MegaWall_Wall_Top_A_A" -Views "Lit,Unlit,Normals"
.\scripts\test-asset.ps1 -Map Vega_Terrain -Pos "-336.1,8.9,181.7,111.9,-29.2" -Views "Lit,WpoDebug"

# 7. Deterministic 6-scenario GPU benchmark + JSON baseline diff
.\scripts\perf-bench.ps1 -Map Vega_Terrain -SaveBaseline   # save new baseline
.\scripts\perf-bench.ps1 -Map Vega_Terrain                 # compare against baseline.json
```

## CLI Flags (`SelfTestRunner.cs`)
- `--test-scope=<name>`: `pak-catalog`, `pak-search`, `asset-inspect`, `asset-render`, `perf-bench`, `v4226-audit`, `farm-align`, `farm-pak-audit`, `detail-audit`, `missing-audit`, `hlod`, `terrain`, `overdraw-verify`, `atmosphere-verify`, `slurp-cliff-audit`, `skins`, `vehicles`.
- Filters: `--map=<Name>`, `--asset=<csv>`, `--pos=<x,y,z[,yaw,pitch]>`, `--query=<substr_or_/regex/>`, `--path=<prefix>`, `--depth=<1..6>`, `--limit=<N>`, `--class=<hint>`, `--plugin=<name>`, `--views=<csv>`, `--out-name=<file>`, `--test-out=<dir>`, `--save-baseline`, `--baseline=<path>`.

## In-App Debug Tools
- **Inspect Mode (`I`):** pixel-exact `5×5` `R32i` GPU picking, cyan-white pulsing hover outline, gold selection outline, HUD readout with Actor, LOD, Material, Diffuse/Normal/Specular, Tint, `Pos`/`Rot`, plus one-click `Copy Row` / `Copy Probe` / `Toggle HLOD`.
- **Debug View Modes (`ERenderViewMode`):**
  - `0` Lit, `1` Unlit/Albedo, `2` No Textures, `3` Wireframe, `4` Normals, `5` UV Checker, `7` Overdraw Heatmap (`Raw` vs depth-tested `Effective`), `8` LOD + HLOD, `9` Mipmaps, `11` VFX Debug, `12` Terrain LODs, `13` Ocean LODs, `14` Fog & Clouds, `15` Poly/Vertex Density, **`16` WPO Distance (Green = active `< WpoMaxDist`, Red = culled `>= WpoMaxDist`, Dark Grey = static)**.

## Log & Output Locations
- CLI outputs: `TestOutput/<scope>/` (old loose files archived in `TestOutput/_archive_legacy/`).
- Runtime PerfLogger: `debug logs/`.
- Serilog logs: `X:/Games/FortnitePorting/Logs`.
- Reference screenshots: `docs/references/chapter8_vega/`.
