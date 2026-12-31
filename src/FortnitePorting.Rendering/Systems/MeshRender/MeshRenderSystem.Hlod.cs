using System.Runtime.InteropServices;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Extensions;
using FortnitePorting.Rendering.Renderers;

namespace FortnitePorting.Rendering.Systems;

public partial class MeshRenderSystem
{
    private struct HlodCellEntry
    {
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public float SwitchDistMeters;
        public bool Is256Block;
        public bool Is256Footprint;
        public bool IsPersistentMacroHlod;
        public int ParentBlockCellId;
        public int GridX;
        public int GridZ;
        public int DetailMeshCount;
        public int ChildHlod1Count;
        public int ChildDetailCount;
        public bool HasDetailMeshes;
        public bool HasHlod1;
        public bool HasHlod2;
        public bool HasChildDetail;
        public bool HasChildHlod1;
        public float LastMinDist;
        public float DetailMaxY;
        public float Hlod1MaxY;
        public float Hlod2MaxY;
    }

    private readonly List<HlodCellEntry> _hlodCells = [];
    private readonly Dictionary<(int Gx, int Gz, byte TierKind), int> _hlodGridLookup = [];
    private readonly List<(float MinX, float MinZ, float MaxX, float MaxZ)> _loadedDetailBounds = [];
    private byte[] _cellActiveTiers = [];
    private int _impostorTreeCellId = -1;
    private int[] _lastFrameCellVisDetail = [];
    private int[] _lastFrameCellVisHlod = [];
    public bool TrackCellVisibilityDiagnostics { get; set; }
    public int TotalHlodCellCount => _hlodCells.Count;
    public int HlodProxyCellCount { get; private set; }
    public int ActiveHlodCellCount { get; private set; }
    public int IslandImpostorTreeCount { get; private set; }
    public int SuppressedDuplicateImpostorTreeCount { get; private set; }

    public (int CellId, Vector3 Center, byte ActiveTier, int DetailCount, bool HasHlod1)[] GetDiagnosticHlodCellsWithDetailAndProxy()
    {
        EnsureSortedRenderList();
        var res = new List<(int, Vector3, byte, int, bool)>();
        for (var c = 0; c < _hlodCells.Count; c++)
        {
            var cell = _hlodCells[c];
            if (cell.Is256Block || c == _impostorTreeCellId) continue;
            if (!cell.HasDetailMeshes || !cell.HasHlod1) continue;
            var center = (cell.BoundsMin + cell.BoundsMax) * 0.5f;
            var tier = c < _cellActiveTiers.Length ? _cellActiveTiers[c] : (byte)0;
            res.Add((c, center, tier, cell.DetailMeshCount, cell.HasHlod1));
        }
        return res.ToArray();
    }

    public (byte ActiveTier, int VisibleDetailInCell, int VisibleHlodInCell) GetLastFrameCellVisibility(int cellId)
    {
        var tier = (cellId >= 0 && cellId < _cellActiveTiers.Length) ? _cellActiveTiers[cellId] : (byte)0;
        var det = (cellId >= 0 && cellId < _lastFrameCellVisDetail.Length) ? _lastFrameCellVisDetail[cellId] : 0;
        var hlod = (cellId >= 0 && cellId < _lastFrameCellVisHlod.Length) ? _lastFrameCellVisHlod[cellId] : 0;
        return (tier, det, hlod);
    }

    private static int FloorDiv2(int v) => v >= 0 ? (v / 2) : ((v - 1) / 2);

    public void SetLoadedDetailCellBounds(IEnumerable<(float MinX, float MinZ, float MaxX, float MaxZ)> bounds)
    {
        _loadedDetailBounds.Clear();
        _loadedDetailBounds.AddRange(bounds);
        _renderListDirty = true;
    }

    public void ClearLoadedDetailCellBounds()
    {
        _loadedDetailBounds.Clear();
    }

    private bool OverlapsExplicitDetailCell(float minX, float minZ, float maxX, float maxZ)
    {
        // Shrink test cell slightly (8m margin) so adjacent cell borders never falsely mark an unloaded neighbor as detail-loaded!
        var cxMin = minX + 8f;
        var czMin = minZ + 8f;
        var cxMax = maxX - 8f;
        var czMax = maxZ - 8f;
        for (var i = 0; i < _loadedDetailBounds.Count; i++)
        {
            var b = _loadedDetailBounds[i];
            if (b.MaxX >= cxMin && b.MinX <= cxMax && b.MaxZ >= czMin && b.MinZ <= czMax)
                return true;
        }
        return false;
    }

