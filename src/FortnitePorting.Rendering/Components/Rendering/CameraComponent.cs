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
    public bool UseOrthographic;
    public float OrthoHalfHeight = 1200f;
    public Vector3? OrthoUpOverride;
    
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
        var up = (UseOrthographic && OrthoUpOverride.HasValue) ? OrthoUpOverride.Value : Up;
        return Matrix4.LookAt(WorldPosition, WorldPosition + Forward, up);
    }

    public float EffectiveNear => UseOrthographic
        ? 1.0f
        : Math.Clamp(Scene.CurrentRenderSettings.CameraNearClip, 0.01f, 5.0f);
    public float EffectiveFar => UseOrthographic
        ? 16000f
        : (Scene.CurrentRenderSettings.IsWorldScene
            ? Math.Clamp(Scene.CurrentRenderSettings.CameraFarClip, 500f, 100000f)
            : MathF.Max(FarPlane, Scene.CurrentRenderSettings.CameraFarClip));

    public Matrix4 ProjectionMatrix()
    {
        if (UseOrthographic)
        {
            var halfH = MathF.Max(OrthoHalfHeight, 50f);
            var halfW = halfH * MathF.Max(AspectRatio, 0.25f);
            return Matrix4.CreateOrthographic(halfW * 2f, halfH * 2f, EffectiveNear, EffectiveFar);
        }
        var activeFov = Math.Clamp(Scene.CurrentRenderSettings.CameraFov, 10f, 120f);
        return Matrix4.CreatePerspectiveFieldOfView(
            MathHelper.DegreesToRadians(activeFov),
            AspectRatio,
            EffectiveNear,
            EffectiveFar);
    }
    
    public void FrameBounds(Vector3 center, float radius)
    {
        UseOrthographic = false;
        OrthoUpOverride = null;
        radius = MathF.Max(radius, 0.5f);

        var activeFov = Math.Clamp(Scene.CurrentRenderSettings.CameraFov, 10f, 120f);
        var fovRadians = MathHelper.DegreesToRadians(activeFov);
        var distance = radius / MathF.Tan(fovRadians / 2f) * 1.35f;

        // Keep overview distance reasonable for huge maps so objects remain clearly visible
        var clampedDistance = MathF.Min(distance, 900f);

        // Keep user's configured near clip (default 0.08m with Depth32f -> zero doorway/character clipping!)
        NearPlane = Math.Clamp(Scene.CurrentRenderSettings.CameraNearClip, 0.01f, 5.0f);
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