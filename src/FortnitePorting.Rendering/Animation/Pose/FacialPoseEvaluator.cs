using CUE4Parse_Conversion.PoseAsset;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Animation.CurveExpression;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Objects.UObject;

namespace FortnitePorting.Rendering.Animation.Pose;

public sealed record FacialPoseBoneDeltaDto(int BoneIndex, FVector DeltaPos, FQuat DeltaRot, FVector DeltaScale);

public sealed record FacialPoseSnapshot(
    string[] PoseNames,
    FacialPoseBoneDeltaDto[][] PoseDeltas,
    int[] BlinkPoseIndices,
    bool IsMetaHuman3L,
    bool IsLegacyFace);

public sealed class FacialPoseEvaluator
{
    private readonly record struct PoseBoneDelta(
        int BoneIndex,
        FVector DeltaPos,
        FQuat DeltaRot,
        FVector DeltaScale);

    private readonly Dictionary<string, int> _poseNameToIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _poseNames;
    private readonly PoseBoneDelta[][] _poseDeltas;
    private readonly int[] _blinkPoseIndices;
    private readonly int[] _smilePoseIndices;
    private readonly int[] _cheekUpPoseIndices;
    private readonly bool _isMetaHuman3L;
    private readonly bool _isLegacyFace;

    public bool EnableDefaultIdleSmile { get; set; }

    private readonly UCurveExpressionsDataAsset? _legacyTo3L;
    private readonly UCurveExpressionsDataAsset? _threeLToLegacy;

    // Reusable per-frame scratch buffers (zero heap allocations on render thread)
    private readonly Dictionary<string, float> _curveValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly float[] _poseWeights;
    private readonly List<float> _exprStack = new(16);

    public int PoseCount { get; }
    public bool HasBlinkPoses => _blinkPoseIndices.Length > 0;
    public IReadOnlyList<string> PoseNames => _poseNames;
    public IReadOnlyDictionary<string, int> PoseNameToIndex => _poseNameToIndex;
    public ReadOnlySpan<float> LastPoseWeights => _poseWeights;

    private FacialPoseEvaluator(
        Dictionary<string, int> poseNameToIndex,
        string[] poseNames,
        PoseBoneDelta[][] poseDeltas,
        int[] blinkPoseIndices,
        bool isMetaHuman3L,
        bool isLegacyFace,
        UCurveExpressionsDataAsset? legacyTo3L,
        UCurveExpressionsDataAsset? threeLToLegacy)
    {
        _poseNameToIndex = poseNameToIndex;
        _poseNames = poseNames;
        _poseDeltas = poseDeltas;
        _blinkPoseIndices = blinkPoseIndices;
        _smilePoseIndices = FindMatchingPoseIndices(poseNames, IsSmilePoseName);
        _cheekUpPoseIndices = FindMatchingPoseIndices(poseNames, IsCheekUpPoseName);
        _isMetaHuman3L = isMetaHuman3L;
        _isLegacyFace = isLegacyFace;
        _legacyTo3L = legacyTo3L;
        _threeLToLegacy = threeLToLegacy;
        PoseCount = poseDeltas.Length;
        _poseWeights = new float[PoseCount];
    }

    public FacialPoseSnapshot ExportSnapshot()
    {
        var deltas = new FacialPoseBoneDeltaDto[_poseDeltas.Length][];
        for (var i = 0; i < _poseDeltas.Length; i++)
        {
            var src = _poseDeltas[i];
            var dst = new FacialPoseBoneDeltaDto[src.Length];
            for (var j = 0; j < src.Length; j++)
                dst[j] = new FacialPoseBoneDeltaDto(src[j].BoneIndex, src[j].DeltaPos, src[j].DeltaRot, src[j].DeltaScale);
            deltas[i] = dst;
        }
        return new FacialPoseSnapshot(
            (string[])_poseNames.Clone(),
            deltas,
            (int[])_blinkPoseIndices.Clone(),
            _isMetaHuman3L,
            _isLegacyFace);
    }