    private bool IsPointInsideExplicitDetailCell(float x, float z, float padMeters = 2f)
    {
        for (var i = 0; i < _loadedDetailBounds.Count; i++)
        {
            var b = _loadedDetailBounds[i];
            if (x >= b.MinX - padMeters && x <= b.MaxX + padMeters && z >= b.MinZ - padMeters && z <= b.MaxZ + padMeters)
                return true;
        }
        return false;
    }

    public void ResetHlodCells()
    {
        _hlodCells.Clear();
        _hlodGridLookup.Clear();
        _cellActiveTiers = [];
        _impostorTreeCellId = -1;
        HlodProxyCellCount = 0;
        ActiveHlodCellCount = 0;
        IslandImpostorTreeCount = 0;
        SuppressedDuplicateImpostorTreeCount = 0;
    }

    public int RegisterOrGetHlodCell(
        Vector3 worldPos,
        float cellSizeMeters = 128f,
        float switchDistMeters = 420f,
        bool isHlodProxy = false,
        float worldRadius = 0f,
        byte hlodTier = 0,
        bool hasExplicitGrid = false,
        int explicitGx = 0,
        int explicitGz = 0,
        float explicitCellSize = 0f,
        bool isImpostorOnly = false,
        float aabbMaxY = float.NaN,
        bool isPersistentMacro = false)
    {
        if (isImpostorOnly)
        {
            if (_impostorTreeCellId < 0)
            {
                _impostorTreeCellId = _hlodCells.Count;
                _hlodCells.Add(new HlodCellEntry
                {
                    BoundsMin = new Vector3(-20000f, -2000f, -20000f),
                    BoundsMax = new Vector3(20000f, 2000f, 20000f),
                    SwitchDistMeters = 0f,
                    Is256Block = false,
                    ParentBlockCellId = -1,
                    GridX = int.MinValue,
                    GridZ = int.MinValue,
                    DetailMeshCount = 0,
                    HasDetailMeshes = false,
                    HasHlod1 = true,
                    HasHlod2 = false,
                    LastMinDist = float.MaxValue
                });
                HlodProxyCellCount++;
            }
            return _impostorTreeCellId;
        }

        var is256Footprint = hlodTier >= 2 || (hasExplicitGrid && explicitCellSize >= 255f);
        var is256Block = !isPersistentMacro && is256Footprint;
        var effSize = is256Footprint ? 256f : 128f;
        var useExplicit = hasExplicitGrid && explicitCellSize >= 64f && explicitCellSize < 511f;
        var gx = useExplicit ? explicitGx : (int)MathF.Floor(worldPos.X / effSize);
        var gz = useExplicit ? explicitGz : (int)MathF.Floor(worldPos.Z / effSize);
        var tierKind = isPersistentMacro ? (byte)2 : (is256Block ? (byte)1 : (byte)0);
        var key = (gx, gz, tierKind);

        if (!_hlodGridLookup.TryGetValue(key, out var cellId))
        {
            cellId = _hlodCells.Count;
            _hlodGridLookup[key] = cellId;
            // Exact canonical UE5 grid cell AABB in XZ so detail and HLOD share identical switch distance!
            var minX = gx * effSize;
            var maxX = (gx + 1) * effSize;
            var minZ = gz * effSize;
            var maxZ = (gz + 1) * effSize;
            if ((is256Block || isPersistentMacro) && isHlodProxy && worldRadius > 10f)
            {
                var rPad = MathF.Min(worldRadius, 300f);
                minX = MathF.Min(minX, worldPos.X - rPad);
                maxX = MathF.Max(maxX, worldPos.X + rPad);
                minZ = MathF.Min(minZ, worldPos.Z - rPad);
                maxZ = MathF.Max(maxZ, worldPos.Z + rPad);
            }
            var isDet = !isHlodProxy && hlodTier == 0;
            var topY = !float.IsNaN(aabbMaxY) ? aabbMaxY : (worldPos.Y + MathF.Min(MathF.Max(worldRadius, 0f), 12f));
            _hlodCells.Add(new HlodCellEntry
            {
                BoundsMin = new Vector3(minX, worldPos.Y - 40f, minZ),
                BoundsMax = new Vector3(maxX, worldPos.Y + 80f, maxZ),
                SwitchDistMeters = switchDistMeters,
                Is256Block = is256Block,
                Is256Footprint = is256Footprint,
                IsPersistentMacroHlod = isPersistentMacro,
                ParentBlockCellId = -1,
                GridX = gx,
                GridZ = gz,
                DetailMeshCount = isDet ? 1 : 0,
                HasDetailMeshes = isDet,
                HasHlod1 = hlodTier == 1,
                HasHlod2 = hlodTier >= 2,
                LastMinDist = float.MaxValue,
                DetailMaxY = isDet ? topY : -1e6f,
                Hlod1MaxY = (isHlodProxy && hlodTier == 1) ? topY : -1e6f,
                Hlod2MaxY = (isHlodProxy && hlodTier >= 2) ? topY : -1e6f
            });
            if (isHlodProxy) HlodProxyCellCount++;
        }
        else
        {
            var entry = _hlodCells[cellId];
            if (worldPos.Y - 20f < entry.BoundsMin.Y) entry.BoundsMin.Y = worldPos.Y - 20f;
            if (worldPos.Y + 40f > entry.BoundsMax.Y) entry.BoundsMax.Y = worldPos.Y + 40f;
            if (is256Block && isHlodProxy && worldRadius > 10f)
            {
                var rPad = MathF.Min(worldRadius, 300f);
                if (worldPos.X - rPad < entry.BoundsMin.X) entry.BoundsMin.X = worldPos.X - rPad;
                if (worldPos.X + rPad > entry.BoundsMax.X) entry.BoundsMax.X = worldPos.X + rPad;
                if (worldPos.Z - rPad < entry.BoundsMin.Z) entry.BoundsMin.Z = worldPos.Z - rPad;
                if (worldPos.Z + rPad > entry.BoundsMax.Z) entry.BoundsMax.Z = worldPos.Z + rPad;
            }
            if (!isHlodProxy && hlodTier == 0)
            {
                entry.DetailMeshCount++;
                entry.HasDetailMeshes = true;
                var topYDet = !float.IsNaN(aabbMaxY) ? aabbMaxY : (worldPos.Y + MathF.Min(MathF.Max(worldRadius, 0f), 12f));
                if (topYDet > entry.DetailMaxY) entry.DetailMaxY = topYDet;
            }
            if (isHlodProxy)
            {
                var hadAny = entry.HasHlod1 || entry.HasHlod2;
                var topY = !float.IsNaN(aabbMaxY) ? aabbMaxY : (worldPos.Y + MathF.Min(MathF.Max(worldRadius, 0f), 12f));
                if (hlodTier == 1)
                {
                    entry.HasHlod1 = true;
                    if (topY > entry.Hlod1MaxY) entry.Hlod1MaxY = topY;
                }
                else if (hlodTier >= 2)
                {
                    entry.HasHlod2 = true;
                    if (topY > entry.Hlod2MaxY) entry.Hlod2MaxY = topY;
                }
                if (!hadAny && (entry.HasHlod1 || entry.HasHlod2)) HlodProxyCellCount++;
            }
            _hlodCells[cellId] = entry;
        }
        return cellId;
    }

