using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Animation.Pose;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Rendering.Renderers;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.MapSnapshot;

public sealed class FdatCapturePart
{
    public string Name { get; init; } = string.Empty;
    public MeshActor Actor { get; init; } = null!;
    public Vector3 LocalPosition { get; init; }
    public Quaternion LocalRotation { get; init; } = Quaternion.Identity;
    public Vector3 LocalScale { get; init; } = Vector3.One;
    public bool IsPrimaryBody { get; init; }
    public bool IsPrimaryHead { get; init; }
    public bool IsKicks { get; init; }
    public SocketAttachInfo? SocketAttach { get; init; }
}

public sealed class FdatCaptureItem
{
    public string Category { get; init; } = string.Empty; // outfit | backbling | pickaxe | kicks | sidekick | emote
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string StyleKey { get; init; } = "Default";
    public byte[]? IconBytes { get; init; }
    public BakedAnimClip? Clip { get; init; }
    public BakedAnimClip? IdleClip { get; init; }
    public int Gender { get; init; }
    public int BodyType { get; init; }
    public List<FdatCapturePart> Parts { get; init; } = [];
}

public sealed class FdatCaptureWheelSlot
{
    public int Index { get; init; }
    public string? EmoteId { get; init; }
    public string? Label { get; init; }
    public byte[]? IconBytes { get; init; }
    public BakedAnimClip? Clip { get; init; }
}

public sealed class FdatCaptureRequest
{
    public string GameVersion { get; init; } = "Unknown";
    public List<FdatCaptureItem> Items { get; init; } = [];
    public List<FdatCaptureWheelSlot>? EmoteWheelSlots { get; init; }
    public FdatLoadoutDto? LastLoadout { get; init; }
    public int CompressionLevel { get; init; } = 2;
}

public sealed class FdatLoadedSession
{
    public Dictionary<int, Texture2D> Textures { get; } = [];
    public Dictionary<int, RenderMaterial> Materials { get; } = [];
    public Dictionary<int, SkeletalMeshSnapshot> SkelMeshes { get; } = [];
    public Dictionary<int, SharedStaticMeshGeometry> StaticMeshes { get; } = [];
    public Dictionary<int, BakedAnimClip> Clips { get; } = [];

    public void Clear()
    {
        Textures.Clear();
        Materials.Clear();
        SkelMeshes.Clear();
        StaticMeshes.Clear();
        Clips.Clear();
    }
}

public sealed class FdatLoadedCosmetic
{
    public FdatCosmeticItem Item { get; init; } = new();
    public List<MeshActor> Actors { get; } = [];
    public BakedAnimClip? Clip { get; init; }
}

