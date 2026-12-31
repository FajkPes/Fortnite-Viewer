using System.Runtime.InteropServices;

namespace FortnitePorting.Rendering.Cache;

/// <summary>
/// Single unified GPU Mega-VAO + Mega-VBO + Mega-IBO for all static meshes in the scene.
/// Enables OpenGL 4.6 MultiDrawElementsIndirect (MDI) so 40,000+ static meshes render in
/// 1-2 draw calls with a single VAO bind instead of thousands of per-mesh VAO/VBO switches!
/// </summary>
public static unsafe class StaticMeshMegaBuffer
{
    public const int FloatsPerVertex = 9; // Pos(3), Norm(10_10_10_2), Tan(10_10_10_2), UV(2), Layer(1), ColorRGBA8(1) = 36 bytes
    public const int BytesPerVertex = FloatsPerVertex * sizeof(float);

    public static readonly float DefaultWhiteColorFloat = PackRgba8AsFloat(255, 255, 255, 255);

    public static float PackInt2101010RevAsFloat(float x, float y, float z, int w2 = 1)
    {
        var lenSq = x * x + y * y + z * z;
        if (lenSq > 1e-8f && MathF.Abs(lenSq - 1f) > 0.002f)
        {
            var invLen = 1f / MathF.Sqrt(lenSq);
            x *= invLen;
            y *= invLen;
            z *= invLen;
        }
        uint ix = (uint)(Math.Clamp((int)MathF.Round(x * 511f), -511, 511) & 0x3FF);
        uint iy = (uint)(Math.Clamp((int)MathF.Round(y * 511f), -511, 511) & 0x3FF);
        uint iz = (uint)(Math.Clamp((int)MathF.Round(z * 511f), -511, 511) & 0x3FF);
        uint iw = w2 < 0 ? 3u : 1u;
        return BitConverter.UInt32BitsToSingle(ix | (iy << 10) | (iz << 20) | (iw << 30));
    }

    public static float PackRgba8AsFloat(byte r, byte g, byte b, byte a)
    {
        uint packed = r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);
        return BitConverter.UInt32BitsToSingle(packed);
    }

    public static OpenTK.Mathematics.Vector3 UnpackInt2101010RevFromFloat(float packed)
    {
        uint bits = BitConverter.SingleToUInt32Bits(packed);
        int ix = ((int)(bits << 22)) >> 22;
        int iy = ((int)(bits << 12)) >> 22;
        int iz = ((int)(bits << 2)) >> 22;
        var v = new OpenTK.Mathematics.Vector3(ix / 511f, iy / 511f, iz / 511f);
        var lenSq = v.LengthSquared;
        return lenSq > 1e-8f ? v / MathF.Sqrt(lenSq) : OpenTK.Mathematics.Vector3.UnitY;
    }

    private static int _vao;
    private static int _vbo;
    private static int _ibo;

    private static long _vertexCapacity; // in vertices
    private static long _indexCapacity;  // in uint indices
    private static long _vertexCount;
    private static long _indexCount;
    private static bool _initialized;
    public static int GrowCount { get; private set; }
    public static long GrowMs { get; private set; }

    public static bool IsInitialized => _initialized && _vao != 0;
    public static int VaoHandle => _vao;
    public static long TotalVertices => _vertexCount;
    public static long TotalIndices => _indexCount;
    public static long VertexCapacity => _vertexCapacity;
    public static long IndexCapacity => _indexCapacity;

    public static void ResetStats()
    {
        GrowCount = 0;
        GrowMs = 0;
    }

    public static float[] ReadVertices(int baseVertex, int vertexCount)
    {
        if (!_initialized || _vbo == 0 || vertexCount <= 0) return [];
        var data = new float[vertexCount * FloatsPerVertex];
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        fixed (float* ptr = data)
            GL.GetBufferSubData(BufferTarget.ArrayBuffer, (nint)((long)baseVertex * BytesPerVertex), (nint)((long)vertexCount * BytesPerVertex), ptr);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        return data;
    }

    public static uint[] ReadIndices(int firstIndex, int indexCount)
    {
        if (!_initialized || _ibo == 0 || indexCount <= 0) return [];
        var data = new uint[indexCount];
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ibo);
        fixed (uint* ptr = data)
            GL.GetBufferSubData(BufferTarget.ElementArrayBuffer, (nint)((long)firstIndex * sizeof(uint)), (nint)((long)indexCount * sizeof(uint)), ptr);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);
        return data;
    }

    public static void EnsureInitialized()
    {
        if (_initialized) return;

        // Pre-size generously: 4M vertices (~192 MB) and 16M indices (~64 MB) -> eliminates mid-stream GPU copy stalls on full BR maps!
        _vertexCapacity = 4_194_304;
        _indexCapacity = 16_777_216;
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

    public static void ConfigureVaoAttributes()
    {
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, BytesPerVertex, 0);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(1, 4, VertexAttribPointerType.Int2101010Rev, true, BytesPerVertex, 12);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(2, 4, VertexAttribPointerType.Int2101010Rev, true, BytesPerVertex, 16);
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(3, 2, VertexAttribPointerType.Float, false, BytesPerVertex, 20);
        GL.EnableVertexAttribArray(3);
        GL.VertexAttribPointer(4, 1, VertexAttribPointerType.Float, false, BytesPerVertex, 28);
        GL.EnableVertexAttribArray(4);
        GL.VertexAttribPointer(5, 4, VertexAttribPointerType.UnsignedByte, true, BytesPerVertex, 32);
        GL.EnableVertexAttribArray(5);
    }

    private static void GrowVertexBuffer(long requiredVerts)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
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
        sw.Stop();
        GrowCount++;
        GrowMs += sw.ElapsedMilliseconds;
    }

    private static void GrowIndexBuffer(long requiredIndices)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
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
        sw.Stop();
        GrowCount++;
        GrowMs += sw.ElapsedMilliseconds;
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