    private void LinkHlod128To256Blocks()
    {
        var hasExplicitDetailSet = _loadedDetailBounds.Count > 0;
        for (var i = 0; i < _hlodCells.Count; i++)
        {
            var entry = _hlodCells[i];
            if (i == _impostorTreeCellId) continue;
            if (entry.Is256Block)
            {
                if (hasExplicitDetailSet && OverlapsExplicitDetailCell(entry.BoundsMin.X, entry.BoundsMin.Z, entry.BoundsMax.X, entry.BoundsMax.Z))
                {
                    entry.HasChildDetail = true;
                    _hlodCells[i] = entry;
                }
                continue;
            }
            // Strict universal HLOD safety: NEVER hide a cell's HLOD0 up close just because a single stray prop
            // or auto-loaded AlwaysLoaded/Macro actor overlapped this 128m cell!
            // Only consider detail loaded when the cell overlaps an explicitly loaded L0 spatial detail cell
            // (or has >= 6 detail meshes when no explicit bounds were provided).
            if (entry.IsPersistentMacroHlod)
            {
                // Macro indestructible HLOD0 layers (MegaWall, LargeIndestructible, Waterfall, Dam):
                // only hide up close when loaded L0 detail reaches comparable height; never silenced by distant HLOD1!
                var eff = entry.Is256Footprint ? 256f : 128f;
                var cMinX = entry.GridX * eff;
                var cMinZ = entry.GridZ * eff;
                var cMaxX = cMinX + eff;
                var cMaxZ = cMinZ + eff;
                var maxDetY = -1e6f;
                if (entry.Is256Footprint)
                {
                    for (var ox = 0; ox < 2; ox++)
                    for (var oz = 0; oz < 2; oz++)
                    {
                        if (_hlodGridLookup.TryGetValue((entry.GridX * 2 + ox, entry.GridZ * 2 + oz, (byte)0), out var subId))
                            maxDetY = MathF.Max(maxDetY, _hlodCells[subId].DetailMaxY);
                    }
                }
                else if (_hlodGridLookup.TryGetValue((entry.GridX, entry.GridZ, (byte)0), out var normId))
                {
                    maxDetY = _hlodCells[normId].DetailMaxY;
                }
                entry.DetailMaxY = maxDetY;
                entry.HasDetailMeshes = hasExplicitDetailSet
                    && OverlapsExplicitDetailCell(cMinX, cMinZ, cMaxX, cMaxZ)
                    && maxDetY >= entry.Hlod1MaxY - 14f;
                _hlodCells[i] = entry;
                continue;
            }
            if (hasExplicitDetailSet)
            {
                var cMinX = entry.GridX * 128f;
                var cMinZ = entry.GridZ * 128f;
                entry.HasDetailMeshes = OverlapsExplicitDetailCell(cMinX, cMinZ, cMinX + 128f, cMinZ + 128f);
                _hlodCells[i] = entry;
            }
            else if (entry.HasDetailMeshes)
            {
                entry.HasDetailMeshes = entry.DetailMeshCount >= 6;
                _hlodCells[i] = entry;
            }
        }

        foreach (var kv in _hlodGridLookup)
        {
            if (kv.Key.TierKind != 0) continue;
            var entryId = kv.Value;
            if (entryId == _impostorTreeCellId) continue;
            var bx = FloorDiv2(kv.Key.Gx);
            var bz = FloorDiv2(kv.Key.Gz);
            if (_hlodGridLookup.TryGetValue((bx, bz, (byte)1), out var blockId))
            {
                var entry = _hlodCells[entryId];
                entry.ParentBlockCellId = blockId;
                _hlodCells[entryId] = entry;

                var block = _hlodCells[blockId];
                if (entry.HasDetailMeshes) { block.HasChildDetail = true; block.ChildDetailCount++; }
                if (entry.DetailMaxY > block.DetailMaxY) block.DetailMaxY = entry.DetailMaxY;
                if (entry.HasHlod1) { block.HasChildHlod1 = true; block.ChildHlod1Count++; }
                _hlodCells[blockId] = block;
            }
        }
    }

