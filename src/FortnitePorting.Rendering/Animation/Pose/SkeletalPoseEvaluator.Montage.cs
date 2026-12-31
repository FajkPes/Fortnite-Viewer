using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Writers.ActorX.Structs.Animations;
using CUE4Parse.UE4.Assets.Exports.Animation;
using FortnitePorting.Rendering.Animation.Montage;

namespace FortnitePorting.Rendering.Animation.Pose;

public partial class SkeletalPoseEvaluator
{
    private void ClearMontageState()
    {
        MontageSections = [];
        _montageSectionIndex = 0;
    }

    private void ActivateMontageSection(int index)
    {
        _montageSectionIndex = index;
        var montageSection = MontageSections[index];
        Sequence = montageSection.Sequence;
        _trackRemap = montageSection.TrackRemap;
        AnimStartTime = montageSection.AnimStartTime;
        AnimEndTime = montageSection.AnimEndTime;
        PlayRate = montageSection.PlayRate;
        Loop = montageSection.Loop;
        _sequenceRetargetedByCue4Parse = UseCue4ParseRetargetTracks && _targetRefSkeleton is not null && !Sequence.IsAdditive;
        Time = 0f;
        IsPlaying = true;
        SampleCurrent();
    }

    private bool TryAdvanceMontageSection()
    {
        var nextSectionIndex = _montageSectionIndex + 1;
        if (nextSectionIndex >= MontageSections.Count)
            return false;

        ActivateMontageSection(nextSectionIndex);
        return true;
    }

    public static Func<string, UAnimSequence?>? PackageAnimSequenceLoader { get; set; }
    public static string? LastMontageDiag { get; private set; }

    private static List<AnimMontageSection> BuildMontageSections(
        UAnimMontage montage, USkeleton animationSkeleton, string[] meshBoneNames, FReferenceSkeleton? targetRefSkeleton, out USkeleton? resolvedSkeleton)
    {
        LastMontageDiag = null;
        resolvedSkeleton = null;
        var montageSections = new List<AnimMontageSection>();
        if (montage.CompositeSections is { Length: > 0 })
        {
            TraverseSectionTree(montageSections, montage, animationSkeleton, meshBoneNames, targetRefSkeleton, montage.CompositeSections[0], ref resolvedSkeleton);
        }
        else
        {
            LastMontageDiag = $"COMPOSITE_EMPTY({montage.Name})";
        }
        // Universal fallback: some cooked Fortnite versions (e.g. v43.12 BRCosmetics) leave CompositeSections[0].LinkedSequence
        // unresolved while SlotAnimTracks[0].AnimSegments[0].AnimReference still points to the real UAnimSequence!
        if (montageSections.Count == 0 && montage.SlotAnimTracks is { Length: > 0 })
        {
            foreach (var slot in montage.SlotAnimTracks)
            {
                if (slot?.AnimTrack?.AnimSegments is not { Length: > 0 } segs) continue;
                foreach (var seg in segs)
                {
                    if (seg is null || !seg.AnimReference.TryLoad<UAnimSequence>(out var seq) || seq is null) continue;
                    var effectiveSkel = seq.Skeleton.Load<USkeleton>() ?? animationSkeleton;
                    resolvedSkeleton ??= effectiveSkel;
                    var conv = effectiveSkel.ConvertAnims(seq).Sequences.FirstOrDefault();
                    if (conv is null) { LastMontageDiag = $"SLOT_CONVERT_EMPTY({montage.Name}->{seq.Name})"; continue; }
                    if (targetRefSkeleton is not null && !conv.IsAdditive)
                        conv.RetargetTracks(targetRefSkeleton);
                    var seqLen = AnimPlaybackRange.SequenceLength(conv);
                    var start = Math.Clamp(seg.AnimStartTime, 0f, seqLen);
                    var end = seg.AnimEndTime > 1e-6f ? Math.Clamp(seg.AnimEndTime, start, seqLen) : seqLen;
                    var rate = (Math.Abs(seq.RateScale) < 1e-6f ? 1f : seq.RateScale) * (Math.Abs(seg.AnimPlayRate) < 1e-6f ? 1f : seg.AnimPlayRate);
                    montageSections.Add(new AnimMontageSection
                    {
                        Name = slot.SlotName.Text,
                        Sequence = conv,
                        AnimStartTime = start,
                        AnimEndTime = end,
                        PlayRate = rate,
                        Loop = true,
                        TrackRemap = CreateTrackRemap(meshBoneNames, effectiveSkel, conv)
                    });
                    LastMontageDiag = $"SLOT_FALLBACK_OK({montage.Name}->{seq.Name})";
                    return montageSections;
                }
            }
            LastMontageDiag ??= $"SLOT_REF_NULL({montage.Name})";
        }
        return montageSections;
    }

