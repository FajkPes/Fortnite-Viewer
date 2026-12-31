using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Dto;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.Rendering.Animation.Montage;
using CUE4Parse_Conversion.Writers.ActorX.Structs.Animations;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Extensions;

namespace FortnitePorting.Rendering.Animation.Pose;

public sealed class BakedAnimTrack
{
    public int BoneIndex { get; set; }
    public string BoneName { get; set; } = string.Empty;
    public FVector[] Positions { get; set; } = [];
    public FQuat[] Rotations { get; set; } = [];
    public FVector[] Scales { get; set; } = [];
}

public sealed class BakedAnimClip
{
    public string Name { get; set; } = string.Empty;
    public float Duration { get; set; }
    public float Fps { get; set; } = 30f;
    public int FrameCount { get; set; }
    public bool Loop { get; set; } = true;
    public string[] FacialPoseNames { get; set; } = [];
    public float[][] FacialWeightsPerFrame { get; set; } = [];
    public BakedAnimTrack[] Tracks { get; set; } = [];
}

public sealed class SkeletonSnapshot
{
    public string[] BoneNames { get; set; } = [];
    public int[] ParentIndices { get; set; } = [];
    public FTransform[] RefLocalPose { get; set; } = [];
    public Dictionary<string, (string BoneName, FTransform Relative)> Sockets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public FacialPoseSnapshot? Facial { get; set; }
    public bool HasCoreBodySkeleton { get; set; }
}

public partial class SkeletalPoseEvaluator
{
    private readonly string[] _boneNames;
    private readonly Dictionary<string, int> _boneNameToIndex;
    private readonly FTransform[] _refLocalPose;
    private readonly int[] _parentIndices;
    private readonly Matrix4[] _inverseBindPose;
    private readonly FTransform[] _modelPose;
    private readonly Matrix4[] _modelMatrices;
    private readonly Matrix4[] _skinMatrices;
    private readonly FTransform[] _localPose;
    private readonly bool[] _isHeadDescendant;
    private readonly int[] _footBoneIndices;
    private readonly float _footRestMinY;
    private readonly int _rootBoneIndex;
    private readonly int _pelvisBoneIndex;
    private readonly FReferenceSkeleton? _targetRefSkeleton;
    private bool _sequenceRetargetedByCue4Parse;
    private bool _suppressFacialBoneApply;
    private bool _suppressNaturalBlink;
    private float _smoothedGroundOffsetY;
    private float _appliedGroundOffsetY;
    private readonly Dictionary<string, (string BoneName, FTransform Relative)> _sockets = new(StringComparer.OrdinalIgnoreCase);
    private int[] _trackRemap = [];
    private EBoneTranslationRetargetingMode[] _retargetModes = [];
    private FVector[] _skelRefTranslations = [];
    private bool[] _hasSkelRefTranslation = [];

    public List<AnimMontageSection> MontageSections = [];
    private int _montageSectionIndex;
    private float _wallClockTime;
    private float _lastSequenceTime;

    public FacialPoseEvaluator? FacialEvaluator { get; set; }
    public DynamicBoneSolver DynamicBones { get; }
    public IReadOnlyDictionary<string, int> BoneNameToIndex => _boneNameToIndex;

    public int BoneCount => _refLocalPose.Length;
    public Matrix4[] SkinMatrices => _skinMatrices;

    public bool HasBone(string boneName) => _boneNameToIndex.ContainsKey(boneName);

    public float Time;
    public float Speed = 1f;
    public bool IsPlaying = true;
    public bool Loop = true;
    public Action? OnPlaybackFinished;

    public CAnimSequence? Sequence { get; private set; }
    public BakedAnimClip? ActiveBakedClip { get; private set; }
    private int[] _bakedTrackRemap = [];
    private int[] _bakedFacialRemap = [];
    private float[] _bakedFacialScratch = [];
    public float AnimStartTime { get; private set; }
    public float AnimEndTime { get; private set; }
    public float PlayRate { get; private set; } = 1f;

    public string? CurrentSectionName =>
        MontageSections.Count > 0 && _montageSectionIndex < MontageSections.Count
            ? MontageSections[_montageSectionIndex].Name
            : null;

    public float Duration
    {
        get
        {
            if (ActiveBakedClip is { } baked)
                return Math.Max(baked.Duration, 0f);
            var span = Math.Max(AnimEndTime - AnimStartTime, 0f);
            var rate = Math.Abs(PlayRate);
            if (rate < 1e-6f) rate = 1f;
            return span / rate;
        }
    }