    public static FacialPoseEvaluator CreateFromSnapshot(FacialPoseSnapshot snap)
    {
        var nameToIdx = new Dictionary<string, int>(snap.PoseNames.Length, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < snap.PoseNames.Length; i++)
        {
            if (!string.IsNullOrEmpty(snap.PoseNames[i]))
                nameToIdx[snap.PoseNames[i]] = i;
        }
        var deltas = new PoseBoneDelta[snap.PoseDeltas.Length][];
        for (var i = 0; i < snap.PoseDeltas.Length; i++)
        {
            var src = snap.PoseDeltas[i];
            var dst = new PoseBoneDelta[src.Length];
            for (var j = 0; j < src.Length; j++)
                dst[j] = new PoseBoneDelta(src[j].BoneIndex, src[j].DeltaPos, src[j].DeltaRot, src[j].DeltaScale);
            deltas[i] = dst;
        }
        return new FacialPoseEvaluator(
            nameToIdx,
            (string[])snap.PoseNames.Clone(),
            deltas,
            (int[])snap.BlinkPoseIndices.Clone(),
            snap.IsMetaHuman3L,
            snap.IsLegacyFace,
            null,
            null);
    }

    public void ApplyBakedWeights(FTransform[] localPose, ReadOnlySpan<float> weights, float wallClockTime)
    {
        if (PoseCount == 0) return;
        Array.Clear(_poseWeights, 0, _poseWeights.Length);

        var hasActiveBlink = false;
        var count = Math.Min(weights.Length, _poseWeights.Length);
        for (var i = 0; i < count; i++)
            _poseWeights[i] = weights[i];
        for (var bi = 0; bi < _blinkPoseIndices.Length; bi++)
        {
            var pIdx = _blinkPoseIndices[bi];
            if (pIdx >= 0 && pIdx < _poseWeights.Length && MathF.Abs(_poseWeights[pIdx]) > 0.02f)
            {
                hasActiveBlink = true;
                break;
            }
        }

        if (!hasActiveBlink && _blinkPoseIndices.Length > 0)
        {
            var blinkWeight = ComputeNaturalBlinkWeight(wallClockTime);
            if (blinkWeight > 0.001f)
            {
                for (var bi = 0; bi < _blinkPoseIndices.Length; bi++)
                {
                    var pIdx = _blinkPoseIndices[bi];
                    if (blinkWeight > _poseWeights[pIdx])
                        _poseWeights[pIdx] = blinkWeight;
                }
            }
        }

        for (var pIdx = 0; pIdx < PoseCount; pIdx++)
        {
            var w = _poseWeights[pIdx];
            if (MathF.Abs(w) <= 0.001f) continue;

            var deltas = _poseDeltas[pIdx];
            for (var di = 0; di < deltas.Length; di++)
            {
                ref readonly var d = ref deltas[di];
                var bIdx = d.BoneIndex;
                if ((uint)bIdx >= (uint)localPose.Length) continue;

                ref var lp = ref localPose[bIdx];
                lp.Translation += d.DeltaPos * w;

                var qDelta = w >= 0f
                    ? FQuat.Slerp(FQuat.Identity, d.DeltaRot, Math.Clamp(w, 0f, 1.25f))
                    : FQuat.Slerp(FQuat.Identity, d.DeltaRot.Inverse(), Math.Clamp(-w, 0f, 1.25f));
                lp.Rotation = qDelta * lp.Rotation;
                lp.Rotation.Normalize();
                lp.Scale3D += d.DeltaScale * w;
            }
        }
    }

