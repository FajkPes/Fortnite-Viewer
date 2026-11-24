using System.Reflection;
using System.Text;
using CUE4Parse.Utils;
using FortnitePorting.Rendering.Exceptions;

namespace FortnitePorting.Rendering.Data.Programs;

public class ShaderProgram : Program
{
    private static readonly Dictionary<(string Vertex, string Fragment), ShaderProgram> _cache = [];

    private readonly List<int> _shaderHandles = [];
    
    private readonly Dictionary<string, int> _uniformCache = [];

    public bool IsLinked { get; private set; }

    public static ShaderProgram GetOrCreate(string shaderName) => GetOrCreate(shaderName, shaderName);

    public static ShaderProgram GetOrCreate(string vertexName, string fragmentName)
    {
        var key = (vertexName, fragmentName);
        if (_cache.TryGetValue(key, out var existing))
            return existing;

        var program = new ShaderProgram(vertexName, fragmentName);
        _cache[key] = program;
        return program;
    }
    
    public ShaderProgram(string shaderName) : this(shaderName, shaderName)
    {
    }

    public ShaderProgram(string vertexName, string fragmentName)
    {
        _shaderHandles.Add(CompileShader(fragmentName, ShaderType.FragmentShader));
        _shaderHandles.Add(CompileShader(vertexName, ShaderType.VertexShader));
    }

    public override void Generate()
    {
        if (IsLinked) return;
        base.Generate();
    }

    public override void Link()
    {
        if (IsLinked) return;

        _shaderHandles.ForEach(shaderHandle => GL.AttachShader(_handle, shaderHandle));
        
        base.Link();
        
        _shaderHandles.ForEach(shaderHandle =>
        {
            GL.DetachShader(_handle, shaderHandle);
            GL.DeleteShader(shaderHandle);
        });
        _shaderHandles.Clear();
        IsLinked = true;
    }
    
    public void SetMatrix4(string name, Matrix4 value, bool transpose = true)
    {
        GL.UniformMatrix4f(GetUniformLocation(name), 1, transpose, ref value);
    }

    public void SetUniform(string name, int value)
    {
        GL.Uniform1i(GetUniformLocation(name), value);
    }

    public void SetUniform(string name, float value)
    {
        GL.Uniform1f(GetUniformLocation(name), value);
    }

    public void SetUniform3(string name, Vector3 pos)
    {
        GL.Uniform3f(GetUniformLocation(name), pos.X, pos.Y, pos.Z);
    }

    public void SetUniform2(string name, Vector2 val)
    {
        GL.Uniform2f(GetUniformLocation(name), val.X, val.Y);
    }

    public void SetUniform4(string name, Vector4 val)
    {
        GL.Uniform4f(GetUniformLocation(name), val.X, val.Y, val.Z, val.W);
    }

    // Fast pre-cached location overloads (zero dictionary lookups in hot per-batch draw loops!)
    public int GetUniformLocation(string name)
    {
        return _uniformCache.GetOrAdd(name, () => GL.GetUniformLocation(_handle, name));
    }

    public static void SetUniformLoc(int location, int value)
    {
        if (location >= 0) GL.Uniform1i(location, value);
    }

    public static void SetUniformLoc(int location, float value)
    {
        if (location >= 0) GL.Uniform1f(location, value);
    }

    public static void SetUniform3Loc(int location, in Vector3 val)
    {
        if (location >= 0) GL.Uniform3f(location, val.X, val.Y, val.Z);
    }


    private int CompileShader(string name, ShaderType type)
    {
        var ext = type switch
        {
            ShaderType.FragmentShader => "frag",
            ShaderType.VertexShader => "vert"
        };
        
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"FortnitePorting.Rendering.Shaders.{name}.{ext}")!;
        var streamBytes = new BinaryReader(stream).ReadBytes((int)stream.Length);
        var content = Encoding.UTF8.GetString(streamBytes);

        var shader = GL.CreateShader(type);
        GL.ShaderSource(shader, content);
        GL.CompileShader(shader);

        GL.GetShaderInfoLog(shader, out var shaderInfo);
        if (!string.IsNullOrWhiteSpace(shaderInfo))
        {
            throw new RenderingXException($"Error Compiling {type} {name}: {shaderInfo}");
        }

        return shader;
    }
}