    public SkeletalPoseEvaluator(SkeletonSnapshot snapshot)
    {
        var boneCount = snapshot.BoneNames.Length;
        _boneNames = (string[])snapshot.BoneNames.Clone();
        _boneNameToIndex = new Dictionary<string, int>(boneCount, StringComparer.OrdinalIgnoreCase);
        _refLocalPose = new FTransform[boneCount];
        _parentIndices = (int[])snapshot.ParentIndices.Clone();
        _inverseBindPose = new Matrix4[boneCount];
        _modelPose = new FTransform[boneCount];
        _modelMatrices = new Matrix4[boneCount];
        _skinMatrices = new Matrix4[boneCount];
        _localPose = new FTransform[boneCount];
        _isHeadDescendant = new bool[boneCount];
        _trackRemap = new int[boneCount];
        Array.Fill(_trackRemap, -1);

        for (var i = 0; i < boneCount; i++)
        {
            _boneNameToIndex[_boneNames[i]] = i;
            _refLocalPose[i] = (FTransform)snapshot.RefLocalPose[i].Clone();
            _refLocalPose[i].Normalize();
            _localPose[i] = (FTransform)_refLocalPose[i].Clone();
        }

        BuildModelSpace(_refLocalPose, _modelPose);
        for (var i = 0; i < boneCount; i++)
        {
            var bindMatrix = _modelPose[i].ToMatrix4();
            _modelMatrices[i] = bindMatrix;
            _inverseBindPose[i] = Matrix4.Invert(bindMatrix);
            _skinMatrices[i] = Matrix4.Identity;

            var p = _parentIndices[i];
            while (p >= 0 && p < boneCount)
            {
                if (_boneNames[p].Equals("head", StringComparison.OrdinalIgnoreCase)
                    || _boneNames[p].Equals("faceAttach", StringComparison.OrdinalIgnoreCase))
                {
                    _isHeadDescendant[i] = true;
                    break;
                }
                p = _parentIndices[p];
            }
        }

        var footList = new List<int>(4);
        if (_boneNameToIndex.ContainsKey("foot_l") && _boneNameToIndex.ContainsKey("foot_r") && _boneNameToIndex.ContainsKey("pelvis"))
        {
            foreach (var fName in new[] { "foot_l", "foot_r", "ball_l", "ball_r" })
                if (_boneNameToIndex.TryGetValue(fName, out var fIdx))
                    footList.Add(fIdx);
        }
        _footBoneIndices = footList.ToArray();
        var minY = float.MaxValue;
        for (var fi = 0; fi < _footBoneIndices.Length; fi++)
            minY = MathF.Min(minY, _modelMatrices[_footBoneIndices[fi]].Row3.Y);
        _footRestMinY = _footBoneIndices.Length >= 2 ? minY : 0f;
        _rootBoneIndex = _boneNameToIndex.TryGetValue("root", out var rIdx) ? rIdx : -1;
        _pelvisBoneIndex = _boneNameToIndex.TryGetValue("pelvis", out var pvIdx) ? pvIdx : -1;

        foreach (var kv in snapshot.Sockets)
            _sockets[kv.Key] = (kv.Value.BoneName, (FTransform)kv.Value.Relative.Clone());

        if (snapshot.Facial is not null)
            FacialEvaluator = FacialPoseEvaluator.CreateFromSnapshot(snapshot.Facial);

        DynamicBones = new DynamicBoneSolver(_boneNames, _parentIndices, _modelMatrices);
    }

    public SkeletonSnapshot ExportSkeletonSnapshot()
    {
        var refCopy = new FTransform[BoneCount];
        for (var i = 0; i < BoneCount; i++)
            refCopy[i] = (FTransform)_refLocalPose[i].Clone();
        var sockCopy = new Dictionary<string, (string BoneName, FTransform Relative)>(_sockets.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _sockets)
            sockCopy[kv.Key] = (kv.Value.BoneName, (FTransform)kv.Value.Relative.Clone());
        return new SkeletonSnapshot
        {
            BoneNames = (string[])_boneNames.Clone(),
            ParentIndices = (int[])_parentIndices.Clone(),
            RefLocalPose = refCopy,
            Sockets = sockCopy,
            Facial = FacialEvaluator?.ExportSnapshot(),
            HasCoreBodySkeleton = HasBone("pelvis") || HasBone("spine_01")
        };
    }

    public SkeletalPoseEvaluator(IReadOnlyList<MeshBoneDto> refSkeleton, FTransform[]? refBonePose = null, FReferenceSkeleton? targetRefSkeleton = null)
    {
        var boneCount = refSkeleton.Count;
        _boneNames = new string[boneCount];
        _boneNameToIndex = new Dictionary<string, int>(boneCount, StringComparer.OrdinalIgnoreCase);
        _refLocalPose = new FTransform[boneCount];
        _parentIndices = new int[boneCount];
        _inverseBindPose = new Matrix4[boneCount];
        _modelPose = new FTransform[boneCount];
        _modelMatrices = new Matrix4[boneCount];
        _skinMatrices = new Matrix4[boneCount];
        _localPose = new FTransform[boneCount];
        _isHeadDescendant = new bool[boneCount];
        _trackRemap = new int[boneCount];
        Array.Fill(_trackRemap, -1);

        for (var i = 0; i < boneCount; i++)
        {
            var bone = refSkeleton[i];
            _boneNames[i] = bone.Name;
            _boneNameToIndex[_boneNames[i]] = i;
            _parentIndices[i] = bone.ParentIndex;

            if (refBonePose is not null && i < refBonePose.Length)
                _refLocalPose[i] = (FTransform) refBonePose[i].Clone();
            else
                _refLocalPose[i] = (FTransform) bone.Transform.Clone();

            _refLocalPose[i].Normalize();
            _localPose[i] = (FTransform) _refLocalPose[i].Clone();
        }

        BuildModelSpace(_refLocalPose, _modelPose);
        for (var i = 0; i < boneCount; i++)
        {
            var bindMatrix = _modelPose[i].ToMatrix4();
            _modelMatrices[i] = bindMatrix;
            _inverseBindPose[i] = Matrix4.Invert(bindMatrix);
            _skinMatrices[i] = Matrix4.Identity;

            // Mark descendants of "head" / "faceAttach" (excluding "head" itself)
            // so body-only animations don't distort per-character facial rigs.
            var p = _parentIndices[i];
            while (p >= 0 && p < boneCount)
            {
                if (_boneNames[p].Equals("head", StringComparison.OrdinalIgnoreCase)
                    || _boneNames[p].Equals("faceAttach", StringComparison.OrdinalIgnoreCase))
                {
                    _isHeadDescendant[i] = true;
                    break;
                }
                p = _parentIndices[p];
            }
        }

        // Collect exact human foot/ball bones for stance foot grounding during emotes (skips quadrupeds & props).
        var footList = new List<int>(4);
        var hasFootL = _boneNameToIndex.ContainsKey("foot_l");
        var hasFootR = _boneNameToIndex.ContainsKey("foot_r");
        if (hasFootL && hasFootR && _boneNameToIndex.ContainsKey("pelvis"))
        {
            foreach (var fName in new[] { "foot_l", "foot_r", "ball_l", "ball_r" })
            {
                if (_boneNameToIndex.TryGetValue(fName, out var fIdx))
                    footList.Add(fIdx);
            }
        }
        _footBoneIndices = footList.ToArray();
        var minY = float.MaxValue;
        for (var fi = 0; fi < _footBoneIndices.Length; fi++)
            minY = MathF.Min(minY, _modelMatrices[_footBoneIndices[fi]].Row3.Y);
        _footRestMinY = _footBoneIndices.Length >= 2 ? minY : 0f;
        _rootBoneIndex = _boneNameToIndex.TryGetValue("root", out var rIdx) ? rIdx : -1;
        _pelvisBoneIndex = _boneNameToIndex.TryGetValue("pelvis", out var pvIdx) ? pvIdx : -1;
        _targetRefSkeleton = targetRefSkeleton;

        DynamicBones = new DynamicBoneSolver(_boneNames, _parentIndices, _modelMatrices);
    }

