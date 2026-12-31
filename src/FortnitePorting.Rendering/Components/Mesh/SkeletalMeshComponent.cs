using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using FortnitePorting.Rendering.Renderers;

namespace FortnitePorting.Rendering.Components.Mesh;

public class SkeletalMeshComponent : MeshComponent
{
    public new SkeletalMeshRenderer Renderer => (SkeletalMeshRenderer) base.Renderer;

    public USkeletalMesh? Mesh { get; }

    public SkeletalMeshComponent(
        USkeletalMesh mesh,
        UAnimationAsset? animation = null,
        Dictionary<int, UMaterialInterface>? overrideMaterials = null,
        Dictionary<string, UMaterialInterface>? swapMaterials = null,
        IReadOnlyDictionary<string, float>? activeMorphTargets = null)
        : base(new SkeletalMeshRenderer(mesh, animation, 0, overrideMaterials, swapMaterials, activeMorphTargets))
    {
        Mesh = mesh;
    }

    public SkeletalMeshComponent(SkeletalMeshSnapshot snapshot, FortnitePorting.Rendering.Materials.Material[] materials)
        : base(new SkeletalMeshRenderer(snapshot, materials))
    {
        Mesh = null;
    }

    public void Play(UAnimationAsset animation, bool loop = true, float speed = 1f)
    {
        if (Mesh is null) return;
        Renderer.Play(animation, Mesh, loop, speed);
    }

    public void PlayBaked(FortnitePorting.Rendering.Animation.Pose.BakedAnimClip clip, bool loop = true, float speed = 1f)
    {
        Renderer.PlayBaked(clip, loop, speed);
    }

    public void Stop() => Renderer.Stop();

    public void Pause() => Renderer.Pause();

    public void Resume() => Renderer.Resume();

    public void Seek(float timeSeconds) => Renderer.Seek(timeSeconds);

    public void JumpToSection(int index) => Renderer.JumpToSection(index);

    public void JumpToSection(string name) => Renderer.JumpToSection(name);
}