    public static FacialPoseEvaluator? TryCreate(
        UPoseAsset poseAsset,
        IReadOnlyDictionary<string, int> boneNameToIndex,
        UCurveExpressionsDataAsset? legacyTo3L = null,
        UCurveExpressionsDataAsset? threeLToLegacy = null)
    {
        if (!poseAsset.TryConvert(out var converted) || converted.Poses.Count == 0)
            return null;

        var poseNameToIndex = new Dictionary<string, int>(converted.Poses.Count, StringComparer.OrdinalIgnoreCase);
        var poseNames = new string[converted.Poses.Count];
        var poseDeltas = new PoseBoneDelta[converted.Poses.Count][];
        var blinkIndices = new List<int>(4);
        var deltasScratch = new List<PoseBoneDelta>(32);

        for (var pIdx = 0; pIdx < converted.Poses.Count; pIdx++)
        {
            var pose = converted.Poses[pIdx];
            poseNames[pIdx] = pose.PoseName ?? string.Empty;
            if (!string.IsNullOrEmpty(pose.PoseName))
            {
                poseNameToIndex[pose.PoseName] = pIdx;
                if (IsBlinkPoseName(pose.PoseName))
                    blinkIndices.Add(pIdx);
            }

            deltasScratch.Clear();
            foreach (var key in pose.Keys)
            {
                if (!boneNameToIndex.TryGetValue(key.BoneName, out var meshBoneIdx))
                    continue;

                var rot = key.Rotation;
                rot.Normalize();
                // Canonicalize shortest-arc hemisphere so Slerp never spins ~300 deg when W < 0!
                if (rot.W < 0f)
                {
                    rot.X = -rot.X;
                    rot.Y = -rot.Y;
                    rot.Z = -rot.Z;
                    rot.W = -rot.W;
                }
                var isZeroPos = MathF.Abs(key.Location.X) < 1e-5f && MathF.Abs(key.Location.Y) < 1e-5f && MathF.Abs(key.Location.Z) < 1e-5f;
                var isIdentRot = MathF.Abs(rot.X) < 1e-5f && MathF.Abs(rot.Y) < 1e-5f && MathF.Abs(rot.Z) < 1e-5f;
                // UE5 additive UPoseAsset stores Scale3D deltas around (0,0,0), NOT (1,1,1) (PoseAsset.cpp:519,531)!
                var isZeroScale = MathF.Abs(key.Scale.X) < 1e-5f && MathF.Abs(key.Scale.Y) < 1e-5f && MathF.Abs(key.Scale.Z) < 1e-5f;
                if (isZeroPos && isIdentRot && isZeroScale)
                    continue;

                deltasScratch.Add(new PoseBoneDelta(meshBoneIdx, key.Location, rot, key.Scale));
            }
            poseDeltas[pIdx] = deltasScratch.Count > 0 ? deltasScratch.ToArray() : [];
        }

        var is3L = boneNameToIndex.ContainsKey("FACIAL_C_FacialRoot");
        var isLegacy = boneNameToIndex.ContainsKey("faceAttach");
        return new FacialPoseEvaluator(
            poseNameToIndex,
            poseNames,
            poseDeltas,
            blinkIndices.ToArray(),
            is3L,
            isLegacy,
            legacyTo3L,
            threeLToLegacy);
    }

    private static int[] FindMatchingPoseIndices(string[] poseNames, Func<string, bool> predicate)
    {
        var list = new List<int>(4);
        for (var i = 0; i < poseNames.Length; i++)
        {
            if (!string.IsNullOrEmpty(poseNames[i]) && predicate(poseNames[i]))
                list.Add(i);
        }
        return list.Count > 0 ? list.ToArray() : [];
    }