    public bool EnableFootGrounding { get; set; } = true;
    public bool LockHorizontalRootMotion { get; set; } = true;
    public bool UseCue4ParseRetargetTracks { get; set; } = true;
    public SkeletalPoseEvaluator? GroundOffsetSource { get; set; }
    public float LastGroundOffsetMeters => _smoothedGroundOffsetY;

    public bool SyncGroundOffsetFromSource()
    {
        var target = GroundOffsetSource is { } src ? src.LastGroundOffsetMeters : _smoothedGroundOffsetY;
        var delta = target - _appliedGroundOffsetY;
        if (MathF.Abs(delta) <= 0.0005f) return false;
        _smoothedGroundOffsetY = target;
        _appliedGroundOffsetY = target;
        var shiftMat = Matrix4.CreateTranslation(0f, delta, 0f);
        var shiftCmZ = delta * 100f;
        for (var i = 0; i < BoneCount; i++)
        {
            _modelMatrices[i] *= shiftMat;
            var mp = _modelPose[i];
            mp.Translation = new FVector(mp.Translation.X, mp.Translation.Y, mp.Translation.Z + shiftCmZ);
            _modelPose[i] = mp;
            _skinMatrices[i] = _inverseBindPose[i] * _modelMatrices[i];
        }
        return true;
    }

    public void LoadSockets(USkeleton? skeleton, USkeletalMesh? mesh)
    {
        _sockets.Clear();
        if (skeleton?.Sockets is { Length: > 0 } skelSockets)
            AppendSockets(_sockets, skelSockets);
        if (mesh?.Sockets is { Length: > 0 } meshSockets)
            AppendSockets(_sockets, meshSockets);
    }

    internal static void AppendSockets(Dictionary<string, (string BoneName, FTransform Relative)> target, FPackageIndex[] socketPackageIndices)
    {
        foreach (var socketPackageIndex in socketPackageIndices)
        {
            if (socketPackageIndex.Load<USkeletalMeshSocket>() is not { } skSocket)
                continue;
            var sName = skSocket.SocketName.Text;
            var bName = skSocket.BoneName.Text;
            if (string.IsNullOrEmpty(sName) || string.IsNullOrEmpty(bName))
                continue;
            var relScale = skSocket.RelativeScale.IsNearlyZero(1e-4f) ? FVector.OneVector : skSocket.RelativeScale;
            var rel = new FTransform(
                skSocket.RelativeRotation.Quaternion(),
                skSocket.RelativeLocation,
                relScale);
            rel.Normalize();
            target[sName] = (bName, rel);
        }
    }

    public bool HasSocket(string socketName) => _sockets.ContainsKey(socketName);

    public bool TryGetSocketTransform(string socketName, out FTransform transform)
    {
        if (_sockets.TryGetValue(socketName, out var binding))
        {
            if (!TryGetBoneTransform(binding.BoneName, out var boneTf))
            {
                transform = FTransform.Identity;
                return false;
            }
            var rel = (FTransform)binding.Relative.Clone();
            rel.Normalize();
            boneTf.Normalize();
            transform = rel * boneTf;
            transform.Normalize();
            return true;
        }
        return TryGetBoneTransform(socketName, out transform);
    }

    public bool TryGetBoneMatrix(string boneName, out Matrix4 matrix)
    {
        if (_boneNameToIndex.TryGetValue(boneName, out var index))
        {
            matrix = _modelMatrices[index];
            return true;
        }

        matrix = Matrix4.Identity;
        return false;
    }

    public bool TryGetBoneTransform(string boneName, out FTransform transform)
    {
        if (_boneNameToIndex.TryGetValue(boneName, out var index))
        {
            transform = (FTransform) _modelPose[index].Clone();
            return true;
        }

        transform = FTransform.Identity;
        return false;
    }

    public void PlayBaked(BakedAnimClip clip, bool loop = true, float speed = 1f)
    {
        ClearMontageState();
        Sequence = null;
        ActiveBakedClip = clip;
        _smoothedGroundOffsetY = 0f;
        _appliedGroundOffsetY = 0f;
        _sequenceRetargetedByCue4Parse = false;
        AnimStartTime = 0f;
        AnimEndTime = Math.Max(clip.Duration, 0f);
        PlayRate = 1f;
        Time = 0f;
        Loop = loop;
        Speed = speed;
        IsPlaying = true;

        _bakedTrackRemap = new int[BoneCount];
        Array.Fill(_bakedTrackRemap, -1);
        for (var ti = 0; ti < clip.Tracks.Length; ti++)
        {
            if (_boneNameToIndex.TryGetValue(clip.Tracks[ti].BoneName, out var bIdx))
                _bakedTrackRemap[bIdx] = ti;
        }

        if (FacialEvaluator is not null && clip.FacialPoseNames.Length > 0)
        {
            _bakedFacialRemap = new int[clip.FacialPoseNames.Length];
            for (var fi = 0; fi < clip.FacialPoseNames.Length; fi++)
                _bakedFacialRemap[fi] = FacialEvaluator.PoseNameToIndex.TryGetValue(clip.FacialPoseNames[fi], out var pIdx) ? pIdx : -1;
            _bakedFacialScratch = new float[FacialEvaluator.PoseCount];
        }
        else
        {
            _bakedFacialRemap = [];
            _bakedFacialScratch = [];
        }

        EvaluateBaked(0f);
    }