    private static float DistanceToAabb(Vector3 p, Vector3 min, Vector3 max)
    {
        var dx = p.X < min.X ? min.X - p.X : (p.X > max.X ? p.X - max.X : 0f);
        var dy = p.Y < min.Y ? min.Y - p.Y : (p.Y > max.Y ? p.Y - max.Y : 0f);
        var dz = p.Z < min.Z ? min.Z - p.Z : (p.Z > max.Z ? p.Z - max.Z : 0f);
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private Vector3 _lastHlodCamPos = new(float.NaN);
    private float _lastHlodSw1 = -1f;
    private int _lastHlodMode = -1;
    private bool _lastHlodInclude;
    private int _lastHlodSceneVer = -1;

    private void UpdateHlodCellTiers(Vector3 camPos, RenderSettings settings)
    {
        var cellCount = _hlodCells.Count;
        if (cellCount == 0)
        {
            ActiveHlodCellCount = 0;
            return;
        }
        if (_cellActiveTiers.Length < cellCount)
            Array.Resize(ref _cellActiveTiers, Math.Max(cellCount, 64));

        var onlyHlods = settings.ObjectLodMode == 3 && settings.IsWorldScene;
        var includeHlods = (settings.IncludeHlods || onlyHlods) && settings.IsWorldScene;
        if (!includeHlods)
        {
            Array.Clear(_cellActiveTiers, 0, cellCount);
            ActiveHlodCellCount = 0;
            _lastHlodInclude = false;
            return;
        }

        var sw1 = settings.HlodSwitchDistance > 10f ? settings.HlodSwitchDistance : 505f;
        if (_lastHlodSceneVer == SceneVersion
            && _lastHlodInclude == includeHlods
            && _lastHlodMode == settings.ObjectLodMode
            && MathF.Abs(_lastHlodSw1 - sw1) < 0.1f
            && (camPos - _lastHlodCamPos).LengthSquared < 1.0f)
        {
            return;
        }
        _lastHlodSceneVer = SceneVersion;
        _lastHlodInclude = includeHlods;
        _lastHlodMode = settings.ObjectLodMode;
        _lastHlodSw1 = sw1;
        _lastHlodCamPos = camPos;
        var sw2 = sw1 * 2.15f;

        // Pass 1: initialize 256m block min distances & evaluate every 128m cell (tier 0 = Detail, tier 1 = HLOD0)
        for (var c = 0; c < cellCount; c++)
        {
            var cell = _hlodCells[c];
            var dist = DistanceToAabb(camPos, cell.BoundsMin, cell.BoundsMax);
            cell.LastMinDist = dist;
            _hlodCells[c] = cell;

            if (cell.Is256Block)
            {
                _cellActiveTiers[c] = 0; // decided in Pass 2
                continue;
            }

            if (c == _impostorTreeCellId)
            {
                _cellActiveTiers[c] = 1;
                continue;
            }

            if (!cell.HasHlod1)
            {
                _cellActiveTiers[c] = 0;
                continue;
            }

            // In "Only HLODs" mode OR whenever detail meshes aren't loaded for this cell, ALWAYS keep HLOD0 visible at ANY distance!
            if (onlyHlods || !cell.HasDetailMeshes)
            {
                _cellActiveTiers[c] = 1;
                continue;
            }

            var prev = _cellActiveTiers[c];
            if (prev == 0)
                _cellActiveTiers[c] = dist > sw1 * 1.03f ? (byte)1 : (byte)0;
            else
                _cellActiveTiers[c] = dist < sw1 * 0.97f ? (byte)0 : (byte)1;
        }

        // Propagate minimum distance of all child 128m cells up to their parent 256m HLOD1 block
        for (var c = 0; c < cellCount; c++)
        {
            var cell = _hlodCells[c];
            if (cell.Is256Block || cell.ParentBlockCellId < 0) continue;
            var pb = _hlodCells[cell.ParentBlockCellId];
            if (cell.LastMinDist < pb.LastMinDist)
            {
                pb.LastMinDist = cell.LastMinDist;
                _hlodCells[cell.ParentBlockCellId] = pb;
            }
        }

        // Pass 2: activate 256m HLOD1 (tier 2) whenever:
        //   (a) NO finer replacement (Detail or HLOD0) exists underneath this 256m block -> ALWAYS show HLOD1 at ANY distance (0m..inf)!
        //   (b) Otherwise, when the entire 256m block AND all child 128m cells are beyond sw2!
        var activeCount = 0;
        for (var c = 0; c < cellCount; c++)
        {
            var cell = _hlodCells[c];
            if (!cell.Is256Block) continue;
            if (!cell.HasHlod2 && !cell.HasHlod1)
            {
                _cellActiveTiers[c] = 0;
                continue;
            }
            if (cell.HasHlod1 && !cell.HasHlod2)
            {
                // Pure MainGrid_L1 256m HLOD0 block (e.g. MegaWall / Waterfall):
                // hide when overlapping detail meshes are loaded and reach comparable height
                var hasTallDetail = cell.DetailMaxY >= cell.Hlod1MaxY - 14f;
                var hasL1Detail = !onlyHlods && (cell.ChildDetailCount >= 1 || cell.HasChildDetail) && hasTallDetail;
                var prev1 = _cellActiveTiers[c];
                var show1 = !hasL1Detail || (prev1 == 1 ? cell.LastMinDist >= sw1 * 0.97f : cell.LastMinDist > sw1 * 1.03f);
                _cellActiveTiers[c] = show1 ? (byte)1 : (byte)0;
                if (show1) activeCount++;
                continue;
            }
            // Hide 256m HLOD1 up close whenever ANY child 128m HLOD0 or loaded detail quadrant exists to prevent rock/building overlap!
            var hasFinerChild = onlyHlods
                ? cell.HasChildHlod1
                : (cell.HasChildHlod1 || cell.HasChildDetail);
            bool useTier2;
            if (!hasFinerChild)
            {
                useTier2 = true;
            }
            else
            {
                var prev = _cellActiveTiers[c];
                useTier2 = prev == 2 ? (cell.LastMinDist >= sw2 * 0.97f) : (cell.LastMinDist > sw2 * 1.03f);
            }
            if (useTier2 && !(cell.HasHlod1 && cell.Hlod1MaxY > cell.Hlod2MaxY + 35f))
            {
                _cellActiveTiers[c] = 2;
                activeCount++;
            }
            else if (cell.HasHlod1 && (onlyHlods || !cell.HasChildDetail || cell.DetailMaxY < cell.Hlod1MaxY - 14f || cell.LastMinDist > sw1 * 1.03f || cell.Hlod1MaxY > cell.Hlod2MaxY + 35f))
            {
                _cellActiveTiers[c] = 1;
                activeCount++;
            }
            else
            {
                _cellActiveTiers[c] = 0;
            }
        }

        // Pass 3: enforce strict exclusivity — if a 256m block is in tier 2 (HLOD1), silence BOTH detail (0) AND HLOD0 (1) in all its child 128m cells,
        // EXCEPT when a child 128m HLOD0 cell has tall macro structures (e.g. MegaWall / Waterfall) absent from HLOD1!
        for (var c = 0; c < cellCount; c++)
        {
            var cell = _hlodCells[c];
            if (cell.Is256Block) continue;
            if (cell.ParentBlockCellId >= 0 && _cellActiveTiers[cell.ParentBlockCellId] == 2)
            {
                var parentCell = _hlodCells[cell.ParentBlockCellId];
                if (cell.HasHlod1 && cell.Hlod1MaxY > parentCell.Hlod2MaxY + 35f)
                {
                    _cellActiveTiers[c] = 1;
                    activeCount++;
                }
                else
                {
                    _cellActiveTiers[c] = 2;
                }
            }
            else if (_cellActiveTiers[c] == 1)
            {
                activeCount++;
            }
        }

        foreach (var kv in _forcedCellTiers)
        {
            if ((uint)kv.Key < (uint)_cellActiveTiers.Length)
                _cellActiveTiers[kv.Key] = kv.Value;
        }

        ActiveHlodCellCount = activeCount;
    }

    private readonly Dictionary<int, byte> _forcedCellTiers = new();
    private readonly HashSet<MeshComponent> _hiddenComponents = [];
    private readonly Dictionary<MeshComponent, byte> _hiddenOrigFlags = [];
    private readonly Dictionary<SpatialComponent, Transform> _origMovedTransforms = new(ReferenceEqualityComparer.Instance);
    private MeshComponent? _selectedInspectComponent;

    public int HiddenComponentCount => _hiddenComponents.Count;
    public int MovedObjectCount => _origMovedTransforms.Count;

    public bool IsEntryHidden(int entryIdx)
    {
        if (entryIdx < 0 || entryIdx >= _entries.Length) return false;
        return _hiddenComponents.Contains(_entries[entryIdx].Component);
    }

    public string HideEntryObject(int entryIdx)
    {
        if (entryIdx < 0 || entryIdx >= _entries.Length)
            return "No valid object selected.";

        ref var entry = ref _entries[entryIdx];
        if (entry.Renderer is GridRenderer or WaterRenderer || entry.StaticRenderer is { IsLandscape: true })
            return "Cannot hide grid, water, or terrain from object inspector.";

        var comp = entry.Component;
        var actorName = comp.Actor?.Name ?? "Object";
        if (!_hiddenComponents.Add(comp))
            return $"{actorName} is already hidden.";

        if ((uint)entryIdx < (uint)_soaFlags.Length)
        {
            _hiddenOrigFlags[comp] = _soaFlags[entryIdx];
            // Hide BOTH color pass (FlagShadowProxy) AND CSM shadow pass (FlagSkipShadow)!
            _soaFlags[entryIdx] |= (byte)(NativeCuller.FlagShadowProxy | NativeCuller.FlagSkipShadow);
        }
        entry.IsShadowProxy = true;
        entry.SkipShadow = true;
        if (SelectedInspectEntryIndex == entryIdx)
        {
            SelectedInspectEntryIndex = -1;
            _selectedInspectComponent = null;
        }
        if (HoveredInspectEntryIndex == entryIdx)
            HoveredInspectEntryIndex = -1;
        SceneVersion++;
        return $"Hidden {actorName} (mesh + shadow). Total hidden: {_hiddenComponents.Count}";
    }

    public string RestoreAllHiddenObjects()
    {
        if (_hiddenComponents.Count == 0 && _forcedCellTiers.Count == 0)
            return "No hidden objects to restore.";

        var restored = _hiddenComponents.Count;
        for (var i = 0; i < _entries.Length; i++)
        {
            var comp = _entries[i].Component;
            if (!_hiddenComponents.Contains(comp)) continue;
            if ((uint)i < (uint)_soaFlags.Length)
            {
                if (_hiddenOrigFlags.TryGetValue(comp, out var orig))
                    _soaFlags[i] = orig;
                else
                    _soaFlags[i] &= unchecked((byte)~(NativeCuller.FlagShadowProxy | NativeCuller.FlagSkipShadow));
            }
            _entries[i].IsShadowProxy = (uint)i < (uint)_soaFlags.Length && (_soaFlags[i] & NativeCuller.FlagShadowProxy) != 0;
            _entries[i].SkipShadow = (uint)i < (uint)_soaFlags.Length && (_soaFlags[i] & NativeCuller.FlagSkipShadow) != 0;
        }
        _hiddenComponents.Clear();
        _hiddenOrigFlags.Clear();
        _forcedCellTiers.Clear();
        SceneVersion++;
        return $"Restored {restored} hidden object(s) (mesh + shadows).";
    }

    private void RefreshEntryTransformCaches(int idx)
    {
        if (idx < 0 || idx >= _entries.Length) return;
        ref var entry = ref _entries[idx];
        var (bMin, bMax) = GetWorldAabb(entry.Component);
        var newCenter = (bMin + bMax) * 0.5f;
        var newRad = (bMax - bMin).Length * 0.5f;
        var transposed = Matrix4.Transpose(entry.Component.WorldMatrix);

        entry.Center = newCenter;
        entry.Radius = newRad;
        entry.BoundsMin = bMin;
        entry.BoundsMax = bMax;
        entry.TransposedWorld = transposed;
        if ((uint)idx < (uint)_soaCx.Length)
        {
            _soaCx[idx] = newCenter.X;
            _soaCy[idx] = newCenter.Y;
            _soaCz[idx] = newCenter.Z;
            _soaRadius[idx] = newRad;
        }
        // CRITICAL: NativeCuller.BuildRenderBatches reads _soaTransposedMatrices straight into the GPU SSBO
        // for color, Z-prepass, and CSM shadows — updating only entry.TransposedWorld left static meshes frozen!
        if ((uint)idx < (uint)_soaTransposedMatrices.Length)
            _soaTransposedMatrices[idx] = transposed;
    }

    private static Actor? ResolveDraggableGroupActor(Actor? startActor)
    {
        if (startActor is null) return null;
        var cur = startActor;
        while (cur is not null)
        {
            var rootName = cur.RootComponent?.Name;
            if (string.Equals(rootName, "LobbyCharacterRoot", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rootName, "LobbyCompanionRoot", StringComparison.OrdinalIgnoreCase))
                return cur;
            var parent = cur.Parent;
            if (parent is null || parent.Parent is null) break;
            if (parent.Name.StartsWith("BP_", StringComparison.OrdinalIgnoreCase)
                || parent.Children.Count > 24)
                break;
            if (parent.RootComponent is SpatialComponent)
                cur = parent;
            else
                break;
        }
        return cur;
    }

    private static bool IsActorDescendantOf(Actor? candidate, Actor ancestor)
    {
        var cur = candidate;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = cur.Parent;
        }
        return false;
    }

