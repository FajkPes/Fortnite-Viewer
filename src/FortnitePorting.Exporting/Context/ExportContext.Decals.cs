using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.CUE4Parse.Extensions;
using Serilog;

namespace FortnitePorting.Exporting.Context;

public partial class ExportContext
{
    public readonly record struct ViewerDecalEntry(
        FVector Location,
        FQuat Rotation,
        FVector Scale,
        FVector DecalSizeCm,
        string MaterialPath,
        int SortOrder,
        UMaterialInterface? MaterialObject = null);

    public static readonly ConcurrentQueue<ViewerDecalEntry> PendingViewerDecals = new();
    private static readonly ConcurrentDictionary<string, UMaterialInterface?> ViewerDecalMatCache = new(StringComparer.OrdinalIgnoreCase);
    public static int DecalDiagActorsSeen;
    public static int DecalDiagCompsFound;
    public static int DecalDiagMatsResolved;
    public static int DecalDiagEnqueued;

    public static void ClearViewerDecalCache()
    {
        while (PendingViewerDecals.TryDequeue(out _)) { }
        ViewerDecalMatCache.Clear();
        DecalDiagActorsSeen = 0;
        DecalDiagCompsFound = 0;
        DecalDiagMatsResolved = 0;
        DecalDiagEnqueued = 0;
    }

    /// <summary>
    /// Drops cached UMaterialInterface object references after streaming finishes so IoPackage graphs can be GC'd
    /// while preserving diagnostic counters and already-queued DecalRenderer entries.
    /// </summary>
    public static void ReleaseViewerDecalMaterialRefs() => ViewerDecalMatCache.Clear();

    /// <summary>
    /// Extracts real UE5 UDecalComponent / ADecalActor data (DecalMaterial, DecalSize, SortOrder, WorldTransform)
    /// for deferred screen-space depth-projected rendering in the 3D Viewer.
    /// </summary>
    private static void TryExtractViewerDecal(UObject actor)
    {
        if (PendingViewerDecals.Count >= 1024) return;
        System.Threading.Interlocked.Increment(ref DecalDiagActorsSeen);

        try
        {
            var actorXf = actor.GetAbsoluteTransformFromRootComponent();
            var compCandidates = new List<UObject>(4);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddIfDecal(UObject? co)
            {
                if (co is null) return;
                if (co is not UDecalComponent && !co.ExportType.Contains("DecalComponent", StringComparison.OrdinalIgnoreCase))
                    return;
                var key = co.GetPathName();
                if (seen.Add(key)) compCandidates.Add(co);
            }

            if (actor.TryGetValue(out FPackageIndex? dcRef, "Decal")) AddIfDecal(dcRef?.Load());
            if (actor.TryGetValue(out FPackageIndex? dcRef2, "DecalComponent")) AddIfDecal(dcRef2?.Load());
            if (actor.TryGetValue(out UScriptArray instComps, "InstanceComponents"))
                foreach (var it in instComps.Properties)
                    if (it.GenericValue is FPackageIndex pi) AddIfDecal(pi.Load());
            if (actor.TryGetValue(out FPackageIndex[] bpCreated, "BlueprintCreatedComponents"))
                foreach (var pi in bpCreated) AddIfDecal(pi?.Load());
            AddIfDecal(actor);

            // Walk Blueprint SCS & ICH if the actor instance carries no inline decal component
            if (compCandidates.Count == 0 && actor.Class?.Load() is { } bpClass)
            {
                if (bpClass.TryGetValue(out UObject scs, "SimpleConstructionScript")
                    && scs.TryGetValue(out UObject[] allNodes, "AllNodes"))
                {
                    foreach (var node in allNodes)
                        AddIfDecal(node?.GetOrDefault<UObject>("ComponentTemplate"));
                }
                if (bpClass.TryGetValue(out UObject ich, "InheritableComponentHandler")
                    && ich.TryGetValue(out FStructFallback[] records, "Records"))
                {
                    foreach (var rec in records)
                        AddIfDecal(rec?.GetOrDefault<UObject>("ComponentTemplate"));
                }
            }

            foreach (var comp in compCandidates)
            {
                System.Threading.Interlocked.Increment(ref DecalDiagCompsFound);
                if (comp.TryGetValue(out bool vis, "bVisible") && !vis) continue;
                if (comp.TryGetValue(out bool hidden, "bHiddenInGame") && hidden) continue;

                FPackageIndex? matRef = null;
                FVector sizeCm = new(128f, 256f, 256f);
                var sortOrder = 0;

                // Walk template chain so Blueprint decal defaults resolve cleanly
                var cur = comp;
                for (var d = 0; cur is not null && d < 4; d++)
                {
                    if ((matRef is null || matRef.IsNull) && cur is UDecalComponent udc && udc.DecalMaterial is { IsNull: false } udm)
                        matRef = udm;
                    if ((matRef is null || matRef.IsNull) && cur.TryGetValue(out FPackageIndex? mr, "DecalMaterial") && mr is { IsNull: false })
                        matRef = mr;
                    if (cur is UDecalComponent udc2 && udc2.DecalSize is { } ds && (ds.X > 0.5f || ds.Y > 0.5f || ds.Z > 0.5f))
                        sizeCm = ds;
                    else if (cur.TryGetValue(out FVector ds2, "DecalSize") && (ds2.X > 0.5f || ds2.Y > 0.5f || ds2.Z > 0.5f))
                        sizeCm = ds2;
                    if (cur.TryGetValue(out int so, "SortOrder"))
                        sortOrder = so;
                    if (matRef is { IsNull: false }) break;
                    cur = cur.Template?.Load();
                }

                if (matRef is null || matRef.IsNull) continue;
                var matPath = matRef.ResolvedObject?.GetPathName();
                if (string.IsNullOrEmpty(matPath)) continue;

                var matObj = ViewerDecalMatCache.GetOrAdd(matPath, _ => matRef.Load() as UMaterialInterface);
                if (matObj is null) continue;
                System.Threading.Interlocked.Increment(ref DecalDiagMatsResolved);

                var xf = comp is USceneComponent sc && !ReferenceEquals(comp, actor)
                    ? sc.GetAbsoluteTransform()
                    : actorXf;
                if (xf.Translation.IsNearlyZero() && !actorXf.Translation.IsNearlyZero())
                    xf = actorXf;

                sizeCm = new FVector(
                    Math.Clamp(MathF.Abs(sizeCm.X), 8f, 4000f),
                    Math.Clamp(MathF.Abs(sizeCm.Y), 8f, 4000f),
                    Math.Clamp(MathF.Abs(sizeCm.Z), 8f, 4000f));

                PendingViewerDecals.Enqueue(new ViewerDecalEntry(
                    xf.Translation, xf.Rotation, xf.Scale3D, sizeCm, matPath, sortOrder, matObj));
                System.Threading.Interlocked.Increment(ref DecalDiagEnqueued);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[DECAL] Skipped actor '{Actor}': {Msg}", actor.Name, ex.Message);
        }
    }
}
