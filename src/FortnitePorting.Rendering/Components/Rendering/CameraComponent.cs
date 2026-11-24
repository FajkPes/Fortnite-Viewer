using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Extensions;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FortnitePorting.Rendering.Components.Rendering;

public class CameraComponent : SpatialComponent
{
    public Vector3 Forward = Vector3.UnitX;
    public Vector3 Up = Vector3.UnitY;
    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Up));

    public float YawDegrees => MathHelper.RadiansToDegrees(MathF.Atan2(Forward.Z, Forward.X));
    public float PitchDegrees => MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(Forward.Y, -1f, 1f)));
    public float RollDegrees => 0f;
    
    public float FieldOfView = 70.0f;
    public float AspectRatio = 16.0f / 9.0f;
    public float NearPlane = 0.1f;
    public float FarPlane = 150000.0f;
    
    public float Speed = 5f;
    public float Sensitivity = 0.5f;
    
    public void UpdateDirection(float deltaX, float deltaY)
    {
        deltaX *= Sensitivity * 0.01f;
        deltaY *= Sensitivity * 0.01f;

        var right = Vector3.Normalize(Vector3.Cross(Forward, Up));
        
        var yawRotation = Matrix4.CreateRotationY(-deltaX);
        var pitchRotation = Matrix4.CreateFromAxisAngle(right, -deltaY);
        
        var newDirection = Vector3.TransformNormal(Forward, pitchRotation * yawRotation);
        
        var upDot = Vector3.Dot(newDirection, Up);
        if (Math.Abs(upDot) < 0.99f)
        {
            Forward = Vector3.Normalize(newDirection);
        }
    }
    
    public void Move(Vector3 direction, float deltaTime)
    {
        Transform.Position += direction * Speed * deltaTime;
    }
    
    public void UpdateMovement(bool w, bool s, bool a, bool d, bool e, bool q, bool shift, bool ctrl, float deltaTime)
    {
        var mult = shift ? 3.5f : ctrl ? 0.25f : 1f;
        var step = deltaTime * mult;
        if (w) Move(Forward, step);
        if (s) Move(-Forward, step);
        if (a) Move(-Right, step);
        if (d) Move(Right, step);
        if (e) Move(Up, step);
        if (q) Move(-Up, step);
    }

    public void UpdateMovement(KeyboardState keyboard, float deltaTime)
    {
        UpdateMovement(
            keyboard.IsKeyDown(Keys.W),
            keyboard.IsKeyDown(Keys.S),
            keyboard.IsKeyDown(Keys.A),
            keyboard.IsKeyDown(Keys.D),
            keyboard.IsKeyDown(Keys.E),
            keyboard.IsKeyDown(Keys.Q),
            keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift),
            keyboard.IsKeyDown(Keys.LeftControl) || keyboard.IsKeyDown(Keys.RightControl),
            deltaTime);
    }
    
    public void LookAt(Vector3 targetPosition)
    {
        Forward = Vector3.Normalize(targetPosition - WorldPosition);
    }

    public Matrix4 ViewMatrix()
    {
        return Matrix4.LookAt(WorldPosition, WorldPosition + Forward, Up);
    }

    public float EffectiveNear => Scene.CurrentRenderSettings.IsWorldScene ? MathF.Max(NearPlane, 0.8f) : NearPlane;
    public float EffectiveFar => Scene.CurrentRenderSettings.IsWorldScene ? 12000f : FarPlane;

    public Matrix4 ProjectionMatrix()
    {
        return Matrix4.CreatePerspectiveFieldOfView(
            MathHelper.DegreesToRadians(FieldOfView),
            AspectRatio,
            EffectiveNear,
            EffectiveFar);
    }
    
    public void FrameBounds(Vector3 center, float radius)
    {
        radius = MathF.Max(radius, 0.5f);

        var fovRadians = MathHelper.DegreesToRadians(FieldOfView);
        var distance = radius / MathF.Tan(fovRadians / 2f) * 1.35f;

        // Keep overview distance reasonable for huge maps so objects remain clearly visible
        var clampedDistance = MathF.Min(distance, 900f);

        // Adapt clip planes to scene scale so neither close-ups nor 100km maps clip or Z-fight
        NearPlane = Math.Clamp(clampedDistance * 0.0015f, 0.05f, 2.0f);
        FarPlane = MathF.Max(150000f, distance * 25f);

        var direction = Vector3.Normalize(new Vector3(-0.85f, -0.5f, -0.85f));
        Transform.Position = center - direction * clampedDistance;
        LookAt(center);
    }

    public void FrameBounds(FBox bounds)
    {
        var center = bounds.GetCenter().ToVector3();
        var extent = bounds.GetExtent().ToVector3();
    
        var radius = MathF.Max(extent.Length, 0.5f);
    
        var fovRadians = MathHelper.DegreesToRadians(FieldOfView);
        var distance = radius / MathF.Tan(fovRadians / 2f);
    
        distance *= 1.35f;
    
        var direction = new Vector3(-0.85f, -0.35f, -0.85f);
        direction = Vector3.Normalize(direction);
    
        Transform.Position = center - direction * distance;
    
        LookAt(center);
    }
}