    public BakedAnimClip? BakeCurrentAnimation(string clipName, float fps = 30f, int maxFrames = 900, bool forceLoop = true)
    {
        if (ActiveBakedClip is { } existing)
            return existing;
        if (Sequence is null)
            return null;

        var savedTime = Time;
        var savedPlaying = IsPlaying;
        var savedLastSeqTime = _lastSequenceTime;
        var savedSmooth = _smoothedGroundOffsetY;
        var savedApplied = _appliedGroundOffsetY;

        try
        {
            var dur = Math.Max(Duration, 0.033f);
            var safeFps = Math.Clamp(fps, 10f, 60f);
            var frameCount = Math.Clamp((int)MathF.Ceiling(dur * safeFps) + 1, 2, Math.Max(2, maxFrames));
            var effFps = frameCount > 1 ? (frameCount - 1) / dur : safeFps;

            var posBuf = new FVector[BoneCount][];
            var rotBuf = new FQuat[BoneCount][];
            var sclBuf = new FVector[BoneCount][];
            var moved = new bool[BoneCount];
            for (var b = 0; b < BoneCount; b++)
            {
                posBuf[b] = new FVector[frameCount];
                rotBuf[b] = new FQuat[frameCount];
                sclBuf[b] = new FVector[frameCount];
            }

            var hasFacial = FacialEvaluator is { PoseCount: > 0 };
            var facialCount = hasFacial ? FacialEvaluator!.PoseCount : 0;
            var facialFrames = hasFacial ? new float[frameCount][] : [];
            var anyFacialNonZero = false;

            // Never mutate facial bones during bake: neutral bone tracks are saved separately from FacialWeightsPerFrame
            // so EvaluateBaked() applies facial pose deltas EXACTLY ONCE (no 2x exaggerated smiles!) and never freezes a random blink.
            var savedWallClock = _wallClockTime;
            _suppressFacialBoneApply = true;
            _suppressNaturalBlink = true;
            _wallClockTime = 0f;
            try
            {
                for (var f = 0; f < frameCount; f++)
                {
                    Time = frameCount > 1 ? (f / (float)(frameCount - 1)) * dur : 0f;
                    SampleCurrent();
                    for (var b = 0; b < BoneCount; b++)
                    {
                        var lp = _localPose[b];
                        posBuf[b][f] = lp.Translation;
                        rotBuf[b][f] = lp.Rotation;
                        sclBuf[b][f] = lp.Scale3D;
                        if (!moved[b])
                        {
                            var rp = _refLocalPose[b];
                            var dPos = (lp.Translation - rp.Translation).SizeSquared();
                            var dot = MathF.Abs(lp.Rotation.X * rp.Rotation.X + lp.Rotation.Y * rp.Rotation.Y + lp.Rotation.Z * rp.Rotation.Z + lp.Rotation.W * rp.Rotation.W);
                            var dScl = (lp.Scale3D - rp.Scale3D).SizeSquared();
                            if (dPos > 0.0025f || dot < 0.999998f || dScl > 0.00001f)
                                moved[b] = true;
                        }
                    }
                    if (hasFacial)
                    {
                        var wSpan = FacialEvaluator!.LastPoseWeights;
                        var arr = new float[facialCount];
                        for (var pi = 0; pi < wSpan.Length && pi < facialCount; pi++)
                        {
                            arr[pi] = wSpan[pi];
                            if (MathF.Abs(arr[pi]) > 0.002f) anyFacialNonZero = true;
                        }
                        facialFrames[f] = arr;
                    }
                }
            }
            finally
            {
                _suppressFacialBoneApply = false;
                _suppressNaturalBlink = false;
                _wallClockTime = savedWallClock;
            }

            var tracks = new List<BakedAnimTrack>(BoneCount / 2);
            for (var b = 0; b < BoneCount; b++)
            {
                if (!moved[b]) continue;
                tracks.Add(new BakedAnimTrack
                {
                    BoneIndex = b,
                    BoneName = _boneNames[b],
                    Positions = posBuf[b],
                    Rotations = rotBuf[b],
                    Scales = sclBuf[b]
                });
            }

            return new BakedAnimClip
            {
                Name = clipName,
                Duration = dur,
                Fps = effFps,
                FrameCount = frameCount,
                Loop = forceLoop || Loop,
                FacialPoseNames = anyFacialNonZero ? FacialEvaluator!.PoseNames.ToArray() : [],
                FacialWeightsPerFrame = anyFacialNonZero ? facialFrames : [],
                Tracks = tracks.ToArray()
            };
        }
        finally
        {
            Time = savedTime;
            IsPlaying = savedPlaying;
            _lastSequenceTime = savedLastSeqTime;
            _smoothedGroundOffsetY = savedSmooth;
            _appliedGroundOffsetY = savedApplied;
            SampleCurrent();
        }
    }

    public void Play(CAnimSequence sequence, bool loop = true, float speed = 1f)
    {
        ClearMontageState();
        ActiveBakedClip = null;
        _smoothedGroundOffsetY = 0f;
        _appliedGroundOffsetY = 0f;
        _sequenceRetargetedByCue4Parse = false;
        Sequence = sequence;
        Time = 0f;
        Loop = loop;
        Speed = speed;
        IsPlaying = true;
        ApplyPlaybackRange(AnimPlaybackRange.FromSequence(sequence));
        _trackRemap = CreateIdentityTrackRemap(BoneCount, sequence.Tracks.Count);
    }

