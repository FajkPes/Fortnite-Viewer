namespace FortnitePorting.Rendering.Data.Buffers;

public unsafe class SSBO<T>(uint _bindingPoint = 0) : HandleContainer
    where T : unmanaged
{
    public override void Generate()
    {
        _handle = GL.GenBuffer();
    }

    private int _capacity;

    public override void Delete()
    {
        if (_handle == 0) return;
        GL.DeleteBuffer(_handle);
        _handle = 0;
        _capacity = 0;
    }

    public void Fill(T[] data, BufferUsage usage = BufferUsage.DynamicDraw)
    {
        Bind();
        var bytes = data.Length * sizeof(T);
        if (_capacity == bytes)
        {
            GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, bytes, data);
        }
        else
        {
            GL.BufferData(BufferTarget.ShaderStorageBuffer, bytes, data, usage);
            _capacity = bytes;
        }
    }

    public void Bind()
    {
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _handle);
    }

    public void BindBufferBase()
    {
        GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, _bindingPoint, _handle);
    }
}