using System.Runtime.InteropServices;

namespace FortnitePorting.Rendering.Cache;

/// <summary>
/// Single unified GPU Mega-VAO + Mega-VBO + Mega-IBO for all static meshes in the scene.
/// Enables OpenGL 4.6 MultiDrawElementsIndirect (MDI) so 40,000+ static meshes render in
/// 1-2 draw calls with a single VAO bind instead of thousands of per-mesh VAO/VBO switches!
/// </summary>
public static unsafe class StaticMeshMegaBuffer
{
    public const int FloatsPerVertex = 12; // Pos(3), Norm(3), Tan(3), UV(2), Layer(1) = 48 bytes
    public const int BytesPerVertex = FloatsPerVertex * sizeof(float);

    private static int _vao;
    private static int _vbo;
    private static int _ibo;

    private static long _vertexCapacity; // in vertices
    private static long _indexCapacity;  // in uint indices
    private static long _vertexCount;
    private static long _indexCount;
    private static bool _initialized;

    public static bool IsInitialized => _initialized && _vao != 0;
    public static int VaoHandle => _vao;
    public static long TotalVertices => _vertexCount;
    public static long TotalIndices => _indexCount;

    public static void EnsureInitialized()
    {
        if (_initialized) return;

        // Initial capacities: 1M vertices (~48 MB) and 4M indices (~16 MB); auto-grows cleanly on GPU!
        _vertexCapacity = 1_048_576;
        _indexCapacity = 4_194_304;
        _vertexCount = 0;
        _indexCount = 0;

        _vao = GL.GenVertexArray();
        GL.BindVertexArray(_vao);

        _vbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, (nint)(_vertexCapacity * BytesPerVertex), IntPtr.Zero, BufferUsage.StaticDraw);

        _ibo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ibo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, (nint)(_indexCapacity * sizeof(uint)), IntPtr.Zero, BufferUsage.StaticDraw);

        ConfigureVaoAttributes();

        GL.BindVertexArray(0);
        _initialized = true;
    }

    private static void ConfigureVaoAttributes()
    {
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, BytesPerVertex, 0);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, BytesPerVertex, 3 * sizeof(float));
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, BytesPerVertex, 6 * sizeof(float));
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(3, 2, VertexAttribPointerType.Float, false, BytesPerVertex, 9 * sizeof(float));
        GL.EnableVertexAttribArray(3);
        GL.VertexAttribPointer(4, 1, VertexAttribPointerType.Float, false, BytesPerVertex, 11 * sizeof(float));
        GL.EnableVertexAttribArray(4);
    }

    private static void GrowVertexBuffer(long requiredVerts)
    {
        var newCap = _vertexCapacity;
        while (newCap < requiredVerts)
            newCap *= 2;

        var newVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, newVbo);
        GL.BufferData(BufferTarget.CopyWriteBuffer, (nint)(newCap * BytesPerVertex), IntPtr.Zero, BufferUsage.StaticDraw);

        if (_vertexCount > 0)
        {
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _vbo);
            GL.CopyBufferSubData(CopyBufferSubDataTarget.CopyReadBuffer, CopyBufferSubDataTarget.CopyWriteBuffer, 0, 0, (nint)(_vertexCount * BytesPerVertex));
            GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
        }
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);

        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, newVbo);
        ConfigureVaoAttributes();
        GL.BindVertexArray(0);

        GL.DeleteBuffer(_vbo);
        _vbo = newVbo;
        _vertexCapacity = newCap;
    }

    private static void GrowIndexBuffer(long requiredIndices)
    {
        var newCap = _indexCapacity;
        while (newCap < requiredIndices)
            newCap *= 2;

        var newIbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, newIbo);
        GL.BufferData(BufferTarget.CopyWriteBuffer, (nint)(newCap * sizeof(uint)), IntPtr.Zero, BufferUsage.StaticDraw);

        if (_indexCount > 0)
        {
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _ibo);
            GL.CopyBufferSubData(CopyBufferSubDataTarget.CopyReadBuffer, CopyBufferSubDataTarget.CopyWriteBuffer, 0, 0, (nint)(_indexCount * sizeof(uint)));
            GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
        }
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);

        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, newIbo);
        GL.BindVertexArray(0);

        GL.DeleteBuffer(_ibo);
        _ibo = newIbo;
        _indexCapacity = newCap;
    }

    public static bool Append(float[] vertices, uint[] indices, out int baseVertex, out int firstIndex)
    {
        baseVertex = -1;
        firstIndex = -1;
        if (vertices.Length == 0 || indices.Length == 0)
            return false;

        var vertCount = vertices.Length / FloatsPerVertex;
        var idxCount = indices.Length;
        if (vertCount <= 0 || idxCount <= 0)
            return false;

        // Guard against int32 overflow (would require >2B vertices / >80GB VRAM)
        if (_vertexCount + vertCount > int.MaxValue - 1024 || _indexCount + idxCount > int.MaxValue - 1024)
            return false;

        EnsureInitialized();

        if (_vertexCount + vertCount > _vertexCapacity)
            GrowVertexBuffer(_vertexCount + vertCount);
        if (_indexCount + idxCount > _indexCapacity)
            GrowIndexBuffer(_indexCount + idxCount);

        baseVertex = (int)_vertexCount;
        firstIndex = (int)_indexCount;

        // Upload via CopyWriteBuffer (NEVER ElementArrayBuffer!) so we NEVER clobber any currently bound VAO's IBO!
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, _vbo);
        fixed (float* pVerts = vertices)
        {
            GL.BufferSubData(BufferTarget.CopyWriteBuffer, (nint)(_vertexCount * BytesPerVertex), (nint)(vertCount * BytesPerVertex), (IntPtr)pVerts);
        }

        GL.BindBuffer(BufferTarget.CopyWriteBuffer, _ibo);
        fixed (uint* pIdx = indices)
        {
            GL.BufferSubData(BufferTarget.CopyWriteBuffer, (nint)(_indexCount * sizeof(uint)), (nint)(idxCount * sizeof(uint)), (IntPtr)pIdx);
        }
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);

        _vertexCount += vertCount;
        _indexCount += idxCount;
        return true;
    }

    public static void BindVao()
    {
        if (_vao != 0)
            GL.BindVertexArray(_vao);
    }

    public static void Clear()
    {
        if (!_initialized) return;

        GL.BindVertexArray(0);
        if (_vbo != 0) { GL.DeleteBuffer(_vbo); _vbo = 0; }
        if (_ibo != 0) { GL.DeleteBuffer(_ibo); _ibo = 0; }
        if (_vao != 0) { GL.DeleteVertexArray(_vao); _vao = 0; }
        _vertexCapacity = 0;
        _indexCapacity = 0;
        _vertexCount = 0;
        _indexCount = 0;
        _initialized = false;
    }
}
