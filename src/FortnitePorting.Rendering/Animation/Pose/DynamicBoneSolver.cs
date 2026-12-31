using OpenTK.Mathematics;

namespace FortnitePorting.Rendering.Animation.Pose;

public sealed class DynamicBoneSolver
{
    private readonly struct DynamicNode
    {
        public readonly int BoneIndex;
        public readonly int ParentIndex;
        public readonly Vector3 LocalRestDir;
        public readonly Vector3 LocalBindDown;
        public readonly float RestLength;
        public readonly float Stiffness;
        public readonly float Damping;
        public readonly float GravityScale;
        public readonly float MaxAngleRad;
        public readonly bool IsPinned;

        public DynamicNode(
            int boneIndex,
            int parentIndex,
            Vector3 localRestDir,
            Vector3 localBindDown,
            float restLength,
            float stiffness,
            float damping,
            float gravityScale,
            float maxAngleRad,
            bool isPinned)
        {
            BoneIndex = boneIndex;
            ParentIndex = parentIndex;
            LocalRestDir = localRestDir;
            LocalBindDown = localBindDown;
            RestLength = restLength;
            Stiffness = stiffness;
            Damping = damping;
            GravityScale = gravityScale;
            MaxAngleRad = maxAngleRad;
            IsPinned = isPinned;
        }
    }

    private static readonly string[] ExcludedKeywords =
    [
        "root", "pelvis", "spine", "neck", "head", "clavicle",
        "upperarm", "lowerarm", "hand", "thigh", "calf", "foot", "ball",
        "thumb", "index", "middle", "ring", "pinky", "toe",
        "ik_", "_ik", "vb_", "twist", "facial_", "faceattach",
        "weapon", "camera", "prop_", "socket"
    ];

    private static readonly string[] DynamicKeywords =
    [
        "hair", "ponytail", "pigtail", "braid", "bang", "fringe", "lock", "strand",
        "ribbon", "bow", "scarf", "cape", "cloak", "coat", "skirt", "dress",
        "flap", "strap", "belt", "chain", "pendant", "necklace", "earring",
        "ear_l", "ear_r", "_ear", "ear_", "ears", "floppy",
        "tassel", "tail", "hood", "string", "cord", "lace", "dangle", "cloth",
        "dyn_", "_dyn", "jiggle", "phys", "sim_", "wing", "feather", "sleeve",
        "pouch", "holster", "keychain", "antenna", "tie", "plume", "trench",
        "jacket", "frill", "tutu", "lanyard", "bead", "bandana"
    ];

    private readonly DynamicNode[] _nodes;
    private readonly bool[] _isDynamic;
    private readonly Vector3[] _simTipWorld;
    private readonly Vector3[] _prevTipWorld;
    private readonly float[] _restColliderClearance;
    private readonly Matrix4[] _deltaMats;
    private readonly int[] _colliderBoneIndices;
    private readonly float[] _colliderBoneRadii;
    private readonly bool[] _colliderIsHead;
    private readonly Vector3[] _colliderHeadLocalUp;
    private bool _initialized;
    private float _physicsAccumulator;
    private Vector3 _lastActorOrigin;
    private const float FixedDt = 1f / 60f;
    private const int MaxSubsteps = 3;

    public int DynamicBoneCount => _nodes.Length;