    public void Play(UAnimationAsset animation, USkeleton animationSkeleton, bool loop = true, float speed = 1f)
    {
        ClearMontageState();
        ActiveBakedClip = null;
        _smoothedGroundOffsetY = 0f;
        _appliedGroundOffsetY = 0f;
        _sequenceRetargetedByCue4Parse = false;
        BuildRetargetData(animationSkeleton);
        Speed = speed;
        IsPlaying = true;
        Time = 0f;

        if (animation is UAnimMontage montage)
        {
            MontageSections = BuildMontageSections(montage, animationSkeleton, _boneNames, UseCue4ParseRetargetTracks ? _targetRefSkeleton : null, out var resolvedSkel);
            if (resolvedSkel is not null && !ReferenceEquals(resolvedSkel, animationSkeleton))
                BuildRetargetData(resolvedSkel);
            if (MontageSections.Count == 0)
                throw new InvalidOperationException("Montage produced no playable sections.");

            ActivateMontageSection(0);
            return;
        }

        var animationSet = animation switch
        {
            UAnimSequence animSequence => animationSkeleton.ConvertAnims(animSequence),
            UAnimComposite composite => animationSkeleton.ConvertAnims(composite),
            _ => throw new ArgumentException($"Unsupported animation type: {animation.GetType().Name}")
        };

        if (animationSet.Sequences.Count == 0)
            throw new InvalidOperationException("Animation asset produced no sequences.");

        var sequence = animationSet.Sequences[0];
        if (UseCue4ParseRetargetTracks && _targetRefSkeleton is not null && !sequence.IsAdditive)
        {
            sequence.RetargetTracks(_targetRefSkeleton);
            _sequenceRetargetedByCue4Parse = true;
        }
        _trackRemap = CreateTrackRemap(_boneNames, animationSkeleton, sequence);
        Sequence = sequence;
        Loop = loop;
        ApplyPlaybackRange(AnimPlaybackRange.FromSequence(sequence));
    }

    public void Stop()
    {
        IsPlaying = false;
        Sequence = null;
        ActiveBakedClip = null;
        Time = 0f;
        _lastSequenceTime = 0f;
        _smoothedGroundOffsetY = 0f;
        _appliedGroundOffsetY = 0f;
        ClearMontageState();
        DynamicBones.Reset();
        for (var i = 0; i < BoneCount; i++)
        {
            _localPose[i] = (FTransform)_refLocalPose[i].Clone();
            _modelPose[i] = (FTransform)_refLocalPose[i].Clone();
        }
        BuildModelSpace(_localPose, _modelPose);
        for (var i = 0; i < BoneCount; i++)
            _modelMatrices[i] = _modelPose[i].ToMatrix4();
        Array.Fill(_skinMatrices, Matrix4.Identity);
    }

    public void Pause() => IsPlaying = false;

    public void Resume()
    {
        if (Sequence is not null || ActiveBakedClip is not null)
            IsPlaying = true;
    }

    private const float HumanoidEyePitchBiasRad = -4.5f * (MathF.PI / 180f);

    /// <summary>
    /// Subtle natural downward eye gaze bias for humanoid rigs (classic l_eye/r_eye and MetaHuman 3L FACIAL_L_Eye/FACIAL_R_Eye).
    /// Derived strictly from the inter-eye horizontal vector so it stays axis-independent across rigs and head poses.
    /// Quadruped companions (eye_l/eye_r) are intentionally skipped.
    /// </summary>
    private void ApplyHumanoidEyeGazeBias(FTransform[] modelPose)
    {
        if (HasBone("tail_01") || HasBone("paw_fl") || HasBone("ear_l_01")) return;
        int lIdx = -1, rIdx = -1;
        if (_boneNameToIndex.TryGetValue("l_eye", out var cl) && _boneNameToIndex.TryGetValue("r_eye", out var cr))
        {
            lIdx = cl; rIdx = cr;
        }
        else if (_boneNameToIndex.TryGetValue("FACIAL_L_Eye", out var ml) && _boneNameToIndex.TryGetValue("FACIAL_R_Eye", out var mr))
        {
            lIdx = ml; rIdx = mr;
        }
        if (lIdx < 0 || rIdx < 0 || (uint)lIdx >= (uint)modelPose.Length || (uint)rIdx >= (uint)modelPose.Length)
            return;

        var axis = modelPose[lIdx].Translation - modelPose[rIdx].Translation;
        axis.Z = 0f;
        if (axis.SizeSquared() < 1e-4f) return;
        axis.Normalize();
        var qBias = new FQuat(axis, HumanoidEyePitchBiasRad);
        modelPose[lIdx].Rotation = qBias * modelPose[lIdx].Rotation;
        modelPose[lIdx].Rotation.Normalize();
        modelPose[rIdx].Rotation = qBias * modelPose[rIdx].Rotation;
        modelPose[rIdx].Rotation.Normalize();
    }

    public void Seek(float timeSeconds)
    {
        if (Sequence is null && ActiveBakedClip is null)
            return;

        var duration = Duration;
        Time = duration > 1e-6f ? Math.Clamp(timeSeconds, 0f, duration) : 0f;
        SampleCurrent();
    }

    public void JumpToSection(int index)
    {
        if (index < 0 || index >= MontageSections.Count)
            return;

        var wasPlaying = IsPlaying;
        ActivateMontageSection(index);
        IsPlaying = wasPlaying;
        Time = 0f;
        SampleCurrent();
    }