    private static void TraverseSectionTree(
        List<AnimMontageSection> montageSections,
        UAnimMontage montage,
        USkeleton animationSkeleton,
        string[] meshBoneNames,
        FReferenceSkeleton? targetRefSkeleton,
        FCompositeSection currentSection,
        ref USkeleton? resolvedSkeleton)
    {
        var linkedSequence = currentSection.LinkedSequence.Load<UAnimSequence>();
        if (linkedSequence is null)
        {
            var resObj = currentSection.LinkedSequence.ResolvedObject;
            var resPath = resObj?.GetPathName();
            if (!string.IsNullOrEmpty(resPath) && PackageAnimSequenceLoader is not null)
                linkedSequence = PackageAnimSequenceLoader(resPath);
            // Universal cross-plugin fallback (e.g. v43.12 BRCosmetics *_Montage whose /Game/ import fails to resolve in IoPackage)
            if (linkedSequence is null && PackageAnimSequenceLoader is not null && montage.Owner?.Name is { Length: > 0 } ownerName)
            {
                var norm = ownerName.Replace('\\', '/');
                if (norm.EndsWith("_Montage", StringComparison.OrdinalIgnoreCase))
                    norm = norm[..^"_Montage".Length];
                if (norm.StartsWith("/BRCosmetics/", StringComparison.OrdinalIgnoreCase))
                    norm = "/Game/" + norm["/BRCosmetics/".Length..];
                else if (norm.StartsWith("FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/", StringComparison.OrdinalIgnoreCase))
                    norm = "FortniteGame/Content/" + norm["FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/".Length..];
                linkedSequence = PackageAnimSequenceLoader(norm);
                if (linkedSequence is not null)
                    LastMontageDiag = $"PLUGIN_FALLBACK_OK({montage.Name}->{linkedSequence.Name})";
            }
            if (linkedSequence is null)
            {
                var rawObj = currentSection.LinkedSequence.Load();
                LastMontageDiag = $"LINKED_NULL({montage.Name}, owner={montage.Owner?.Name ?? "null"}, sec={currentSection.SectionName.Text}, idx={currentSection.LinkedSequence?.Index}, res={resPath ?? "NULL"}, raw={rawObj?.GetType().Name ?? "NULL"})";
                return;
            }
        }

        // Always prefer the sequence's own cooked USkeleton when the montage's cross-plugin Skeleton import failed
        // (fixes pretzel bone-index mismatch on v43.12 BRCosmetics montages falling back to mesh skeleton!).
        var effectiveSkeleton = linkedSequence.Skeleton.Load<USkeleton>() ?? animationSkeleton;
        resolvedSkeleton ??= effectiveSkeleton;
        var convertedSequence = effectiveSkeleton.ConvertAnims(linkedSequence).Sequences.FirstOrDefault();
        if (convertedSequence is null)
        {
            LastMontageDiag = $"CONVERT_EMPTY({montage.Name}->{linkedSequence.Name}, skel={effectiveSkeleton.Name})";
            return;
        }

        if (targetRefSkeleton is not null && !convertedSequence.IsAdditive)
            convertedSequence.RetargetTracks(targetRefSkeleton);

        var (animStartTime, animEndTime, playRate) = ResolveSectionPlayback(montage, currentSection, convertedSequence);
        var isLoopingSection = currentSection.SectionName == currentSection.NextSectionName || currentSection.NextSectionName.IsNone;

        montageSections.Add(new AnimMontageSection
        {
            Name = currentSection.SectionName.Text,
            Sequence = convertedSequence,
            AnimStartTime = animStartTime,
            AnimEndTime = animEndTime,
            PlayRate = playRate,
            Loop = isLoopingSection,
            TrackRemap = CreateTrackRemap(meshBoneNames, effectiveSkeleton, convertedSequence)
        });

        if (isLoopingSection)
            return;

        var nextSection = montage.CompositeSections.FirstOrDefault(section => currentSection.NextSectionName == section.SectionName);
        if (nextSection is null)
            return;

        if (montageSections.Any(section => section.Name.Equals(nextSection.SectionName.Text, StringComparison.OrdinalIgnoreCase)))
            return;

        TraverseSectionTree(montageSections, montage, effectiveSkeleton, meshBoneNames, targetRefSkeleton, nextSection, ref resolvedSkeleton);
    }

