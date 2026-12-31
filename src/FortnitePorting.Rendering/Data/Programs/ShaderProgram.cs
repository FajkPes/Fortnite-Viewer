using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using CUE4Parse.Utils;
using FortnitePorting.Rendering.Exceptions;

namespace FortnitePorting.Rendering.Data.Programs;

public class ShaderProgram : Program
{
    private static readonly Dictionary<(string Vertex, string Fragment), ShaderProgram> _cache = [];
    private static string? _binaryCacheDir;
    private static string? _driverSignature;
    private static bool _binarySupportChecked;
    private static bool _binarySupported;
    private static string? _shaderSourceDirectory;

    /// <summary>Optional on-disk Shaders folder used for live Hot-Reload without rebuilding.</summary>
    public static string? ShaderSourceDirectory
    {
        get => _shaderSourceDirectory ??= AutoDetectShaderSourceDirectory();
        set => _shaderSourceDirectory = value;
    }

    private readonly string _vertexName;
    private readonly string _fragmentName;
    private readonly List<int> _shaderHandles = [];
    private readonly Dictionary<string, int> _uniformCache = [];
    private string? _binaryCachePath;

    public bool IsLinked { get; private set; }

    public static void SetBinaryCacheDirectory(string dir) => _binaryCacheDir = dir;

    private static string? AutoDetectShaderSourceDirectory()
    {
        try
        {
            var cur = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 8 && cur is not null; i++)
            {
                var c1 = Path.Combine(cur.FullName, "src", "FortnitePorting.Rendering", "Shaders");
                if (Directory.Exists(c1)) return c1;
                var c2 = Path.Combine(cur.FullName, "FortnitePorting", "src", "FortnitePorting.Rendering", "Shaders");
                if (Directory.Exists(c2)) return c2;
                cur = cur.Parent;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Live-reloads all linked GLSL shaders from disk (when available) or embedded resources.
    /// Compiles and links into a temporary program first so a syntax error never breaks the active scene.
    /// Must be called on the OpenGL render thread.
    /// </summary>
    public static string ReloadAllProgramsFromDisk(out int reloadedCount, out int failedCount)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        reloadedCount = 0;
        failedCount = 0;
        var errors = new List<string>();
        var srcDir = ShaderSourceDirectory;
        var useDisk = !string.IsNullOrWhiteSpace(srcDir) && Directory.Exists(srcDir);

        foreach (var prog in _cache.Values)
        {
            if (!prog.IsLinked) continue;
            var newProg = 0;
            var vs = 0;
            var fs = 0;
            try
            {
                var vertSrc = LoadExpandedSource(prog._vertexName, ShaderType.VertexShader, useDisk ? srcDir : null);
                var fragSrc = LoadExpandedSource(prog._fragmentName, ShaderType.FragmentShader, useDisk ? srcDir : null);
                vs = CompileSource(prog._vertexName, ShaderType.VertexShader, vertSrc);
                fs = CompileSource(prog._fragmentName, ShaderType.FragmentShader, fragSrc);

                newProg = GL.CreateProgram();
                GL.AttachShader(newProg, fs);
                GL.AttachShader(newProg, vs);
                GL.LinkProgram(newProg);
                GL.GetProgrami(newProg, ProgramProperty.LinkStatus, out var linked);
                if (linked == 0)
                {
                    GL.GetProgramInfoLog(newProg, out var linkLog);
                    throw new RenderingXException($"Link failed for {prog._vertexName}/{prog._fragmentName}: {linkLog}");
                }
                GL.DetachShader(newProg, fs);
                GL.DetachShader(newProg, vs);
                GL.DeleteShader(fs); fs = 0;
                GL.DeleteShader(vs); vs = 0;

                var oldHandle = prog._handle;
                prog._handle = newProg;
                prog._uniformCache.Clear();
                if (oldHandle != 0) GL.DeleteProgram(oldHandle);
                reloadedCount++;
            }
            catch (Exception ex)
            {
                failedCount++;
                errors.Add($"{prog._vertexName}/{prog._fragmentName}: {ex.Message}");
                if (fs != 0) GL.DeleteShader(fs);
                if (vs != 0) GL.DeleteShader(vs);
                if (newProg != 0) GL.DeleteProgram(newProg);
            }
        }

        sw.Stop();
        var srcLabel = useDisk ? "disk" : "embedded";
        var summary = $"Shaders reloaded from {srcLabel}: {reloadedCount} ok, {failedCount} failed ({sw.Elapsed.TotalMilliseconds:0.0} ms)";
        if (errors.Count > 0) summary += $" | {string.Join("; ", errors.Take(3))}";
        return summary;
    }

    public static void ClearCache()
    {
        foreach (var prog in _cache.Values)
        {
            if (prog._handle != 0)
            {
                try { GL.DeleteProgram(prog._handle); }
                catch { }
            }
        }
        _cache.Clear();
    }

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
        _vertexName = vertexName;
        _fragmentName = fragmentName;
    }

