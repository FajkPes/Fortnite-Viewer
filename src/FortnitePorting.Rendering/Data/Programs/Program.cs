namespace FortnitePorting.Rendering.Data.Programs;


public class Program : HandleContainer
{
    public override void Generate()
    {
        _handle = GL.CreateProgram();
    }

    public override void Delete()
    {
        if (_handle == 0) return;
        GL.DeleteProgram(_handle);
        _handle = 0;
    }

    public virtual void Link()
    {
        GL.LinkProgram(_handle);
        GL.GetProgrami(_handle, ProgramProperty.LinkStatus, out var linked);
        if (linked == 0)
        {
            GL.GetProgramInfoLog(_handle, out var infoLog);
            throw new Exceptions.RenderingXException($"Error Linking Shader Program: {infoLog}");
        }
    }

    public void Use()
    {
        GL.UseProgram(_handle);
    }
}