    public DynamicBoneSolver(string[] boneNames, int[] parentIndices, Matrix4[] bindModelMatrices)
    {
        var count = boneNames.Length;
        _isDynamic = new bool[count];
        _deltaMats = new Matrix4[count];
        for (var i = 0; i < count; i++)
            _deltaMats[i] = Matrix4.Identity;

        // First pass: mark bones matching dynamic keywords (or inheriting from a dynamic parent)
        for (var i = 0; i < count; i++)
        {
            var name = boneNames[i];
            if (IsExcludedBone(name))
                continue;

            var parentDynamic = parentIndices[i] >= 0 && parentIndices[i] < i && _isDynamic[parentIndices[i]];
            if (parentDynamic || IsDynamicKeywordBone(name))
            {
                _isDynamic[i] = true;
            }
        }

        // Build child lookup, dynamic child counts, and subtree depths
        var firstChild = new int[count];
        Array.Fill(firstChild, -1);
        var dynChildCount = new int[count];
        var maxSubDepth = new int[count];
        for (var i = 0; i < count; i++)
        {
            var p = parentIndices[i];
            if (p >= 0 && p < count && firstChild[p] < 0)
                firstChild[p] = i;
            if (_isDynamic[i] && p >= 0 && p < count && _isDynamic[p])
                dynChildCount[p]++;
        }
        for (var i = count - 1; i >= 0; i--)
        {
            if (!_isDynamic[i]) continue;
            var p = parentIndices[i];
            if (p >= 0 && p < count && _isDynamic[p])
                maxSubDepth[p] = Math.Max(maxSubDepth[p], maxSubDepth[i] + 1);
        }

        var nodes = new List<DynamicNode>();
        var depthArr = new int[count];
        for (var i = 0; i < count; i++)
        {
            if (!_isDynamic[i]) continue;
            var p = parentIndices[i];
            depthArr[i] = (p >= 0 && _isDynamic[p]) ? depthArr[p] + 1 : 0;

            var bonePos = bindModelMatrices[i].Row3.Xyz;
            Vector3 localDir;
            float len;
            var invBone = Matrix4.Invert(bindModelMatrices[i]);
            var localBindDown = Vector3.TransformNormal(new Vector3(0f, -1f, 0f), invBone);
            if (localBindDown.LengthSquared > 1e-6f) localBindDown.Normalize();
            else localBindDown = new Vector3(0f, -1f, 0f);

            var childIdx = firstChild[i];
            if (childIdx >= 0)
            {
                var childPos = bindModelMatrices[childIdx].Row3.Xyz;
                var delta = childPos - bonePos;
                len = delta.Length;
                if (len < 0.015f) len = 0.08f;
                var worldDir = delta.LengthSquared > 1e-8f ? Vector3.Normalize(delta) : new Vector3(0f, -1f, 0f);
                localDir = Vector3.TransformNormal(worldDir, invBone);
                if (localDir.LengthSquared > 1e-6f) localDir.Normalize();
                else localDir = new Vector3(0f, -1f, 0f);
            }
            else
            {
                len = 0.085f;
                localDir = localBindDown;
            }

            var d = depthArr[i];
            var isAnchor = IsAnchorRootKeyword(boneNames[i]);
            var isPinned = (d == 0 && (dynChildCount[i] > 1 || maxSubDepth[i] >= 2 || isAnchor))
                           || (d > 0 && isAnchor && dynChildCount[i] > 1);
            var isEar = IsEarBoneName(boneNames[i]);
            // Keep ear bones (e.g. Bonesy) lively; tighten hair/cloth damping & stiffness so hair isn't overly springy
            var stiffness = isEar
                ? (d == 0 ? 55f : d == 1 ? 28f : d == 2 ? 18f : 12f)
                : (d == 0 ? 78f : d == 1 ? 48f : d == 2 ? 32f : 22f);
            var damping = isEar
                ? MathF.Min(0.26f, 0.16f + d * 0.02f)
                : MathF.Min(0.54f, 0.42f + d * 0.04f);
            var gravScale = isEar
                ? MathF.Min(1.0f, 0.45f + d * 0.12f)
                : MathF.Min(0.62f, 0.28f + d * 0.10f);
            var maxAngle = isEar
                ? MathHelper.DegreesToRadians(d == 0 ? 12f : d == 1 ? 28f : d == 2 ? 40f : 50f)
                : MathHelper.DegreesToRadians(d == 0 ? 10f : d == 1 ? 22f : d == 2 ? 32f : 40f);

            nodes.Add(new DynamicNode(i, p, localDir, localBindDown, len, stiffness, damping, gravScale, maxAngle, isPinned));
        }

        _nodes = nodes.ToArray();
        _simTipWorld = new Vector3[_nodes.Length];
        _prevTipWorld = new Vector3[_nodes.Length];
        _restColliderClearance = new float[_nodes.Length];

        // Collect internal body/head collider bones if present on this skeleton
        var colBones = new List<int>(5);
        var colRadii = new List<float>(5);
        var colIsHead = new List<bool>(5);
        var colHeadUp = new List<Vector3>(5);
        void TryAddCollider(string bName, float radius, bool isHead = false)
        {
            for (var i = 0; i < count; i++)
            {
                if (boneNames[i].Equals(bName, StringComparison.OrdinalIgnoreCase))
                {
                    colBones.Add(i);
                    colRadii.Add(radius);
                    colIsHead.Add(isHead);
                    if (isHead && i < bindModelMatrices.Length)
                    {
                        var invH = Matrix4.Invert(bindModelMatrices[i]);
                        var up = Vector3.TransformNormal(Vector3.UnitY, invH);
                        colHeadUp.Add(up.LengthSquared > 1e-6f ? Vector3.Normalize(up) : Vector3.UnitY);
                    }
                    else
                    {
                        colHeadUp.Add(Vector3.UnitY);
                    }
                    break;
                }
            }
        }
        TryAddCollider("head", 0.095f, isHead: true);
        TryAddCollider("neck_01", 0.055f);
        TryAddCollider("spine_03", 0.125f);
        TryAddCollider("spine_02", 0.112f);
        TryAddCollider("pelvis", 0.115f);
        TryAddCollider("clavicle_l", 0.085f);
        TryAddCollider("clavicle_r", 0.085f);
        TryAddCollider("upperarm_l", 0.075f);
        TryAddCollider("upperarm_r", 0.075f);
        _colliderBoneIndices = colBones.ToArray();
        _colliderBoneRadii = colRadii.ToArray();
        _colliderIsHead = colIsHead.ToArray();
        _colliderHeadLocalUp = colHeadUp.ToArray();
    }