    public string ResetAllObjects()
    {
        var moved = _origMovedTransforms.Count;
        var hidden = _hiddenComponents.Count + _forcedCellTiers.Count;
        if (moved == 0 && hidden == 0)
            return "All objects are already at default position and visible.";

        if (moved > 0)
        {
            foreach (var (comp, origTf) in _origMovedTransforms)
                comp.Transform = origTf;
            _origMovedTransforms.Clear();
            for (var i = 0; i < _entries.Length; i++)
                RefreshEntryTransformCaches(i);
        }

        if (hidden > 0)
            RestoreAllHiddenObjects();
        else
            SceneVersion++;

        return $"Reset {moved} moved and restored {hidden} hidden object(s).";
    }

    public bool TryDragSelectedObject(Vector3 deltaWorld, float deltaYawDeg)
    {
        var idx = SelectedInspectEntryIndex;
        if (idx < 0 || idx >= _entries.Length) return false;
        ref var entry = ref _entries[idx];
        if (entry.Renderer is GridRenderer or WaterRenderer || entry.StaticRenderer is { IsLandscape: true })
            return false;

        if (entry.StaticRenderer is null)
        {
            // Skeletal mesh (character or sidekick): move the entire character/sidekick group together
            // (Body + Head + Hair + Hat + Kicks + Backbling, or all Sidekick parts as one unit).
            var groupActor = ResolveDraggableGroupActor(entry.Component.Actor);
            var moveComp = groupActor?.RootComponent ?? entry.Component;
            _origMovedTransforms.TryAdd(moveComp, moveComp.Transform);
            var gTf = moveComp.Transform;
            gTf.Position += deltaWorld;
            if (MathF.Abs(deltaYawDeg) > 0.0001f)
                gTf.Rotation = Quaternion.Normalize(Quaternion.FromAxisAngle(Vector3.UnitY, MathHelper.DegreesToRadians(deltaYawDeg)) * gTf.Rotation);
            moveComp.Transform = gTf;

            for (var i = 0; i < _entries.Length; i++)
            {
                if (groupActor is not null && IsActorDescendantOf(_entries[i].Component.Actor, groupActor))
                    RefreshEntryTransformCaches(i);
            }
            if (groupActor is null)
                RefreshEntryTransformCaches(idx);
            SceneVersion++;
            return true;
        }

        // Static mesh: update Transform + cached bounds + _soaTransposedMatrices in-place so the real MDI mesh,
        // Z-prepass, CSM shadows, planar reflections, and outline all move 1:1 in real time and stay put on drop!
        var comp = entry.Component;
        _origMovedTransforms.TryAdd(comp, comp.Transform);
        var curTf = comp.Transform;
        curTf.Position += deltaWorld;
        if (MathF.Abs(deltaYawDeg) > 0.0001f)
            curTf.Rotation = Quaternion.Normalize(Quaternion.FromAxisAngle(Vector3.UnitY, MathHelper.DegreesToRadians(deltaYawDeg)) * curTf.Rotation);
        comp.Transform = curTf;

        RefreshEntryTransformCaches(idx);
        SceneVersion++;
        return true;
    }

