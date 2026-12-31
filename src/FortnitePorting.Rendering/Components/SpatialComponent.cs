using FortnitePorting.Rendering.Core;

namespace FortnitePorting.Rendering.Components;

public class SpatialComponent : Component
{
    public SpatialComponent(string name = "Component", Transform? transform = null) : base(name)
    {
        Transform = transform ?? Transform.Identity;
    }
    
    public Transform Transform;
    public Matrix4? ExactMatrixOverride;

    private Vector3 _cachedPos;
    private Quaternion _cachedRot;
    private Vector3 _cachedScale;
    private Matrix4 _cachedLocal;
    private bool _hasCachedLocal;

    public Vector3 WorldPosition
    {
        get
        {
            if (Actor.Parent?.RootComponent is not { } parentRootComponent)
                return Transform.Position;
                
            return Vector3.TransformPosition(Transform.Position, parentRootComponent.WorldMatrix);
        }
    }
    
    public Matrix4 LocalMatrix
    {
        get
        {
            if (ExactMatrixOverride.HasValue)
                return ExactMatrixOverride.Value;

            var t = Transform;
            if (_hasCachedLocal && _cachedPos == t.Position && _cachedRot == t.Rotation && _cachedScale == t.Scale)
                return _cachedLocal;

            _cachedPos = t.Position;
            _cachedRot = t.Rotation;
            _cachedScale = t.Scale;
            var translation = Matrix4.CreateTranslation(t.Position);
            var rotation = Matrix4.CreateFromQuaternion(t.Rotation);
            var scale = Matrix4.CreateScale(t.Scale);
            _cachedLocal = scale * rotation * translation;
            _hasCachedLocal = true;
            return _cachedLocal;
        }
    }

    public Matrix4 WorldMatrix
    {
        get
        {
            if (GetParentRootComponent() is not { } parentTransform)
                return LocalMatrix;
            
            return LocalMatrix * parentTransform.WorldMatrix;
        }
    }
    
    private SpatialComponent? GetParentRootComponent()
    {
        var currentParent = Actor?.Parent;
        
        while (currentParent is not null)
        {
            if (currentParent.RootComponent is { } parentRootComponent)
                return parentRootComponent;
                
            currentParent = currentParent.Parent;
        }
        
        return null;
    }
}