    private static (float AnimStart, float AnimEnd, float PlayRate) ResolveSectionPlayback(
        UAnimMontage montage,
        FCompositeSection section,
        CAnimSequence convertedSequence)
    {
        var sourceSequence = convertedSequence.OriginalSequence;
        var sequenceLength = AnimPlaybackRange.SequenceLength(convertedSequence);
        var sequenceRate = Math.Abs(sourceSequence.RateScale) < 1e-6f ? 1f : sourceSequence.RateScale;

        FAnimSegment? animSegment = null;
        if (section.SlotIndex >= 0
            && section.SlotIndex < montage.SlotAnimTracks.Length
            && section.SegmentIndex >= 0
            && section.SegmentIndex < montage.SlotAnimTracks[section.SlotIndex].AnimTrack.AnimSegments.Length)
        {
            animSegment = montage.SlotAnimTracks[section.SlotIndex].AnimTrack.AnimSegments[section.SegmentIndex];
        }
        else
        {
            animSegment = montage.SlotAnimTracks
                .SelectMany(slot => slot.AnimTrack.AnimSegments)
                .FirstOrDefault(segment =>
                    Math.Abs(segment.StartPos - section.SegmentBeginTime) < 0.01f
                    && segment.AnimReference.TryLoad<UAnimSequence>(out var animReference)
                    && (ReferenceEquals(animReference, sourceSequence) || animReference.Name == sourceSequence.Name));
        }

        if (animSegment is null)
            return (0f, sequenceLength, sequenceRate);

        var animStartTime = Math.Clamp(animSegment.AnimStartTime, 0f, sequenceLength);
        var animEndTime = animSegment.AnimEndTime > 1e-6f ? animSegment.AnimEndTime : sequenceLength;
        animEndTime = Math.Clamp(animEndTime, animStartTime, sequenceLength);

        var segmentPlayRate = Math.Abs(animSegment.AnimPlayRate) < 1e-6f ? 1f : animSegment.AnimPlayRate;
        return (animStartTime, animEndTime, sequenceRate * segmentPlayRate);
    }

    private static int[] CreateTrackRemap(string[] meshBoneNames, USkeleton animationSkeleton, CAnimSequence sequence)
    {
        var trackRemap = new int[meshBoneNames.Length];
        Array.Fill(trackRemap, -1);

        var animationBoneInfo = animationSkeleton.ReferenceSkeleton.FinalRefBoneInfo;
        var boneNameToTrackIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var animationBoneIndex = 0; animationBoneIndex < animationBoneInfo.Length; animationBoneIndex++)
        {
            if (animationBoneIndex >= sequence.Tracks.Count) break;
            if (!sequence.Tracks[animationBoneIndex].HasKeys()) continue;
            boneNameToTrackIndex[animationBoneInfo[animationBoneIndex].Name.Text] = animationBoneIndex;
        }

        for (var meshBoneIndex = 0; meshBoneIndex < meshBoneNames.Length; meshBoneIndex++)
        {
            if (boneNameToTrackIndex.TryGetValue(meshBoneNames[meshBoneIndex], out var trackIndex))
                trackRemap[meshBoneIndex] = trackIndex;
        }

        return trackRemap;
    }

    private static int[] CreateIdentityTrackRemap(int boneCount, int trackCount)
    {
        var trackRemap = new int[boneCount];
        for (var boneIndex = 0; boneIndex < boneCount; boneIndex++)
            trackRemap[boneIndex] = boneIndex < trackCount ? boneIndex : -1;
        return trackRemap;
    }
}