    private static bool EnsureBinaryCacheReady()
    {
        if (_binarySupportChecked) return _binarySupported;
        _binarySupportChecked = true;
        try
        {
            GL.GetInteger(GetPName.NumProgramBinaryFormats, out int fmtCount);
            if (fmtCount <= 0) return false;
            var renderer = GL.GetString(StringName.Renderer) ?? "";
            var version = GL.GetString(StringName.Version) ?? "";
            _driverSignature = $"{renderer}|{version}";
            _binaryCacheDir ??= Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FortnitePorting", "Cache", "shader_bins_v2");
            Directory.CreateDirectory(_binaryCacheDir);
            PruneBinaryCacheDirectory(_binaryCacheDir, maxBinFiles: 96);
            _binarySupported = true;
        }
        catch
        {
            _binarySupported = false;
        }
        return _binarySupported;
    }

    private static void PruneBinaryCacheDirectory(string dir, int maxBinFiles)
    {
        try
        {
            // Clean orphaned .tmp files left by interrupted writes
            foreach (var tmp in Directory.EnumerateFiles(dir, "*.tmp"))
            {
                try { File.Delete(tmp); } catch { }
            }
            var bins = new DirectoryInfo(dir).GetFiles("*.bin");
            if (bins.Length <= maxBinFiles) return;
            Array.Sort(bins, static (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (var i = maxBinFiles; i < bins.Length; i++)
            {
                try { bins[i].Delete(); } catch { }
            }
        }
        catch { }
    }

    private static string LoadExpandedSource(string name, ShaderType type, string? diskDir = null)
    {
        var ext = type switch
        {
            ShaderType.FragmentShader => "frag",
            ShaderType.VertexShader => "vert",
            _ => throw new RenderingXException($"Unsupported shader type: {type}")
        };
        string content;
        var diskPath = diskDir is not null ? Path.Combine(diskDir, $"{name}.{ext}") : null;
        if (diskPath is not null && File.Exists(diskPath))
        {
            content = File.ReadAllText(diskPath, Encoding.UTF8).TrimStart('\uFEFF');
        }
        else
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"FortnitePorting.Rendering.Shaders.{name}.{ext}");
            if (stream is null)
                throw new RenderingXException($"Missing embedded shader resource: {name}.{ext}");
            using var reader = new BinaryReader(stream);
            var streamBytes = reader.ReadBytes((int)stream.Length);
            content = Encoding.UTF8.GetString(streamBytes).TrimStart('\uFEFF');
        }
        var expanded = ResolveIncludes(content, new HashSet<string>(StringComparer.OrdinalIgnoreCase), diskDir);
        return expanded.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    public override void Generate()
    {
        if (IsLinked) return;
        base.Generate();
    }

    public override void Link()
    {
        if (IsLinked) return;

        var vertSrc = LoadExpandedSource(_vertexName, ShaderType.VertexShader);
        var fragSrc = LoadExpandedSource(_fragmentName, ShaderType.FragmentShader);

        if (EnsureBinaryCacheReady() && _binaryCacheDir is not null && _driverSignature is not null)
        {
            var keyBytes = Encoding.UTF8.GetBytes($"{_driverSignature}\n{_vertexName}\n{_fragmentName}\n{vertSrc}\n{fragSrc}");
            var hashHex = Convert.ToHexString(SHA256.HashData(keyBytes)).Substring(0, 16);
            _binaryCachePath = Path.Combine(_binaryCacheDir, $"{_vertexName}_{_fragmentName}_{hashHex}.bin");

            if (File.Exists(_binaryCachePath))
            {
                try
                {
                    var blob = File.ReadAllBytes(_binaryCachePath);
                    if (blob.Length > 4)
                    {
                        var format = (All)BitConverter.ToUInt32(blob, 0);
                        unsafe
                        {
                            fixed (byte* pBin = blob)
                                GL.ProgramBinary(_handle, format, pBin + 4, blob.Length - 4);
                        }
                        GL.GetProgrami(_handle, ProgramProperty.LinkStatus, out var linked);
                        if (linked != 0)
                        {
                            IsLinked = true;
                            return;
                        }
                    }
                }
                catch
                {
                    // Driver rejected cached binary; fall through to clean source compile.
                }
            }
        }

        _shaderHandles.Add(CompileSource(_fragmentName, ShaderType.FragmentShader, fragSrc));
        _shaderHandles.Add(CompileSource(_vertexName, ShaderType.VertexShader, vertSrc));
        _shaderHandles.ForEach(shaderHandle => GL.AttachShader(_handle, shaderHandle));

        if (_binarySupported)
            GL.ProgramParameteri(_handle, ProgramParameterPName.ProgramBinaryRetrievableHint, 1);

        base.Link();

        _shaderHandles.ForEach(shaderHandle =>
        {
            GL.DetachShader(_handle, shaderHandle);
            GL.DeleteShader(shaderHandle);
        });
        _shaderHandles.Clear();
        IsLinked = true;

        if (_binarySupported && _binaryCachePath is not null)
        {
            try
            {
                GL.GetProgrami(_handle, ProgramProperty.ProgramBinaryLength, out int binLen);
                if (binLen > 0 && binLen < 8 * 1024 * 1024)
                {
                    var binData = new byte[binLen];
                    int actualLen = 0;
                    All fmt = 0;
                    unsafe
                    {
                        fixed (byte* pBin = binData)
                            GL.GetProgramBinary(_handle, binLen, &actualLen, &fmt, pBin);
                    }
                    if (actualLen > 0)
                    {
                        var outBlob = new byte[4 + actualLen];
                        BitConverter.GetBytes((uint)fmt).CopyTo(outBlob, 0);
                        System.Buffer.BlockCopy(binData, 0, outBlob, 4, actualLen);
                        var tmp = _binaryCachePath + ".tmp";
                        File.WriteAllBytes(tmp, outBlob);
                        File.Move(tmp, _binaryCachePath, overwrite: true);
                    }
                }
            }
            catch
            {
                // Non-fatal: shader is already linked and usable.
            }
        }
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

    // Fast pre-cached location overloads (zero dictionary closure allocations in hot per-frame draw loops!)
    public int GetUniformLocation(string name)
    {
        if (_uniformCache.TryGetValue(name, out var loc))
            return loc;
        loc = GL.GetUniformLocation(_handle, name);
        _uniformCache[name] = loc;
        return loc;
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

    public static void SetUniform2Loc(int location, in Vector2 val)
    {
        if (location >= 0) GL.Uniform2f(location, val.X, val.Y);
    }

    public static void SetUniform4Loc(int location, in Vector4 val)
    {
        if (location >= 0) GL.Uniform4f(location, val.X, val.Y, val.Z, val.W);
    }


    private static string ResolveIncludes(string source, HashSet<string> visited, string? diskDir = null, int depth = 0)
    {
        if (depth > 8)
            throw new RenderingXException("Exceeded maximum GLSL #include depth (8).");

        var asm = Assembly.GetExecutingAssembly();
        var sb = new StringBuilder(source.Length);
        using var reader = new StringReader(source);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#include \"", StringComparison.Ordinal) && trimmed.EndsWith("\"", StringComparison.Ordinal) && trimmed.Length > 11)
            {
                var includeName = trimmed.Substring(10, trimmed.Length - 11).Trim();
                if (!visited.Add(includeName))
                    continue;
                string incText;
                var incDiskPath = diskDir is not null ? Path.Combine(diskDir, includeName) : null;
                if (incDiskPath is not null && File.Exists(incDiskPath))
                {
                    incText = File.ReadAllText(incDiskPath, Encoding.UTF8).TrimStart('\uFEFF');
                }
                else
                {
                    using var incStream = asm.GetManifestResourceStream($"FortnitePorting.Rendering.Shaders.{includeName}");
                    if (incStream is null)
                        throw new RenderingXException($"Missing GLSL #include resource '{includeName}'.");
                    using var sr = new StreamReader(incStream, Encoding.UTF8);
                    incText = sr.ReadToEnd().TrimStart('\uFEFF');
                }
                sb.AppendLine(ResolveIncludes(incText, visited, diskDir, depth + 1));
            }
            else
            {
                sb.AppendLine(line);
            }
        }
        return sb.ToString();
    }

    private static int CompileSource(string name, ShaderType type, string content)
    {
        // Guard against OpenTK GL.ShaderSource UTF-8 multi-byte length truncation!
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] > 127)
                throw new RenderingXException($"Non-ASCII character U+{(int)content[i]:X4} in shader '{name}' at index {i} (would truncate GL.ShaderSource).");
        }

        var shader = GL.CreateShader(type);
        GL.ShaderSource(shader, content);
        GL.CompileShader(shader);

        GL.GetShaderi(shader, ShaderParameterName.CompileStatus, out var compiled);
        if (compiled == 0)
        {
            GL.GetShaderInfoLog(shader, out var shaderInfo);
            GL.DeleteShader(shader);
            throw new RenderingXException($"Error Compiling {type} {name}: {shaderInfo}");
        }

        return shader;
    }
}