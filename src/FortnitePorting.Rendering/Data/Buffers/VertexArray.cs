namespace FortnitePorting.Rendering.Data.Buffers;

public class VertexArray<T> : HandleContainer where T : unmanaged
{
    public override void Generate()
    {
        _handle = GL.GenVertexArray();
    }

    public override void Delete()
    {
        if (_handle == 0) return;
        GL.DeleteVertexArray(_handle);
        _handle = 0;
    }
    
    public unsafe void VertexAttribPointer(uint index, int count, VertexAttribPointerType type, int stride, int offset)
    {
        GL.VertexAttribPointer(index, count, type, false, stride * sizeof(T), offset * sizeof(T));
        GL.EnableVertexAttribArray(index);
    }

    public void Bind()
    {
        GL.BindVertexArray(_handle);
    }
}