    public void JumpToSection(string name)
    {
        var index = MontageSections.FindIndex(section =>
            section.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            JumpToSection(index);
    }

    public void Update(float deltaTime)
    {
        _wallClockTime += deltaTime;
        if (Sequence is null && ActiveBakedClip is null)
        {
            EvaluateIdleFacial();
            return;
        }
        if (!IsPlaying)
            return;

        var duration = Duration;
        if (duration <= 1e-6f)
            return;

        Time += deltaTime * Speed;

        if (Loop)
        {
            Time %= duration;
            if (Time < 0f) Time += duration;
        }
        else if (Time >= duration
                 && (MontageSections.Count == 0 || !TryAdvanceMontageSection()))
        {
            Time = duration;
            IsPlaying = false;
            OnPlaybackFinished?.Invoke();
        }
        else if (Time < 0f)
        {
            Time = 0f;
        }

        SampleCurrent();
    }

    public void SampleCurrent()
    {
        if (ActiveBakedClip is not null)
        {
            EvaluateBaked(Time);
            return;
        }
        if (Sequence is null)
            return;

        var rate = Math.Abs(PlayRate) < 1e-6f ? 1f : Math.Abs(PlayRate);
        var sequenceTime = AnimStartTime + Time * rate;
        sequenceTime = Math.Clamp(sequenceTime, AnimStartTime, AnimEndTime);

        var sequenceLength = AnimPlaybackRange.SequenceLength(Sequence);
        if (sequenceLength <= 1e-6f || Sequence.NumFrames <= 0)
        {
            Evaluate(0f);
            return;
        }

        // NumFrames is exclusive at the end — GetBoneTransform indexes keys with frame/frameCount*keyCount,
        // so frame == NumFrames overflows the key array (common when non-looping playback hits Duration).
        var maxFrame = Math.Max(Sequence.NumFrames - 1e-3f, 0f);
        var frame = Math.Clamp(sequenceTime / sequenceLength * Sequence.NumFrames, 0f, maxFrame);
        _lastSequenceTime = sequenceTime;
        Evaluate(frame);
    }

    public void EvaluateIdleFacial()
    {
        for (var i = 0; i < BoneCount; i++)
            _localPose[i] = _refLocalPose[i];

        if (Scene.CurrentRenderSettings.FacialAnimations && FacialEvaluator is not null)
            FacialEvaluator.ApplyFacialPoses(_localPose, null, 0f, _wallClockTime);

        BuildModelSpace(_localPose, _modelPose);
        ApplyHumanoidEyeGazeBias(_modelPose);
        var idleOff = GroundOffsetSource?.LastGroundOffsetMeters ?? 0f;
        _smoothedGroundOffsetY = idleOff;
        _appliedGroundOffsetY = idleOff;
        var idleShiftMat = MathF.Abs(idleOff) > 0.0005f ? Matrix4.CreateTranslation(0f, idleOff, 0f) : Matrix4.Identity;
        var idleShiftCmZ = idleOff * 100f;
        for (var i = 0; i < BoneCount; i++)
        {
            var poseMatrix = _modelPose[i].ToMatrix4();
            if (MathF.Abs(idleOff) > 0.0005f)
            {
                poseMatrix *= idleShiftMat;
                var mp = _modelPose[i];
                mp.Translation = new FVector(mp.Translation.X, mp.Translation.Y, mp.Translation.Z + idleShiftCmZ);
                _modelPose[i] = mp;
            }
            _modelMatrices[i] = poseMatrix;
            _skinMatrices[i] = _inverseBindPose[i] * poseMatrix;
        }
    }

    private void EvaluateBaked(float timeSec)
    {
        var clip = ActiveBakedClip;
        if (clip is null || clip.FrameCount <= 0) return;

        var dur = Math.Max(clip.Duration, 1e-6f);
        var fPos = Math.Clamp(timeSec / dur, 0f, 1f) * Math.Max(clip.FrameCount - 1, 0);
        var f0 = Math.Clamp((int)MathF.Floor(fPos), 0, clip.FrameCount - 1);
        var f1 = Math.Min(f0 + 1, clip.FrameCount - 1);
        var alpha = fPos - f0;

        for (var boneIndex = 0; boneIndex < BoneCount; boneIndex++)
        {
            var localTransform = _refLocalPose[boneIndex];
            var trackIdx = boneIndex < _bakedTrackRemap.Length ? _bakedTrackRemap[boneIndex] : -1;
            if (trackIdx >= 0 && trackIdx < clip.Tracks.Length)
            {
                var tr = clip.Tracks[trackIdx];
                var p0 = tr.Positions[Math.Min(f0, tr.Positions.Length - 1)];
                var p1 = tr.Positions[Math.Min(f1, tr.Positions.Length - 1)];
                var r0 = tr.Rotations[Math.Min(f0, tr.Rotations.Length - 1)];
                var r1 = tr.Rotations[Math.Min(f1, tr.Rotations.Length - 1)];
                var s0 = tr.Scales[Math.Min(f0, tr.Scales.Length - 1)];
                var s1 = tr.Scales[Math.Min(f1, tr.Scales.Length - 1)];

                var pos = p0 + (p1 - p0) * alpha;
                var rot = FQuat.Slerp(r0, r1, alpha);
                rot.Normalize();
                var scl = s0 + (s1 - s0) * alpha;
                if (scl.Equals(FVector.ZeroVector)) scl = FVector.OneVector;

                if (LockHorizontalRootMotion)
                    pos = PinHorizontalRootOrPelvis(boneIndex, pos);
                localTransform = new FTransform(rot, pos, scl);
            }
            localTransform.Normalize();
            _localPose[boneIndex] = localTransform;
        }

        if (Scene.CurrentRenderSettings.FacialAnimations && FacialEvaluator is not null)
        {
            if (clip.FacialWeightsPerFrame.Length > 0 && _bakedFacialRemap.Length > 0)
            {
                Array.Clear(_bakedFacialScratch, 0, _bakedFacialScratch.Length);
                var w0 = clip.FacialWeightsPerFrame[Math.Min(f0, clip.FacialWeightsPerFrame.Length - 1)];
                var w1 = clip.FacialWeightsPerFrame[Math.Min(f1, clip.FacialWeightsPerFrame.Length - 1)];
                for (var fi = 0; fi < _bakedFacialRemap.Length; fi++)
                {
                    var dstIdx = _bakedFacialRemap[fi];
                    if (dstIdx < 0 || dstIdx >= _bakedFacialScratch.Length) continue;
                    var a = fi < w0.Length ? w0[fi] : 0f;
                    var b = fi < w1.Length ? w1[fi] : 0f;
                    _bakedFacialScratch[dstIdx] = a + (b - a) * alpha;
                }
                FacialEvaluator.ApplyBakedWeights(_localPose, _bakedFacialScratch, _wallClockTime);
            }
            else
            {
                FacialEvaluator.ApplyBakedWeights(_localPose, [], _wallClockTime);
            }
        }

        BuildModelSpace(_localPose, _modelPose);
        ApplyHumanoidEyeGazeBias(_modelPose);

        for (var i = 0; i < BoneCount; i++)
            _modelMatrices[i] = _modelPose[i].ToMatrix4();

        if (GroundOffsetSource is { } offsetSrc)
        {
            _smoothedGroundOffsetY = offsetSrc.LastGroundOffsetMeters;
        }
        else if (EnableFootGrounding && _footBoneIndices.Length >= 2)
        {
            var curMinY = float.MaxValue;
            for (var fi = 0; fi < _footBoneIndices.Length; fi++)
                curMinY = MathF.Min(curMinY, _modelMatrices[_footBoneIndices[fi]].Row3.Y);
            var rawOff = _footRestMinY - curMinY;
            var targetOff = MathF.Abs(rawOff) > 0.008f ? Math.Clamp(rawOff, -0.55f, 0.22f) : 0f;
            _smoothedGroundOffsetY = MathF.Abs(targetOff - _smoothedGroundOffsetY) > 0.12f
                ? targetOff
                : _smoothedGroundOffsetY + (targetOff - _smoothedGroundOffsetY) * 0.35f;
        }
        else
        {
            _smoothedGroundOffsetY = 0f;
        }

        _appliedGroundOffsetY = _smoothedGroundOffsetY;
        if (MathF.Abs(_smoothedGroundOffsetY) > 0.0005f)
        {
            var shiftMat = Matrix4.CreateTranslation(0f, _smoothedGroundOffsetY, 0f);
            var shiftCmZ = _smoothedGroundOffsetY * 100f;
            for (var i = 0; i < BoneCount; i++)
            {
                _modelMatrices[i] *= shiftMat;
                var mp = _modelPose[i];
                mp.Translation = new FVector(mp.Translation.X, mp.Translation.Y, mp.Translation.Z + shiftCmZ);
                _modelPose[i] = mp;
            }
        }

        for (var i = 0; i < BoneCount; i++)
            _skinMatrices[i] = _inverseBindPose[i] * _modelMatrices[i];
    }

    private FVector PinHorizontalRootOrPelvis(int boneIndex, FVector pos)
    {
        if (boneIndex == _rootBoneIndex)
        {
            var refRoot = _refLocalPose[boneIndex].Translation;
            return new FVector(refRoot.X, refRoot.Y, pos.Z);
        }
        if (boneIndex == _pelvisBoneIndex)
        {
            // Softly clamp pelvis horizontal sway via tanh (keeps natural ~10cm hip sway while pinning traveling emotes on the pedestal!)
            const float maxSwayCm = 14f;
            var refPelvis = _refLocalPose[boneIndex].Translation;
            var dx = pos.X - refPelvis.X;
            var dy = pos.Y - refPelvis.Y;
            var r = MathF.Sqrt(dx * dx + dy * dy);
            if (r > 0.001f)
            {
                var scale = (maxSwayCm * MathF.Tanh(r / maxSwayCm)) / r;
                return new FVector(refPelvis.X + dx * scale, refPelvis.Y + dy * scale, pos.Z);
            }
        }
        return pos;
    }

    public void AdvanceWallClock(float deltaTime)
    {
        _wallClockTime += Math.Max(0f, deltaTime);
    }

    public void SolveDynamicBones(
        float deltaTime,
        in Matrix4 actorWorldMatrix,
        IReadOnlyList<(Vector3 Center, float Radius)>? externalColliders,
        bool enabled,
        float strength)
    {
        if (DynamicBones.DynamicBoneCount == 0) return;
        if (!enabled)
        {
            DynamicBones.Reset();
            return;
        }
        DynamicBones.Solve(deltaTime, actorWorldMatrix, _modelMatrices, _skinMatrices, _inverseBindPose, externalColliders, strength);
    }

    public int BodyColliderCount => DynamicBones.BodyColliderCount;

    public void AppendBodyColliders(in Matrix4 actorWorldMatrix, List<(Vector3 Center, float Radius)> outColliders) =>
        DynamicBones.AppendBodyColliders(actorWorldMatrix, _modelMatrices, outColliders);

    public void Evaluate(float frame)
    {
        if (Sequence is null)
        {
            EvaluateIdleFacial();
            return;
        }

        var frameCount = Math.Max(Sequence.NumFrames, 1);
        var trackCount = Sequence.Tracks.Count;

        var allowFacial = Scene.CurrentRenderSettings.FacialAnimations;
        for (var boneIndex = 0; boneIndex < BoneCount; boneIndex++)
        {
            var localTransform = _refLocalPose[boneIndex];
            var boneName = _boneNames[boneIndex];
            var isFacialBone = _isHeadDescendant[boneIndex]
                               || boneName.StartsWith("FACIAL_", StringComparison.OrdinalIgnoreCase);
            // Never overwrite facial rig bones with raw unretargeted body-animation bone tracks;
            // facial motion is driven authentically by UPoseAsset + animation float curves below!
            var trackIndex = !isFacialBone && boneIndex < _trackRemap.Length ? _trackRemap[boneIndex] : -1;

            if (trackIndex >= 0 && trackIndex < trackCount)
            {
                var track = Sequence.Tracks[trackIndex];
                if (track.HasKeys())
                {
                    var rotation = localTransform.Rotation;
                    var position = localTransform.Translation;
                    var scale = localTransform.Scale3D.Equals(FVector.ZeroVector) ? FVector.OneVector : localTransform.Scale3D;
                    track.GetBoneTransform(frame, frameCount, ref rotation, ref position, ref scale);
                    if (scale.Equals(FVector.ZeroVector))
                        scale = FVector.OneVector;
                    rotation.Normalize();

                    position = _sequenceRetargetedByCue4Parse ? position : RetargetTranslation(boneIndex, position);
                    if (LockHorizontalRootMotion)
                        position = PinHorizontalRootOrPelvis(boneIndex, position);
                    localTransform = new FTransform(rotation, position, scale);
                }
            }

            localTransform.Normalize();
            _localPose[boneIndex] = localTransform;
        }

        if (allowFacial && FacialEvaluator is not null)
        {
            FacialEvaluator.ApplyFacialPoses(
                _localPose,
                Sequence.OriginalSequence,
                _lastSequenceTime,
                _wallClockTime,
                applyToBones: !_suppressFacialBoneApply,
                includeNaturalBlink: !_suppressNaturalBlink);
        }

        BuildModelSpace(_localPose, _modelPose);
        ApplyHumanoidEyeGazeBias(_modelPose);

        for (var i = 0; i < BoneCount; i++)
            _modelMatrices[i] = _modelPose[i].ToMatrix4();

        // Keep lowest stance foot grounded on the floor during emotes/crouches/leg lifts (no floating or sinking).
        // Non-foot parts (Head, Hair, Hat, FaceAcc) inherit GroundOffsetSource from Body so the head NEVER detaches!
        if (GroundOffsetSource is { } offsetSrc)
        {
            _smoothedGroundOffsetY = offsetSrc.LastGroundOffsetMeters;
        }
        else if (EnableFootGrounding && _footBoneIndices.Length >= 2)
        {
            var curMinY = float.MaxValue;
            for (var fi = 0; fi < _footBoneIndices.Length; fi++)
                curMinY = MathF.Min(curMinY, _modelMatrices[_footBoneIndices[fi]].Row3.Y);
            var rawOff = _footRestMinY - curMinY;
            var targetOff = MathF.Abs(rawOff) > 0.008f ? Math.Clamp(rawOff, -0.55f, 0.22f) : 0f;
            _smoothedGroundOffsetY = MathF.Abs(targetOff - _smoothedGroundOffsetY) > 0.12f
                ? targetOff
                : _smoothedGroundOffsetY + (targetOff - _smoothedGroundOffsetY) * 0.35f;
        }
        else
        {
            _smoothedGroundOffsetY = 0f;
        }

        _appliedGroundOffsetY = _smoothedGroundOffsetY;
        if (MathF.Abs(_smoothedGroundOffsetY) > 0.0005f)
        {
            var shiftMat = Matrix4.CreateTranslation(0f, _smoothedGroundOffsetY, 0f);
            var shiftCmZ = _smoothedGroundOffsetY * 100f;
            for (var i = 0; i < BoneCount; i++)
            {
                _modelMatrices[i] *= shiftMat;
                var mp = _modelPose[i];
                mp.Translation = new FVector(mp.Translation.X, mp.Translation.Y, mp.Translation.Z + shiftCmZ);
                _modelPose[i] = mp;
            }
        }

        for (var i = 0; i < BoneCount; i++)
            _skinMatrices[i] = _inverseBindPose[i] * _modelMatrices[i];
    }

    private void BuildRetargetData(USkeleton animationSkeleton)
    {
        _retargetModes = new EBoneTranslationRetargetingMode[BoneCount];
        _skelRefTranslations = new FVector[BoneCount];
        _hasSkelRefTranslation = new bool[BoneCount];
        Array.Fill(_retargetModes, EBoneTranslationRetargetingMode.Skeleton);

        var boneInfo = animationSkeleton.ReferenceSkeleton.FinalRefBoneInfo;
        var bonePose = animationSkeleton.ReferenceSkeleton.FinalRefBonePose;
        var boneTree = animationSkeleton.BoneTree;

        var skelLookup = new Dictionary<string, int>(boneInfo.Length, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < boneInfo.Length; i++)
            skelLookup[boneInfo[i].Name.Text] = i;

        for (var meshBoneIndex = 0; meshBoneIndex < BoneCount; meshBoneIndex++)
        {
            var boneName = _boneNames[meshBoneIndex];
            if (skelLookup.TryGetValue(boneName, out var skelIdx))
            {
                if (boneTree is not null && skelIdx < boneTree.Length)
                    _retargetModes[meshBoneIndex] = boneTree[skelIdx];
                else if (boneName.Equals("root", StringComparison.OrdinalIgnoreCase)
                         || boneName.Equals("pelvis", StringComparison.OrdinalIgnoreCase))
                    _retargetModes[meshBoneIndex] = EBoneTranslationRetargetingMode.Animation;

                if (bonePose is not null && skelIdx < bonePose.Length)
                {
                    _skelRefTranslations[meshBoneIndex] = bonePose[skelIdx].Translation;
                    _hasSkelRefTranslation[meshBoneIndex] = true;
                }
            }

            // Never allow raw cross-skeleton absolute translation on facial bones
            if (boneName.StartsWith("FACIAL_", StringComparison.OrdinalIgnoreCase)
                && _retargetModes[meshBoneIndex] == EBoneTranslationRetargetingMode.Animation)
            {
                _retargetModes[meshBoneIndex] = EBoneTranslationRetargetingMode.Skeleton;
            }
        }
    }

    private FVector RetargetTranslation(int boneIndex, FVector animPosition)
    {
        var refPos = _refLocalPose[boneIndex].Translation;
        var mode = boneIndex < _retargetModes.Length
            ? _retargetModes[boneIndex]
            : EBoneTranslationRetargetingMode.Skeleton;

        return mode switch
        {
            EBoneTranslationRetargetingMode.Animation => animPosition,
            EBoneTranslationRetargetingMode.AnimationScaled when _hasSkelRefTranslation[boneIndex] =>
                ScaleTranslation(animPosition, refPos, _skelRefTranslations[boneIndex]),
            EBoneTranslationRetargetingMode.AnimationRelative when _hasSkelRefTranslation[boneIndex] =>
                refPos + (animPosition - _skelRefTranslations[boneIndex]),
            _ => refPos
        };
    }

    private static FVector ScaleTranslation(FVector animPos, FVector meshRefPos, FVector skelRefPos)
    {
        var skelLen = skelRefPos.Size();
        if (skelLen <= 1e-4f) return meshRefPos;
        var meshLen = meshRefPos.Size();
        return animPos * (meshLen / skelLen);
    }

    private void ApplyPlaybackRange(AnimPlaybackRange range)
    {
        AnimStartTime = range.StartTime;
        AnimEndTime = range.EndTime;
        PlayRate = range.PlayRate;
    }

    private void BuildModelSpace(FTransform[] localPose, FTransform[] outModel)
    {
        for (var i = 0; i < localPose.Length; i++)
        {
            var parent = _parentIndices[i];
            if (parent >= 0)
            {
                localPose[i].Normalize();
                outModel[parent].Normalize();
                outModel[i] = localPose[i] * outModel[parent];
            }
            else
            {
                outModel[i] = localPose[i];
                outModel[i].Normalize();
            }
        }
    }
}
