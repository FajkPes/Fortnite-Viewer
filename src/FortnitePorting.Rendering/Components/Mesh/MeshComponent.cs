using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Rendering.Components.Rendering;

namespace FortnitePorting.Rendering.Components.Mesh;

public class MeshComponent : SpatialComponent
{
    public readonly MeshRenderer Renderer;
    public int HlodCellId = -1;
    public byte HlodLevel;
    public int HlodGridX;
    public int HlodGridZ;
    public float HlodGridSizeMeters;
    public byte HlodGridLayer;
    public bool HasExplicitHlodGrid;
    public bool IsImpostorOnly;
    public bool NeverDistanceCull;

    public MeshComponent(MeshRenderer renderer)
    {
        Renderer = renderer;
        
        Renderer.Component = this;
        Renderer.Initialize();
    }
}