    private static bool IsSmilePoseName(string name) =>
        !name.Contains("frown", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("narrow", StringComparison.OrdinalIgnoreCase)
        && (name.Contains("_smile_pose", StringComparison.OrdinalIgnoreCase)
            || name.Equals("smile", StringComparison.OrdinalIgnoreCase)
            || name.Contains("mouth_smile", StringComparison.OrdinalIgnoreCase)
            || name.Contains("mouthCornerPull", StringComparison.OrdinalIgnoreCase));

    private static bool IsCheekUpPoseName(string name) =>
        name.Contains("cheek_up_pose", StringComparison.OrdinalIgnoreCase)
        || name.Contains("cheekRaise", StringComparison.OrdinalIgnoreCase);

    private static bool IsBlinkPoseName(string name) =>
        !name.Contains("noblink", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("unblink", StringComparison.OrdinalIgnoreCase)
        && (name.Contains("blink", StringComparison.OrdinalIgnoreCase)
            || name.Contains("eye_close", StringComparison.OrdinalIgnoreCase)
            || name.Contains("eyeclose", StringComparison.OrdinalIgnoreCase)
            || name.Contains("eyes_close", StringComparison.OrdinalIgnoreCase)
            || name.Contains("eyelid_close", StringComparison.OrdinalIgnoreCase)
            || name.Contains("eyelids_close", StringComparison.OrdinalIgnoreCase)
            || name.Contains("eyes_closed", StringComparison.OrdinalIgnoreCase));

    public void ApplyFacialPoses(
        FTransform[] localPose,
        UAnimSequence? animSequence,
        float sequenceTime,
        float wallClockTime,
        bool applyToBones = true,
        bool includeNaturalBlink = true)
    {
        if (PoseCount == 0) return;

        Array.Clear(_poseWeights, 0, _poseWeights.Length);
        _curveValues.Clear();

        var hasActiveAnimBlink = false;
        var floatCurves = animSequence?.CompressedCurveData?.FloatCurves;
        if (floatCurves is { Length: > 0 })
        {
            var isAnim3L = false;
            var isAnimLegacy = false;

            for (var i = 0; i < floatCurves.Length; i++)
            {
                var fc = floatCurves[i];
                var cName = fc.CurveName.Text;
                if (string.IsNullOrEmpty(cName)) continue;

                var val = fc.FloatCurve.Eval(sequenceTime);
                _curveValues[cName] = val;

                if (cName.Equals("is_3l", StringComparison.OrdinalIgnoreCase)
                    || cName.StartsWith("CTRL_expressions_", StringComparison.OrdinalIgnoreCase))
                    isAnim3L = true;
                else if (cName.Contains("mouth_", StringComparison.OrdinalIgnoreCase)
                         || cName.Contains("brow_", StringComparison.OrdinalIgnoreCase)
                         || cName.Contains("eye_blink", StringComparison.OrdinalIgnoreCase))
                    isAnimLegacy = true;
            }

            if (_isMetaHuman3L && isAnimLegacy && !isAnim3L && _legacyTo3L?.ExpressionData?.ExpressionMap is { } l23Map)
            {
                EvaluateExpressionMap(l23Map, ref hasActiveAnimBlink);
            }
            else if (_isLegacyFace && isAnim3L && _threeLToLegacy?.ExpressionData?.ExpressionMap is { } t2LMap)
            {
                EvaluateExpressionMap(t2LMap, ref hasActiveAnimBlink);
            }
            else
            {
                foreach (var (cName, val) in _curveValues)
                {
                    if (MathF.Abs(val) > 0.001f && _poseNameToIndex.TryGetValue(cName, out var pIdx))
                    {
                        _poseWeights[pIdx] = Math.Clamp(val, -1.25f, 1.25f);
                        // Only suppress natural blinking when a blink curve ACTUALLY maps to a valid pose!
                        if (MathF.Abs(val) > 0.02f && IsBlinkPoseName(cName))
                            hasActiveAnimBlink = true;
                    }
                }
            }
        }

        // Gentle resting Fortnite lobby smile on human characters when the idle animation contains NO mouth curves
        if (EnableDefaultIdleSmile && _smilePoseIndices.Length > 0)
        {
            var hasMouthCurve = false;
            foreach (var (cName, val) in _curveValues)
            {
                if (MathF.Abs(val) > 0.02f && (cName.Contains("mouth", StringComparison.OrdinalIgnoreCase)
                    || cName.Contains("smile", StringComparison.OrdinalIgnoreCase)
                    || cName.Contains("frown", StringComparison.OrdinalIgnoreCase)
                    || cName.Contains("jaw", StringComparison.OrdinalIgnoreCase)
                    || cName.Contains("lip", StringComparison.OrdinalIgnoreCase)))
                {
                    hasMouthCurve = true;
                    break;
                }
            }
            if (!hasMouthCurve)
            {
                for (var i = 0; i < _smilePoseIndices.Length; i++)
                    _poseWeights[_smilePoseIndices[i]] = MathF.Max(_poseWeights[_smilePoseIndices[i]], 0.38f);
                for (var i = 0; i < _cheekUpPoseIndices.Length; i++)
                    _poseWeights[_cheekUpPoseIndices[i]] = MathF.Max(_poseWeights[_cheekUpPoseIndices[i]], 0.16f);
            }
        }

        // Natural Fortnite lobby blink when no animation blink curve is active
        if (includeNaturalBlink && !hasActiveAnimBlink && _blinkPoseIndices.Length > 0)
        {
            var blinkWeight = ComputeNaturalBlinkWeight(wallClockTime);
            if (blinkWeight > 0.001f)
            {
                for (var bi = 0; bi < _blinkPoseIndices.Length; bi++)
                {
                    var pIdx = _blinkPoseIndices[bi];
                    if (blinkWeight > _poseWeights[pIdx])
                        _poseWeights[pIdx] = blinkWeight;
                }
            }
        }

        if (!applyToBones) return;

        // Apply active pose deltas additively onto localPose
        for (var pIdx = 0; pIdx < PoseCount; pIdx++)
        {
            var w = _poseWeights[pIdx];
            if (MathF.Abs(w) <= 0.001f) continue;

            var deltas = _poseDeltas[pIdx];
            for (var di = 0; di < deltas.Length; di++)
            {
                ref readonly var d = ref deltas[di];
                var bIdx = d.BoneIndex;
                if ((uint)bIdx >= (uint)localPose.Length) continue;

                ref var lp = ref localPose[bIdx];
                lp.Translation += d.DeltaPos * w;

                var qDelta = w >= 0f
                    ? FQuat.Slerp(FQuat.Identity, d.DeltaRot, Math.Clamp(w, 0f, 1.25f))
                    : FQuat.Slerp(FQuat.Identity, d.DeltaRot.Inverse(), Math.Clamp(-w, 0f, 1.25f));
                // Match UE5 PoseAsset.cpp:528 (Delta * FinalAtom) and line 531 (Scale3D += DeltaScale, additive around 0)!
                lp.Rotation = qDelta * lp.Rotation;
                lp.Rotation.Normalize();

                lp.Scale3D += d.DeltaScale * w;
            }
        }
    }

    private void EvaluateExpressionMap(
        Dictionary<FName, FExpressionObject> exprMap,
        ref bool hasActiveAnimBlink)
    {
        foreach (var (targetName, exprObj) in exprMap)
        {
            if (!_poseNameToIndex.TryGetValue(targetName.Text, out var pIdx))
                continue;

            var val = EvaluateRpnExpression(exprObj.Expression);
            if (float.IsNaN(val) || float.IsInfinity(val))
                continue;

            var clamped = Math.Clamp(val, -1.25f, 1.25f);
            _poseWeights[pIdx] = clamped;
            if (MathF.Abs(clamped) > 0.02f && IsBlinkPoseName(targetName.Text))
                hasActiveAnimBlink = true;
        }
    }

    private float EvaluateRpnExpression(System.Collections.IList elements)
    {
        _exprStack.Clear();
        for (var i = 0; i < elements.Count; i++)
        {
            switch (elements[i])
            {
                case OpElement<float> fEl:
                    _exprStack.Add(fEl.Value);
                    break;
                case OpElement<FName> nEl:
                    _exprStack.Add(_curveValues.TryGetValue(nEl.Value.Text, out var cv) ? cv : 0f);
                    break;
                case OpElement<EOperator> opEl:
                    ApplyOperator(opEl.Value);
                    break;
                case OpElement<FFunctionRef> fnEl:
                    ApplyFunction(fnEl.Value.Index);
                    break;
            }
        }
        return _exprStack.Count > 0 ? _exprStack[^1] : 0f;
    }

    private float PopStack()
    {
        if (_exprStack.Count == 0) return 0f;
        var v = _exprStack[^1];
        _exprStack.RemoveAt(_exprStack.Count - 1);
        return v;
    }

    private void ApplyOperator(EOperator op)
    {
        if (op == EOperator.Negate)
        {
            var a = PopStack();
            _exprStack.Add(-a);
            return;
        }
        var b = PopStack();
        var a2 = PopStack();
        var res = op switch
        {
            EOperator.Add => a2 + b,
            EOperator.Subtract => a2 - b,
            EOperator.Multiply => a2 * b,
            EOperator.Divide => MathF.Abs(b) > 1e-6f ? a2 / b : 0f,
            EOperator.Modulo => MathF.Abs(b) > 1e-6f ? a2 % b : 0f,
            EOperator.Power => MathF.Pow(MathF.Max(a2, 0f), b),
            EOperator.FloorDivide => MathF.Abs(b) > 1e-6f ? MathF.Floor(a2 / b) : 0f,
            _ => 0f
        };
        _exprStack.Add(res);
    }

    private void ApplyFunction(int fnIndex)
    {
        switch (fnIndex)
        {
            case 0: // clamp(val, min, max)
            {
                var max = PopStack();
                var min = PopStack();
                var val = PopStack();
                _exprStack.Add(Math.Clamp(val, min, max));
                break;
            }
            case 1: // min
            {
                var b = PopStack();
                var a = PopStack();
                _exprStack.Add(MathF.Min(a, b));
                break;
            }
            case 2: // max
            {
                var b = PopStack();
                var a = PopStack();
                _exprStack.Add(MathF.Max(a, b));
                break;
            }
            case >= 3 and <= 16:
            {
                var a = PopStack();
                var res = fnIndex switch
                {
                    3 => MathF.Abs(a),
                    4 => MathF.Round(a),
                    5 => MathF.Ceiling(a),
                    6 => MathF.Floor(a),
                    7 => MathF.Sin(a),
                    8 => MathF.Cos(a),
                    9 => MathF.Tan(a),
                    10 => MathF.Asin(Math.Clamp(a, -1f, 1f)),
                    11 => MathF.Acos(Math.Clamp(a, -1f, 1f)),
                    12 => MathF.Atan(a),
                    13 => MathF.Sqrt(MathF.Max(a, 0f)),
                    14 => a > 1e-6f ? 1f / MathF.Sqrt(a) : 0f,
                    15 => a > 1e-6f ? MathF.Log(a) : 0f,
                    16 => MathF.Exp(Math.Clamp(a, -20f, 20f)),
                    _ => a
                };
                _exprStack.Add(res);
                break;
            }
            case 17:
                _exprStack.Add(MathF.E);
                break;
            case 18:
                _exprStack.Add(MathF.PI);
                break;
            default:
                _exprStack.Add(0f);
                break;
        }
    }

    public static float ComputeNaturalBlinkWeight(float timeSeconds)
    {
        // Natural ~4.2s blink cycle with occasional quick double-blink at ~12.6s
        const float cycle = 4.2f;
        var phase = timeSeconds % cycle;
        if (phase < 0f) phase += cycle;

        static float BlinkEnvelope(float t)
        {
            if (t is < 0f or > 0.21f) return 0f;
            if (t < 0.07f)
            {
                var u = t / 0.07f;
                return u * u * (3f - 2f * u);
            }
            if (t < 0.105f) return 1f;
            var v = 1f - (t - 0.105f) / 0.105f;
            return v * v * (3f - 2f * v);
        }

        var w = BlinkEnvelope(phase - 3.65f);
        var cycleIdx = (int)(timeSeconds / cycle);
        if (cycleIdx % 3 == 2)
        {
            w = MathF.Max(w, BlinkEnvelope(phase - 3.92f));
        }
        return w;
    }
}