    private int FindNearestCellIdByWorldPos(float wx, float wz, float maxRadiusMeters = 192f)
    {
        var count = Math.Min(_soaCellIds.Length, Math.Min(_soaCx.Length, _soaCz.Length));
        var bestCell = -1;
        var bestDistSq = maxRadiusMeters * maxRadiusMeters;
        for (var i = 0; i < count; i++)
        {
            var cid = _soaCellIds[i];
            if (cid < 0) continue;
            var dx = _soaCx[i] - wx;
            var dz = _soaCz[i] - wz;
            var dSq = dx * dx + dz * dz;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestCell = cid;
            }
        }
        return bestCell;
    }

    public string ToggleUnloadOrRevealHlod(int entryIdx)
    {
        if (entryIdx < 0 || entryIdx >= _entries.Length)
            return "No valid object selected.";

        ref var hit = ref _entries[entryIdx];
        var comp = hit.Component;
        var actorName = comp.Actor?.Name ?? "Actor";
        var cellId = (uint)entryIdx < (uint)_soaCellIds.Length ? _soaCellIds[entryIdx] : -1;
        var resolvedByPos = false;
        if (cellId < 0 && (uint)entryIdx < (uint)_soaCx.Length && (uint)entryIdx < (uint)_soaCz.Length)
        {
            cellId = FindNearestCellIdByWorldPos(_soaCx[entryIdx], _soaCz[entryIdx]);
            resolvedByPos = cellId >= 0;
        }
        var cellNote = resolvedByPos ? $"Cell {cellId} (nearest)" : $"Cell {cellId}";
        var hlodLvl = comp.HlodLevel;

        // If this entry is currently hidden, restore it & its cell back to Detail (tier 0)
        if (_hiddenComponents.Contains(comp))
        {
            if ((uint)entryIdx < (uint)_soaFlags.Length)
            {
                if (_hiddenOrigFlags.TryGetValue(comp, out var origFlags))
                    _soaFlags[entryIdx] = origFlags;
                else
                    _soaFlags[entryIdx] &= unchecked((byte)~(NativeCuller.FlagShadowProxy | NativeCuller.FlagSkipShadow));
            }
            hit.IsShadowProxy = false;
            hit.SkipShadow = false;
            _hiddenComponents.Remove(comp);
            _hiddenOrigFlags.Remove(comp);
            if (cellId >= 0) _forcedCellTiers[cellId] = 0;
            SceneVersion++;
            return $"Restored {actorName} ({cellNote} -> Detail)";
        }

        // If user clicked an HLOD proxy (HlodLevel > 0), restore its cell back to Detail and unhide entries in that cell
        if (hlodLvl > 0 && cellId >= 0)
        {
            _forcedCellTiers[cellId] = 0;
            var restored = 0;
            for (var i = 0; i < _entries.Length; i++)
            {
                var kCell = (uint)i < (uint)_soaCellIds.Length ? _soaCellIds[i] : -1;
                if (kCell != cellId || !_hiddenComponents.Contains(_entries[i].Component)) continue;
                if ((uint)i < (uint)_soaFlags.Length)
                {
                    if (_hiddenOrigFlags.TryGetValue(_entries[i].Component, out var orig))
                        _soaFlags[i] = orig;
                    else
                        _soaFlags[i] &= unchecked((byte)~(NativeCuller.FlagShadowProxy | NativeCuller.FlagSkipShadow));
                }
                _entries[i].IsShadowProxy = false;
                _entries[i].SkipShadow = false;
                _hiddenOrigFlags.Remove(_entries[i].Component);
                _hiddenComponents.Remove(_entries[i].Component);
                restored++;
            }
            SceneVersion++;
            return $"Loaded Detail for {cellNote} (restored {restored} hidden objects)";
        }

        // Otherwise hide this detail object (mesh + shadows) and force its cell to show HLOD (tier 1)
        if ((uint)entryIdx < (uint)_soaFlags.Length)
        {
            _hiddenOrigFlags[comp] = _soaFlags[entryIdx];
            _soaFlags[entryIdx] |= (byte)(NativeCuller.FlagShadowProxy | NativeCuller.FlagSkipShadow);
        }
        hit.IsShadowProxy = true;
        hit.SkipShadow = true;
        _hiddenComponents.Add(comp);
        if (cellId >= 0)
        {
            _forcedCellTiers[cellId] = 1;
            SceneVersion++;
            return $"Unloaded {actorName} -> Revealed HLOD for {cellNote}";
        }
        SceneVersion++;
        return $"Unloaded {actorName} (no nearby HLOD cell within 192m; click Restore to unhide)";
    }

}