    private static bool IsEarBoneName(string name) =>
        name.Contains("ear_l", StringComparison.OrdinalIgnoreCase)
        || name.Contains("ear_r", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_ear", StringComparison.OrdinalIgnoreCase)
        || name.Contains("ear_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("floppy", StringComparison.OrdinalIgnoreCase);

    private static bool IsExcludedBone(string name)
    {
        var isEarBone = IsEarBoneName(name);
        for (var i = 0; i < ExcludedKeywords.Length; i++)
        {
            var kw = ExcludedKeywords[i];
            if (isEarBone && kw == "head") continue;
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsAnchorRootKeyword(string name)
    {
        ReadOnlySpan<string> anchors = ["root", "base", "attach", "anchor", "master", "pivot", "ctrl", "offset"];
        for (var i = 0; i < anchors.Length; i++)
        {
            if (name.Contains(anchors[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsDynamicKeywordBone(string name)
    {
        for (var i = 0; i < DynamicKeywords.Length; i++)
        {
            if (name.Contains(DynamicKeywords[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public void Reset()
    {
        _initialized = false;
        _physicsAccumulator = 0f;
        for (var i = 0; i < _deltaMats.Length; i++)
            _deltaMats[i] = Matrix4.Identity;
    }

    public int BodyColliderCount => _colliderBoneIndices.Length;

    public void AppendBodyColliders(Matrix4 actorWorldMatrix, Matrix4[] modelMatrices, List<(Vector3 Center, float Radius)> outColliders)
    {
        for (var i = 0; i < _colliderBoneIndices.Length; i++)
        {
            var bIdx = _colliderBoneIndices[i];
            if ((uint)bIdx >= (uint)modelMatrices.Length) continue;
            var localPos = modelMatrices[bIdx].Row3.Xyz;
            if (_colliderIsHead[i])
            {
                var headUp = Vector3.TransformNormal(_colliderHeadLocalUp[i], modelMatrices[bIdx]);
                if (headUp.LengthSquared > 1e-6f) headUp.Normalize();
                else headUp = Vector3.UnitY;
                localPos += headUp * 0.075f;
            }
            var worldPos = Vector3.TransformPosition(localPos, actorWorldMatrix);
            outColliders.Add((worldPos, _colliderBoneRadii[i]));
        }
    }

    public void Solve(
        float deltaTime,
        in Matrix4 actorWorldMatrix,
        Matrix4[] modelMatrices,
        Matrix4[] skinMatrices,
        Matrix4[] inverseBindPose,
        IReadOnlyList<(Vector3 Center, float Radius)>? externalColliders,
        float strength)
    {
        if (_nodes.Length == 0) return;

        var actorOrigin = actorWorldMatrix.Row3.Xyz;
        if (_initialized && (actorOrigin - _lastActorOrigin).LengthSquared > 4.0f)
        {
            // Teleport guard: snap smoothly instead of launching hair across the room
            _initialized = false;
        }
        _lastActorOrigin = actorOrigin;

        if (deltaTime <= 0f) return;
        var dt = FixedDt;
        var steps = 1;
        if (_initialized)
        {
            _physicsAccumulator = MathF.Min(_physicsAccumulator + MathF.Min(deltaTime, 0.05f), FixedDt * MaxSubsteps);
            steps = (int)(_physicsAccumulator / FixedDt);
            if (steps <= 0)
            {
                // Apply cached deltas smoothly without advancing physics on ultra-high-refresh frames
                for (var ni = 0; ni < _nodes.Length; ni++)
                {
                    var bIdx = _nodes[ni].BoneIndex;
                    var newModel = modelMatrices[bIdx] * _deltaMats[bIdx];
                    modelMatrices[bIdx] = newModel;
                    skinMatrices[bIdx] = inverseBindPose[bIdx] * newModel;
                }
                return;
            }
            _physicsAccumulator -= steps * FixedDt;
        }
        var strengthClamped = Math.Clamp(strength, 0.1f, 2.5f);
        var invActor = Matrix4.Invert(actorWorldMatrix);

        for (var step = 0; step < steps; step++)
        for (var ni = 0; ni < _nodes.Length; ni++)
        {
            ref readonly var node = ref _nodes[ni];
            var bIdx = node.BoneIndex;
            var pIdx = node.ParentIndex;

            var animatedModel = modelMatrices[bIdx];
            if (pIdx >= 0 && (uint)pIdx < (uint)_deltaMats.Length && _isDynamic[pIdx])
            {
                animatedModel = animatedModel * _deltaMats[pIdx];
            }

            if (node.IsPinned)
            {
                _deltaMats[bIdx] = (pIdx >= 0 && (uint)pIdx < (uint)_deltaMats.Length && _isDynamic[pIdx])
                    ? _deltaMats[pIdx]
                    : Matrix4.Identity;
                if (step == steps - 1)
                {
                    modelMatrices[bIdx] = animatedModel;
                    skinMatrices[bIdx] = inverseBindPose[bIdx] * animatedModel;
                }
                continue;
            }

            var worldMat = animatedModel * actorWorldMatrix;
            var rootW = worldMat.Row3.Xyz;
            var restDirW = Vector3.TransformNormal(node.LocalRestDir, worldMat);
            if (restDirW.LengthSquared > 1e-8f) restDirW.Normalize();
            else restDirW = new Vector3(0f, -1f, 0f);

            var targetTipW = rootW + restDirW * node.RestLength;

            if (!_initialized)
            {
                _simTipWorld[ni] = targetTipW;
                _prevTipWorld[ni] = targetTipW;
                var minClearance = 1.0f;
                var useExternal = externalColliders is { Count: > 0 };
                if (useExternal)
                {
                    for (var ci = 0; ci < externalColliders!.Count; ci++)
                    {
                        var dist = Vector3.Distance(targetTipW, externalColliders[ci].Center);
                        if (dist < minClearance) minClearance = dist;
                    }
                }
                else
                {
                    for (var ci = 0; ci < _colliderBoneIndices.Length; ci++)
                    {
                        var cbIdx = _colliderBoneIndices[ci];
                        var localPos = modelMatrices[cbIdx].Row3.Xyz;
                        if (_colliderIsHead[ci])
                        {
                            var headUp = Vector3.TransformNormal(_colliderHeadLocalUp[ci], modelMatrices[cbIdx]);
                            if (headUp.LengthSquared > 1e-6f) headUp.Normalize();
                            else headUp = Vector3.UnitY;
                            localPos += headUp * 0.075f;
                        }
                        var cPos = Vector3.TransformPosition(localPos, actorWorldMatrix);
                        var dist = Vector3.Distance(targetTipW, cPos);
                        if (dist < minClearance) minClearance = dist;
                    }
                }
                _restColliderClearance[ni] = minClearance;
                _deltaMats[bIdx] = Matrix4.Identity;
                continue;
            }

            // Verlet velocity + spring restoration + relative tilt gravity (zero sag when upright)
            var vel = (_simTipWorld[ni] - _prevTipWorld[ni]) * (1f - node.Damping);
            _prevTipWorld[ni] = _simTipWorld[ni];

            var springForce = (targetTipW - _simTipWorld[ni]) * (node.Stiffness / MathF.Sqrt(strengthClamped));
            var restDownW = Vector3.TransformNormal(node.LocalBindDown, worldMat);
            if (restDownW.LengthSquared > 1e-8f) restDownW.Normalize();
            else restDownW = new Vector3(0f, -1f, 0f);
            var gravity = (new Vector3(0f, -1f, 0f) - restDownW) * (9.81f * node.GravityScale * 0.22f * strengthClamped);
            var nextTip = _simTipWorld[ni] + vel + (springForce + gravity) * (dt * dt * 18f);

            // Push out of external body collision spheres when provided, otherwise own bone colliders (avoid double-collision!)
            var maxAllowedRad = _restColliderClearance[ni] - 0.004f;
            if (maxAllowedRad > 0.01f)
            {
                if (externalColliders is { Count: > 0 })
                {
                    for (var ci = 0; ci < externalColliders.Count; ci++)
                    {
                        var (cPos, rawRad) = externalColliders[ci];
                        var cRad = MathF.Min(rawRad, maxAllowedRad);
                        var toTip = nextTip - cPos;
                        var distSq = toTip.LengthSquared;
                        if (distSq < cRad * cRad && distSq > 1e-8f)
                        {
                            nextTip = cPos + Vector3.Normalize(toTip) * cRad;
                        }
                    }
                }
                else
                {
                    for (var ci = 0; ci < _colliderBoneIndices.Length; ci++)
                    {
                        var cbIdx = _colliderBoneIndices[ci];
                        var localPos = modelMatrices[cbIdx].Row3.Xyz;
                        if (_colliderIsHead[ci])
                        {
                            var headUp = Vector3.TransformNormal(_colliderHeadLocalUp[ci], modelMatrices[cbIdx]);
                            if (headUp.LengthSquared > 1e-6f) headUp.Normalize();
                            else headUp = Vector3.UnitY;
                            localPos += headUp * 0.075f;
                        }
                        var cPos = Vector3.TransformPosition(localPos, actorWorldMatrix);
                        var cRad = MathF.Min(_colliderBoneRadii[ci], maxAllowedRad);
                        var toTip = nextTip - cPos;
                        var distSq = toTip.LengthSquared;
                        if (distSq < cRad * cRad && distSq > 1e-8f)
                        {
                            nextTip = cPos + Vector3.Normalize(toTip) * cRad;
                        }
                    }
                }
            }

            // Distance & cone-angle constraints
            var simDir = nextTip - rootW;
            if (simDir.LengthSquared > 1e-8f) simDir.Normalize();
            else simDir = restDirW;

            var maxAng = node.MaxAngleRad * Math.Clamp(strengthClamped, 0.4f, 1.5f);
            var dot = Math.Clamp(Vector3.Dot(restDirW, simDir), -1f, 1f);
            var ang = MathF.Acos(dot);
            if (ang > maxAng && ang > 1e-5f)
            {
                var axis = Vector3.Cross(restDirW, simDir);
                if (axis.LengthSquared > 1e-8f)
                {
                    axis.Normalize();
                    var qClamp = Quaternion.FromAxisAngle(axis, maxAng);
                    simDir = Vector3.Transform(restDirW, qClamp);
                }
            }

            _simTipWorld[ni] = rootW + simDir * node.RestLength;

            // Convert world-space swing rotation into model-space bone matrix delta
            var worldDeltaRot = FromToRotation(restDirW, simDir);
            var rootM = animatedModel.Row3.Xyz;
            var restDirM = Vector3.TransformNormal(restDirW, invActor);
            var simDirM = Vector3.TransformNormal(simDir, invActor);
            if (restDirM.LengthSquared > 1e-8f && simDirM.LengthSquared > 1e-8f)
            {
                restDirM.Normalize();
                simDirM.Normalize();
                var modelDeltaRot = FromToRotation(restDirM, simDirM);
                var pivotRot = Matrix4.CreateTranslation(-rootM)
                               * Matrix4.CreateFromQuaternion(modelDeltaRot)
                               * Matrix4.CreateTranslation(rootM);
                var newModel = animatedModel * pivotRot;
                _deltaMats[bIdx] = Matrix4.Invert(modelMatrices[bIdx]) * newModel;
                if (step == steps - 1)
                {
                    modelMatrices[bIdx] = newModel;
                    skinMatrices[bIdx] = inverseBindPose[bIdx] * newModel;
                }
            }
            else
            {
                _ = worldDeltaRot;
            }
        }

        _initialized = true;
    }

    private static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        var d = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (d > 0.99999f)
            return Quaternion.Identity;
        if (d < -0.99999f)
        {
            var ortho = MathF.Abs(from.X) < 0.8f ? Vector3.UnitX : Vector3.UnitY;
            var axis = Vector3.Normalize(Vector3.Cross(from, ortho));
            return Quaternion.FromAxisAngle(axis, MathF.PI);
        }
        var c = Vector3.Cross(from, to);
        var q = new Quaternion(c.X, c.Y, c.Z, 1f + d);
        q.Normalize();
        return q;
    }
}
