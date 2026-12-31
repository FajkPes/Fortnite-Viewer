namespace FortnitePorting.Rendering.Data.Buffers;

public unsafe class Buffer<T>(BufferTarget _bufferTarget) : HandleContainer
    where T : unmanaged
{
    public override void Generate()
    {
        _handle = GL.GenBuffer();
    }

    public override void Delete()
    {
        if (_handle == 0) return;
        GL.DeleteBuffer(_handle);
        _handle = 0;
    }

    public void Fill(T[] data, BufferUsage usage = BufferUsage.StaticDraw)
    {
        Bind();
        
        GL.BufferData(_bufferTarget, data.Length * sizeof(T), data, usage);
    }

    public void Bind()
    {
        GL.BindBuffer(_bufferTarget, _handle);
    }

}