/// <summary>
/// Full-quality, content-addressed, incremental serializer for standalone .fdat locker archives.
/// Must run GPU readbacks/uploads on the active OpenGL thread.
/// Supports zero-decompression copy-through when updating an existing .fdat on the same path!
/// </summary>
public static class FdatSerializer
{
    private static string ComputeHashHex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexString(hash[..16]);
    }

    public static FdatWriteStats SaveOrUpdate(
        string outputPath,
        string? existingPathToMerge,
        FdatCaptureRequest request,
        Action<string, int, int>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var fullOut = Path.GetFullPath(outputPath);
        var mergePath = !string.IsNullOrWhiteSpace(existingPathToMerge) && File.Exists(existingPathToMerge)
            ? Path.GetFullPath(existingPathToMerge)
            : (File.Exists(fullOut) ? fullOut : null);

        var manifest = new FdatManifest
        {
            CreatedUtc = DateTime.UtcNow.ToString("O"),
            UpdatedUtc = DateTime.UtcNow.ToString("O"),
            GameVersion = request.GameVersion
        };

        var copiedBlobs = 0;
        var addedBlobs = 0;
        var dedupHits = 0;

        using var writer = new FdatWriter(fullOut, request.CompressionLevel);

        // Step 1: Copy existing blobs verbatim (zero decompression, zero RAM bloat!) and close reader BEFORE atomic replace!
        if (mergePath is not null)
        {
            progress?.Invoke("Merging existing .fdat archive...", 10, 100);
            try
            {
                using var reader = new FdatReader(mergePath);
                manifest.CreatedUtc = string.IsNullOrWhiteSpace(reader.Manifest.CreatedUtc)
                    ? manifest.CreatedUtc
                    : reader.Manifest.CreatedUtc;
                if (string.IsNullOrWhiteSpace(request.GameVersion) || request.GameVersion == "Unknown")
                    manifest.GameVersion = reader.Manifest.GameVersion;

                foreach (var kv in reader.Manifest.TexHashToId) manifest.TexHashToId[kv.Key] = kv.Value;
                foreach (var kv in reader.Manifest.MatHashToId) manifest.MatHashToId[kv.Key] = kv.Value;
                foreach (var kv in reader.Manifest.SkelMeshHashToId) manifest.SkelMeshHashToId[kv.Key] = kv.Value;
                foreach (var kv in reader.Manifest.StaticMeshHashToId) manifest.StaticMeshHashToId[kv.Key] = kv.Value;
                foreach (var kv in reader.Manifest.ClipHashToId) manifest.ClipHashToId[kv.Key] = kv.Value;
                foreach (var kv in reader.Manifest.IconHashToId) manifest.IconHashToId[kv.Key] = kv.Value;
                manifest.Items.AddRange(reader.Manifest.Items);
                manifest.EmoteWheelSlots.AddRange(reader.Manifest.EmoteWheelSlots);
                manifest.LastLoadout = reader.Manifest.LastLoadout ?? new FdatLoadoutDto();

                EFdatSection[] copySections =
                [
                    EFdatSection.Texture,
                    EFdatSection.Material,
                    EFdatSection.SkeletalMesh,
                    EFdatSection.StaticMesh,
                    EFdatSection.AnimClip,
                    EFdatSection.Icon
                ];
                foreach (var sec in copySections)
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (var entry in reader.EnumerateSection(sec))
                    {
                        var rawComp = reader.ReadRawEntry(entry);
                        writer.WriteRawEntry(sec, entry.Key, entry.Codec, rawComp, entry.RawSize);
                        copiedBlobs++;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning(ex, "[FDAT] Could not merge existing '{Path}', starting fresh archive", mergePath);
                throw new InvalidDataException($"Existing .fdat archive '{mergePath}' could not be read for update: {ex.Message}", ex);
            }
        }

        // Next sequential IDs across every pool
        var nextTexId = manifest.TexHashToId.Count > 0 ? manifest.TexHashToId.Values.Max() + 1 : 0;
        var nextMatId = manifest.MatHashToId.Count > 0 ? manifest.MatHashToId.Values.Max() + 1 : 0;
        var nextSkelId = manifest.SkelMeshHashToId.Count > 0 ? manifest.SkelMeshHashToId.Values.Max() + 1 : 0;
        var nextStaticId = manifest.StaticMeshHashToId.Count > 0 ? manifest.StaticMeshHashToId.Values.Max() + 1 : 0;
        var nextClipId = manifest.ClipHashToId.Count > 0 ? manifest.ClipHashToId.Values.Max() + 1 : 0;
        var nextIconId = manifest.IconHashToId.Count > 0 ? manifest.IconHashToId.Values.Max() + 1 : 0;

        // Session memo caches so multiple sections referencing the same live GPU texture/material only read back once!
        var liveTexToId = new Dictionary<Texture2D, int>(ReferenceEqualityComparer.Instance);
        var liveMatToId = new Dictionary<RenderMaterial, int>(ReferenceEqualityComparer.Instance);

        int InternBlob(
            EFdatSection section,
            Dictionary<string, int> map,
            ref int nextId,
            byte[] payload,
            bool tryCompress)
        {
            var hash = ComputeHashHex(payload);
            if (map.TryGetValue(hash, out var existingId))
            {
                dedupHits++;
                return existingId;
            }
            var newId = nextId++;
            map[hash] = newId;
            writer.WriteSection(section, newId, payload, tryCompress);
            addedBlobs++;
            return newId;
        }

        int StoreTexture(Texture2D? tex)
        {
            if (tex is null) return FpmapSerializer.TexSentinelNull;
            if (RenderMaterial.DefaultDiffuse.IsValueCreated && ReferenceEquals(tex, RenderMaterial.DefaultDiffuse.Value)) return FpmapSerializer.TexSentinelDefDiff;
            if (RenderMaterial.DefaultNormal.IsValueCreated && ReferenceEquals(tex, RenderMaterial.DefaultNormal.Value)) return FpmapSerializer.TexSentinelDefNorm;
            if (RenderMaterial.DefaultSpecular.IsValueCreated && ReferenceEquals(tex, RenderMaterial.DefaultSpecular.Value)) return FpmapSerializer.TexSentinelDefSpec;
            if (tex.TextureHandle == 0 || tex.Width <= 0 || tex.Height <= 0) return FpmapSerializer.TexSentinelNull;
            if (liveTexToId.TryGetValue(tex, out var cachedId))
            {
                dedupHits++;
                return cachedId;
            }
            if (!tex.TryCaptureForSnapshot(out var snap))
                return FpmapSerializer.TexSentinelNull;

            var st = new FpmapSerializer.StringTableBuilder();
            var aId = st.Intern(snap.AssetPath);
            var dId = st.Intern(snap.DebugName);
            using var ms = new MemoryStream(Math.Max(1024, snap.Width * snap.Height));
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            var strBytes = st.ToBytes();
            bw.Write(strBytes.Length);
            bw.Write(strBytes);
            FpmapSerializer.WriteTextureSnapshot(bw, snap, aId, dId);
            bw.Flush();
            var id = InternBlob(EFdatSection.Texture, manifest.TexHashToId, ref nextTexId, ms.ToArray(), tryCompress: true);
            liveTexToId[tex] = id;
            return id;
        }

        int StoreMaterial(RenderMaterial? mat)
        {
            if (mat is null) return -1;
            if (liveMatToId.TryGetValue(mat, out var cachedId))
            {
                dedupHits++;
                return cachedId;
            }

            Span<int> tIds = stackalloc int[16];
            for (var k = 0; k < 4; k++) tIds[k] = StoreTexture(mat.Diffuse[k]);
            for (var k = 0; k < 4; k++) tIds[4 + k] = StoreTexture(mat.Normals[k]);
            for (var k = 0; k < 4; k++) tIds[8 + k] = StoreTexture(mat.SpecularMasks[k]);
            tIds[12] = StoreTexture(mat.OpacityMask);
            tIds[13] = StoreTexture(mat.Emissive);
            tIds[14] = StoreTexture(mat.MaterialMask);
            tIds[15] = StoreTexture(mat.FurShellMap);

            // Serialize material record + local string table into a self-contained blob!
            var st = new FpmapSerializer.StringTableBuilder();
            byte[] matBody;
            using (var bodyMs = new MemoryStream(512))
            using (var bodyBw = new BinaryWriter(bodyMs, Encoding.UTF8, leaveOpen: true))
            {
                FpmapSerializer.WriteMaterialRecord(bodyBw, mat, tIds, st);
                bodyBw.Flush();
                matBody = bodyMs.ToArray();
            }

            var stBytes = st.ToBytes();
            using var ms = new MemoryStream(stBytes.Length + matBody.Length + 8);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            bw.Write(stBytes.Length);
            bw.Write(stBytes);
            bw.Write(matBody);
            bw.Flush();

            var id = InternBlob(EFdatSection.Material, manifest.MatHashToId, ref nextMatId, ms.ToArray(), tryCompress: true);
            liveMatToId[mat] = id;
            return id;
        }

        int StoreSkeletalMesh(SkeletalMeshSnapshot snap)
        {
            using var ms = new MemoryStream(snap.Vertices.Length * 4 + snap.Indices.Length * 4 + 4096);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            FpmapSerializer.WriteBox(bw, snap.BoundingBox);
            bw.Write(snap.Sections.Count);
            for (var i = 0; i < snap.Sections.Count; i++)
            {
                var s = snap.Sections[i];
                bw.Write(s.MaterialIndex);
                bw.Write(s.FaceCount);
                bw.Write(s.FirstFaceIndex);
            }

            bw.Write(snap.Vertices.Length);
            var vBytes = new byte[snap.Vertices.Length * sizeof(float)];
            System.Buffer.BlockCopy(snap.Vertices, 0, vBytes, 0, vBytes.Length);
            bw.Write(vBytes);

            bw.Write(snap.Indices.Length);
            var iBytes = new byte[snap.Indices.Length * sizeof(uint)];
            System.Buffer.BlockCopy(snap.Indices, 0, iBytes, 0, iBytes.Length);
            bw.Write(iBytes);

            // Skeleton
            var sk = snap.Skeleton;
            bw.Write(sk.HasCoreBodySkeleton);
            bw.Write(sk.BoneNames.Length);
            for (var i = 0; i < sk.BoneNames.Length; i++)
            {
                bw.Write(sk.BoneNames[i] ?? string.Empty);
                bw.Write(sk.ParentIndices[i]);
                WriteFTransform(bw, sk.RefLocalPose[i]);
            }

            bw.Write(sk.Sockets.Count);
            foreach (var kv in sk.Sockets.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                bw.Write(kv.Key);
                bw.Write(kv.Value.BoneName ?? string.Empty);
                WriteFTransform(bw, kv.Value.Relative);
            }

            // Facial PoseAsset deltas + blink indices
            if (sk.Facial is { } fp)
            {
                bw.Write(true);
                bw.Write(fp.IsMetaHuman3L);
                bw.Write(fp.IsLegacyFace);
                bw.Write(fp.PoseNames.Length);
                for (var i = 0; i < fp.PoseNames.Length; i++)
                    bw.Write(fp.PoseNames[i] ?? string.Empty);
                bw.Write(fp.BlinkPoseIndices.Length);
                for (var i = 0; i < fp.BlinkPoseIndices.Length; i++)
                    bw.Write(fp.BlinkPoseIndices[i]);
                bw.Write(fp.PoseDeltas.Length);
                for (var i = 0; i < fp.PoseDeltas.Length; i++)
                {
                    var deltas = fp.PoseDeltas[i];
                    bw.Write(deltas.Length);
                    for (var j = 0; j < deltas.Length; j++)
                    {
                        var d = deltas[j];
                        bw.Write(d.BoneIndex);
                        WriteFVector(bw, d.DeltaPos);
                        WriteFQuat(bw, d.DeltaRot);
                        WriteFVector(bw, d.DeltaScale);
                    }
                }
            }
            else
            {
                bw.Write(false);
            }

            bw.Flush();
            return InternBlob(EFdatSection.SkeletalMesh, manifest.SkelMeshHashToId, ref nextSkelId, ms.ToArray(), tryCompress: true);
        }

        int StoreStaticMesh(SharedStaticMeshGeometry geom)
        {
            if (!geom.TryReadBackGeometry(out var verts, out var inds))
                return -1;
            using var ms = new MemoryStream(verts.Length * 4 + inds.Length * 4 + 256);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            FpmapSerializer.WriteBox(bw, geom.BoundingBox);
            bw.Write(geom.Sections.Count);
            for (var i = 0; i < geom.Sections.Count; i++)
            {
                bw.Write(geom.Sections[i].MaterialIndex);
                bw.Write(geom.Sections[i].FaceCount);
                bw.Write(geom.Sections[i].FirstFaceIndex);
            }
            bw.Write(verts.Length);
            var vb = new byte[verts.Length * sizeof(float)];
            System.Buffer.BlockCopy(verts, 0, vb, 0, vb.Length);
            bw.Write(vb);
            bw.Write(inds.Length);
            var ib = new byte[inds.Length * sizeof(uint)];
            System.Buffer.BlockCopy(inds, 0, ib, 0, ib.Length);
            bw.Write(ib);
            bw.Flush();
            return InternBlob(EFdatSection.StaticMesh, manifest.StaticMeshHashToId, ref nextStaticId, ms.ToArray(), tryCompress: true);
        }

        int StoreClip(BakedAnimClip? clip)
        {
            if (clip is null || clip.FrameCount <= 0) return -1;
            using var ms = new MemoryStream(clip.Tracks.Length * clip.FrameCount * 40 + 512);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            bw.Write(clip.Name ?? string.Empty);
            bw.Write(clip.Duration);
            bw.Write(clip.Fps);
            bw.Write(clip.FrameCount);
            bw.Write(clip.Loop);

            bw.Write(clip.FacialPoseNames.Length);
            for (var i = 0; i < clip.FacialPoseNames.Length; i++)
                bw.Write(clip.FacialPoseNames[i] ?? string.Empty);
            bw.Write(clip.FacialWeightsPerFrame.Length);
            for (var f = 0; f < clip.FacialWeightsPerFrame.Length; f++)
            {
                var row = clip.FacialWeightsPerFrame[f];
                bw.Write(row.Length);
                for (var j = 0; j < row.Length; j++)
                    bw.Write(row[j]);
            }

            bw.Write(clip.Tracks.Length);
            for (var ti = 0; ti < clip.Tracks.Length; ti++)
            {
                var tr = clip.Tracks[ti];
                bw.Write(tr.BoneName ?? string.Empty);
                bw.Write(tr.Positions.Length);
                for (var f = 0; f < tr.Positions.Length; f++)
                    WriteFVector(bw, tr.Positions[f]);
                bw.Write(tr.Rotations.Length);
                for (var f = 0; f < tr.Rotations.Length; f++)
                    WriteFQuat(bw, tr.Rotations[f]);
                bw.Write(tr.Scales.Length);
                for (var f = 0; f < tr.Scales.Length; f++)
                    WriteFVector(bw, tr.Scales[f]);
            }
            bw.Flush();
            return InternBlob(EFdatSection.AnimClip, manifest.ClipHashToId, ref nextClipId, ms.ToArray(), tryCompress: true);
        }

        int StoreIcon(byte[]? iconBytes)
        {
            if (iconBytes is not { Length: > 0 }) return -1;
            return InternBlob(EFdatSection.Icon, manifest.IconHashToId, ref nextIconId, iconBytes, tryCompress: false);
        }

        // Step 2: Capture & upsert new/updated items
        var total = Math.Max(1, request.Items.Count);
        for (var idx = 0; idx < request.Items.Count; idx++)
        {
            ct.ThrowIfCancellationRequested();
            var src = request.Items[idx];
            if (string.IsNullOrWhiteSpace(src.Id)) continue;

            progress?.Invoke($"Packing {src.Category}: {src.Name}...", 20 + (int)(idx * 65L / total), 100);

            var partDtos = new List<FdatPartDto>(src.Parts.Count);
            foreach (var p in src.Parts)
            {
                if (p.Actor.MeshComponent is SkeletalMeshComponent skComp)
                {
                    if (!skComp.Renderer.TryExportSnapshot(out var skSnap))
                        continue;
                    var meshId = StoreSkeletalMesh(skSnap);
                    var mIds = new int[skComp.Renderer.Materials.Length];
                    for (var mi = 0; mi < mIds.Length; mi++)
                        mIds[mi] = StoreMaterial(skComp.Renderer.Materials[mi]);

                    partDtos.Add(new FdatPartDto
                    {
                        Name = p.Name,
                        IsSkeletal = true,
                        MeshId = meshId,
                        MaterialIds = mIds,
                        Position = [p.LocalPosition.X, p.LocalPosition.Y, p.LocalPosition.Z],
                        Rotation = [p.LocalRotation.X, p.LocalRotation.Y, p.LocalRotation.Z, p.LocalRotation.W],
                        Scale = [p.LocalScale.X, p.LocalScale.Y, p.LocalScale.Z],
                        IsPrimaryBody = p.IsPrimaryBody,
                        IsPrimaryHead = p.IsPrimaryHead,
                        IsKicks = p.IsKicks,
                        HasSocketAttach = p.SocketAttach.HasValue,
                        AttachSocket = p.SocketAttach?.Socket,
                        AttachFallbackSocket = p.SocketAttach?.FallbackSocket ?? string.Empty,
                        AttachToSocket = p.SocketAttach?.AttachToSocket ?? true,
                        AttachIsBackpack = p.SocketAttach?.IsBackpack ?? false,
                        AttachIsHatOrHead = p.SocketAttach?.IsHatOrHead ?? false
                    });
                }
                else if (p.Actor.MeshComponent is StaticMeshComponent stComp
                         && stComp.Renderer is StaticMeshRenderer smr
                         && smr.SharedGeometry is not null)
                {
                    var meshId = StoreStaticMesh(smr.SharedGeometry);
                    if (meshId < 0) continue;
                    var mIds = new int[smr.Materials.Length];
                    for (var mi = 0; mi < mIds.Length; mi++)
                        mIds[mi] = StoreMaterial(smr.Materials[mi]);

                    partDtos.Add(new FdatPartDto
                    {
                        Name = p.Name,
                        IsSkeletal = false,
                        MeshId = meshId,
                        MaterialIds = mIds,
                        Position = [p.LocalPosition.X, p.LocalPosition.Y, p.LocalPosition.Z],
                        Rotation = [p.LocalRotation.X, p.LocalRotation.Y, p.LocalRotation.Z, p.LocalRotation.W],
                        Scale = [p.LocalScale.X, p.LocalScale.Y, p.LocalScale.Z],
                        IsPrimaryBody = false,
                        IsPrimaryHead = false,
                        IsKicks = false,
                        HasSocketAttach = p.SocketAttach.HasValue,
                        AttachSocket = p.SocketAttach?.Socket,
                        AttachFallbackSocket = p.SocketAttach?.FallbackSocket ?? string.Empty,
                        AttachToSocket = p.SocketAttach?.AttachToSocket ?? true,
                        AttachIsBackpack = p.SocketAttach?.IsBackpack ?? false,
                        AttachIsHatOrHead = p.SocketAttach?.IsHatOrHead ?? false
                    });
                }
            }

            var styleKey = string.IsNullOrWhiteSpace(src.StyleKey) ? "Default" : src.StyleKey.Trim();
            var existingIdx = manifest.Items.FindIndex(i =>
                i.Category.Equals(src.Category, StringComparison.OrdinalIgnoreCase)
                && i.Id.Equals(src.Id, StringComparison.OrdinalIgnoreCase)
                && i.StyleKey.Equals(styleKey, StringComparison.OrdinalIgnoreCase));
            var prev = existingIdx >= 0 ? manifest.Items[existingIdx] : null;

            var itemDto = new FdatCosmeticItem
            {
                Category = src.Category.ToLowerInvariant(),
                Id = src.Id,
                Name = string.IsNullOrWhiteSpace(src.Name) ? src.Id : src.Name,
                StyleKey = styleKey,
                IconId = src.IconBytes is { Length: > 0 } ? StoreIcon(src.IconBytes) : (prev?.IconId ?? -1),
                ClipId = src.Clip is not null ? StoreClip(src.Clip) : (prev?.ClipId ?? -1),
                IdleClipId = src.IdleClip is not null ? StoreClip(src.IdleClip) : (prev?.IdleClipId ?? -1),
                Gender = src.Gender,
                BodyType = src.BodyType,
                Parts = partDtos.Count > 0 ? partDtos : (prev?.Parts ?? []),
                UpdatedUtc = DateTime.UtcNow.ToString("O")
            };
            if (itemDto.IdleClipId < 0 && itemDto.ClipId >= 0 && itemDto.Category is "outfit" or "sidekick")
                itemDto.IdleClipId = itemDto.ClipId;

            // Emotes without meshes are valid if they have a clip!
            if (itemDto.Parts.Count == 0 && itemDto.ClipId < 0)
                continue;

            if (existingIdx >= 0)
                manifest.Items[existingIdx] = itemDto;
            else
                manifest.Items.Add(itemDto);
        }

        // Step 3: Upsert emote wheel slots
        if (request.EmoteWheelSlots is not null)
        {
            progress?.Invoke("Saving emote wheel layout...", 90, 100);
            foreach (var ws in request.EmoteWheelSlots)
            {
                var idx = manifest.EmoteWheelSlots.FindIndex(x => x.Index == ws.Index);
                var prev = idx >= 0 ? manifest.EmoteWheelSlots[idx] : null;
                var iconId = ws.IconBytes is { Length: > 0 } ? StoreIcon(ws.IconBytes) : (prev?.IconId ?? -1);
                var clipId = ws.Clip is not null ? StoreClip(ws.Clip) : (prev?.ClipId ?? -1);

                // If clearing a slot, drop EmoteId/Label cleanly
                if (string.IsNullOrWhiteSpace(ws.EmoteId) && string.IsNullOrWhiteSpace(ws.Label))
                {
                    if (idx >= 0) manifest.EmoteWheelSlots.RemoveAt(idx);
                    continue;
                }

                // Also ensure assigned emote exists in manifest.Items when it has a clip
                if (!string.IsNullOrWhiteSpace(ws.EmoteId) && clipId >= 0)
                {
                    var eIdx = manifest.Items.FindIndex(i =>
                        i.Category.Equals("emote", StringComparison.OrdinalIgnoreCase)
                        && i.Id.Equals(ws.EmoteId, StringComparison.OrdinalIgnoreCase));
                    if (eIdx < 0)
                    {
                        manifest.Items.Add(new FdatCosmeticItem
                        {
                            Category = "emote",
                            Id = ws.EmoteId,
                            Name = ws.Label ?? ws.EmoteId,
                            StyleKey = "Default",
                            IconId = iconId,
                            ClipId = clipId,
                            UpdatedUtc = DateTime.UtcNow.ToString("O")
                        });
                    }
                    else
                    {
                        manifest.Items[eIdx].ClipId = clipId;
                        if (iconId >= 0) manifest.Items[eIdx].IconId = iconId;
                        manifest.Items[eIdx].UpdatedUtc = DateTime.UtcNow.ToString("O");
                    }
                }

                var dto = new FdatWheelSlotDto
                {
                    Index = ws.Index,
                    EmoteId = ws.EmoteId,
                    Label = ws.Label,
                    IconId = iconId,
                    ClipId = clipId
                };
                if (idx >= 0) manifest.EmoteWheelSlots[idx] = dto;
                else manifest.EmoteWheelSlots.Add(dto);
            }
            manifest.EmoteWheelSlots.Sort((a, b) => a.Index.CompareTo(b.Index));
        }

        if (request.LastLoadout is not null)
            manifest.LastLoadout = request.LastLoadout;

        manifest.UpdatedUtc = DateTime.UtcNow.ToString("O");
        progress?.Invoke("Committing .fdat archive atomically...", 97, 100);
        var finalBytes = writer.Commit(manifest);
        sw.Stop();
        progress?.Invoke("Saved .fdat locker archive.", 100, 100);

        return new FdatWriteStats
        {
            OutputPath = fullOut,
            FinalFileBytes = finalBytes,
            ElapsedMs = sw.ElapsedMilliseconds,
            TotalItems = manifest.Items.Count,
            OutfitCount = manifest.CountByCategory("outfit"),
            BackBlingCount = manifest.CountByCategory("backbling"),
            PickaxeCount = manifest.CountByCategory("pickaxe"),
            KicksCount = manifest.CountByCategory("kicks"),
            SidekickCount = manifest.CountByCategory("sidekick"),
            EmoteCount = manifest.CountByCategory("emote"),
            CopiedBlobs = copiedBlobs,
            AddedBlobs = addedBlobs,
            DedupHits = dedupHits
        };
    }

    public static byte[]? LoadIconBytes(FdatReader reader, int iconId)
    {
        if (iconId < 0) return null;
        var entry = reader.FindEntry(EFdatSection.Icon, iconId);
        return entry.HasValue ? reader.ReadEntry(entry.Value) : null;
    }

    public static BakedAnimClip? LoadAnimClip(FdatReader reader, int clipId, FdatLoadedSession? cache = null)
    {
        if (clipId < 0) return null;
        if (cache is not null && cache.Clips.TryGetValue(clipId, out var cached))
            return cached;
        var entry = reader.FindEntry(EFdatSection.AnimClip, clipId);
        if (!entry.HasValue) return null;

        using var ms = new MemoryStream(reader.ReadEntry(entry.Value), writable: false);
        using var br = new BinaryReader(ms, Encoding.UTF8);
        var name = br.ReadString();
        var duration = br.ReadSingle();
        var fps = br.ReadSingle();
        var frameCount = br.ReadInt32();
        var loop = br.ReadBoolean();

        var fNameCount = br.ReadInt32();
        var fNames = new string[fNameCount];
        for (var i = 0; i < fNameCount; i++) fNames[i] = br.ReadString();
        var fFrameCount = br.ReadInt32();
        var fFrames = new float[fFrameCount][];
        for (var f = 0; f < fFrameCount; f++)
        {
            var rLen = br.ReadInt32();
            var row = new float[rLen];
            for (var j = 0; j < rLen; j++) row[j] = br.ReadSingle();
            fFrames[f] = row;
        }

        var trackCount = br.ReadInt32();
        var tracks = new BakedAnimTrack[trackCount];
        for (var ti = 0; ti < trackCount; ti++)
        {
            var bName = br.ReadString();
            var pLen = br.ReadInt32();
            var pos = new FVector[pLen];
            for (var f = 0; f < pLen; f++) pos[f] = ReadFVector(br);
            var rLen = br.ReadInt32();
            var rot = new FQuat[rLen];
            for (var f = 0; f < rLen; f++) rot[f] = ReadFQuat(br);
            var sLen = br.ReadInt32();
            var scl = new FVector[sLen];
            for (var f = 0; f < sLen; f++) scl[f] = ReadFVector(br);
            tracks[ti] = new BakedAnimTrack
            {
                BoneIndex = ti,
                BoneName = bName,
                Positions = pos,
                Rotations = rot,
                Scales = scl
            };
        }

        var clip = new BakedAnimClip
        {
            Name = name,
            Duration = duration,
            Fps = fps,
            FrameCount = frameCount,
            Loop = loop,
            FacialPoseNames = fNames,
            FacialWeightsPerFrame = fFrames,
            Tracks = tracks
        };
        if (cache is not null) cache.Clips[clipId] = clip;
        return clip;
    }

    /// <summary>
    /// Restores a cosmetic item (meshes, full-res textures, materials, skeletons, facial poses, sockets, and clip)
    /// completely offline from an open FdatReader. Must run on the OpenGL thread!
    /// </summary>
    public static FdatLoadedCosmetic? LoadCosmeticItem(
        FdatReader reader,
        FdatCosmeticItem item,
        FdatLoadedSession session)
    {
        Texture2D? ResolveTexture(int texId)
        {
            if (texId == FpmapSerializer.TexSentinelNull) return null;
            if (texId == FpmapSerializer.TexSentinelDefDiff) return RenderMaterial.DefaultDiffuse.Value;
            if (texId == FpmapSerializer.TexSentinelDefNorm) return RenderMaterial.DefaultNormal.Value;
            if (texId == FpmapSerializer.TexSentinelDefSpec) return RenderMaterial.DefaultSpecular.Value;
            if (session.Textures.TryGetValue(texId, out var cached)) return cached;

            var entry = reader.FindEntry(EFdatSection.Texture, texId);
            if (!entry.HasValue) return null;
            using var ms = new MemoryStream(reader.ReadEntry(entry.Value), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var stLen = br.ReadInt32();
            var strings = FpmapSerializer.ReadStringTable(br.ReadBytes(stLen));
            var snap = FpmapSerializer.ReadTextureSnapshot(br, strings);
            var tex = Texture2D.CreateFromSnapshot(snap);
            tex.Generate();
            session.Textures[texId] = tex;
            return tex;
        }

        RenderMaterial ResolveMaterial(int matId)
        {
            if (matId < 0) return new RenderMaterial();
            if (session.Materials.TryGetValue(matId, out var cached)) return cached;

            var entry = reader.FindEntry(EFdatSection.Material, matId);
            if (!entry.HasValue) return new RenderMaterial();
            using var ms = new MemoryStream(reader.ReadEntry(entry.Value), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var stLen = br.ReadInt32();
            var strings = FpmapSerializer.ReadStringTable(br.ReadBytes(stLen));
            var mat = FpmapSerializer.ReadMaterialRecord(br, strings, ResolveTexture);
            session.Materials[matId] = mat;
            BindlessTextureManager.PreRegisterMaterials([mat]);
            return mat;
        }

        SkeletalMeshSnapshot? ResolveSkelMesh(int meshId)
        {
            if (meshId < 0) return null;
            if (session.SkelMeshes.TryGetValue(meshId, out var cached)) return cached;

            var entry = reader.FindEntry(EFdatSection.SkeletalMesh, meshId);
            if (!entry.HasValue) return null;
            using var ms = new MemoryStream(reader.ReadEntry(entry.Value), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var box = FpmapSerializer.ReadBox(br);
            var secCount = br.ReadInt32();
            var sections = new List<Section>(secCount);
            for (var i = 0; i < secCount; i++)
                sections.Add(new Section(br.ReadInt32(), br.ReadInt32(), br.ReadInt32()));

            var vLen = br.ReadInt32();
            var rawV = br.ReadBytes(checked(vLen * sizeof(float)));
            var verts = new float[vLen];
            System.Buffer.BlockCopy(rawV, 0, verts, 0, rawV.Length);

            var iLen = br.ReadInt32();
            var rawI = br.ReadBytes(checked(iLen * sizeof(uint)));
            var inds = new uint[iLen];
            System.Buffer.BlockCopy(rawI, 0, inds, 0, rawI.Length);

            var hasCore = br.ReadBoolean();
            var boneCount = br.ReadInt32();
            var boneNames = new string[boneCount];
            var parents = new int[boneCount];
            var refPose = new FTransform[boneCount];
            for (var i = 0; i < boneCount; i++)
            {
                boneNames[i] = br.ReadString();
                parents[i] = br.ReadInt32();
                refPose[i] = ReadFTransform(br);
            }

            var sockCount = br.ReadInt32();
            var sockets = new Dictionary<string, (string BoneName, FTransform Relative)>(sockCount, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < sockCount; i++)
            {
                var sName = br.ReadString();
                var bName = br.ReadString();
                sockets[sName] = (bName, ReadFTransform(br));
            }

            FacialPoseSnapshot? facial = null;
            if (br.ReadBoolean())
            {
                var is3L = br.ReadBoolean();
                var isLeg = br.ReadBoolean();
                var pNameCount = br.ReadInt32();
                var pNames = new string[pNameCount];
                for (var i = 0; i < pNameCount; i++) pNames[i] = br.ReadString();
                var bCount = br.ReadInt32();
                var bIdx = new int[bCount];
                for (var i = 0; i < bCount; i++) bIdx[i] = br.ReadInt32();
                var dCount = br.ReadInt32();
                var deltas = new FacialPoseBoneDeltaDto[dCount][];
                for (var i = 0; i < dCount; i++)
                {
                    var len = br.ReadInt32();
                    var arr = new FacialPoseBoneDeltaDto[len];
                    for (var j = 0; j < len; j++)
                        arr[j] = new FacialPoseBoneDeltaDto(br.ReadInt32(), ReadFVector(br), ReadFQuat(br), ReadFVector(br));
                    deltas[i] = arr;
                }
                facial = new FacialPoseSnapshot(pNames, deltas, bIdx, is3L, isLeg);
            }

            var snap = new SkeletalMeshSnapshot(box, verts, inds, sections, new SkeletonSnapshot
            {
                BoneNames = boneNames,
                ParentIndices = parents,
                RefLocalPose = refPose,
                Sockets = sockets,
                Facial = facial,
                HasCoreBodySkeleton = hasCore
            });
            session.SkelMeshes[meshId] = snap;
            return snap;
        }

        SharedStaticMeshGeometry? ResolveStaticMesh(int meshId)
        {
            if (meshId < 0) return null;
            if (session.StaticMeshes.TryGetValue(meshId, out var cached)) return cached;

            var entry = reader.FindEntry(EFdatSection.StaticMesh, meshId);
            if (!entry.HasValue) return null;
            using var ms = new MemoryStream(reader.ReadEntry(entry.Value), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var box = FpmapSerializer.ReadBox(br);
            var secCount = br.ReadInt32();
            var sections = new List<Section>(secCount);
            for (var i = 0; i < secCount; i++)
                sections.Add(new Section(br.ReadInt32(), br.ReadInt32(), br.ReadInt32()));

            var vLen = br.ReadInt32();
            var rawV = br.ReadBytes(checked(vLen * sizeof(float)));
            var verts = new float[vLen];
            System.Buffer.BlockCopy(rawV, 0, verts, 0, rawV.Length);

            var iLen = br.ReadInt32();
            var rawI = br.ReadBytes(checked(iLen * sizeof(uint)));
            var inds = new uint[iLen];
            System.Buffer.BlockCopy(rawI, 0, inds, 0, rawI.Length);

            var geom = new SharedStaticMeshGeometry(box, verts, inds, sections);
            geom.EnsureUploaded();
            session.StaticMeshes[meshId] = geom;
            return geom;
        }

        var effectiveClipId = (item.Category is "outfit" or "sidekick") && item.IdleClipId >= 0
            ? item.IdleClipId
            : item.ClipId;
        var result = new FdatLoadedCosmetic
        {
            Item = item,
            Clip = LoadAnimClip(reader, effectiveClipId, session)
        };

        foreach (var p in item.Parts)
        {
            var tf = new Transform
            {
                Position = new Vector3(p.Position[0], p.Position[1], p.Position[2]),
                Rotation = new Quaternion(p.Rotation[0], p.Rotation[1], p.Rotation[2], p.Rotation[3]),
                Scale = new Vector3(p.Scale[0], p.Scale[1], p.Scale[2])
            };
            var mats = new RenderMaterial[p.MaterialIds.Length];
            for (var mi = 0; mi < p.MaterialIds.Length; mi++)
                mats[mi] = ResolveMaterial(p.MaterialIds[mi]);

            if (p.IsSkeletal)
            {
                var skSnap = ResolveSkelMesh(p.MeshId);
                if (skSnap is null) continue;
                var actor = new MeshActor(p.Name, skSnap, mats, tf)
                {
                    IsSnapshotPrimaryBody = p.IsPrimaryBody,
                    IsSnapshotPrimaryHead = p.IsPrimaryHead,
                    IsSnapshotKicks = p.IsKicks
                };
                if (p.HasSocketAttach)
                    actor.SnapshotAttachInfo = new SocketAttachInfo(p.AttachSocket, p.AttachFallbackSocket, p.AttachToSocket, p.AttachIsBackpack, p.AttachIsHatOrHead);
                result.Actors.Add(actor);
            }
            else
            {
                var geom = ResolveStaticMesh(p.MeshId);
                if (geom is null) continue;
                var actor = new MeshActor(p.Name, geom, tf);
                if (actor.MeshComponent.Renderer is StaticMeshRenderer smr)
                    smr.Materials = mats;
                if (p.HasSocketAttach)
                    actor.SnapshotAttachInfo = new SocketAttachInfo(p.AttachSocket, p.AttachFallbackSocket, p.AttachToSocket, p.AttachIsBackpack, p.AttachIsHatOrHead);
                result.Actors.Add(actor);
            }
        }

        return result;
    }

    private static void WriteFVector(BinaryWriter bw, FVector v) { bw.Write(v.X); bw.Write(v.Y); bw.Write(v.Z); }
    private static FVector ReadFVector(BinaryReader br) => new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
    private static void WriteFQuat(BinaryWriter bw, FQuat q) { bw.Write(q.X); bw.Write(q.Y); bw.Write(q.Z); bw.Write(q.W); }
    private static FQuat ReadFQuat(BinaryReader br) => new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
    private static void WriteFTransform(BinaryWriter bw, FTransform t)
    {
        WriteFQuat(bw, t.Rotation);
        WriteFVector(bw, t.Translation);
        WriteFVector(bw, t.Scale3D);
    }
    private static FTransform ReadFTransform(BinaryReader br)
    {
        var r = ReadFQuat(br);
        var p = ReadFVector(br);
        var s = ReadFVector(br);
        return new FTransform(r, p, s);
    }
}
