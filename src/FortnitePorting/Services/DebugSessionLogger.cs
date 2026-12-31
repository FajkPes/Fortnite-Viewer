using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FortnitePorting.Services;

/// <summary>
/// Thread-safe, non-blocking buffered diagnostic logger that writes structured timing,
/// CPU/RAM/GPU telemetry, drawcall bottleneck, and Inspect Probe entries to disk without
/// stalling the UI or render threads.
/// </summary>
public static class DebugSessionLogger
{
    private const string PrimaryDebugDir = @"X:\_BACKUP\_KÓDOVÁNÍ\FortniteViewer\debug logs";

    private static readonly ConcurrentQueue<string> Queue = new();
    private static readonly AutoResetEvent Signal = new(false);
    private static readonly object InitLock = new();
    private static Task? _writerTask;
    private static CancellationTokenSource? _cts;
    private static string? _logFilePath;
    private static bool _initialized;

    public static string? LogFilePath => _logFilePath;

    public static void EnsureInitialized()
    {
        if (_initialized) return;
        lock (InitLock)
        {
            if (_initialized) return;
            try
            {
                var targetDir = Directory.Exists(Path.GetDirectoryName(PrimaryDebugDir) ?? string.Empty)
                    ? PrimaryDebugDir
                    : Path.Combine(App.ApplicationDataFolder.FullName, "debug logs");
                Directory.CreateDirectory(targetDir);

                var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
                _logFilePath = Path.Combine(targetDir, $"debug-{stamp}.log");

                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _writerTask = Task.Factory.StartNew(() => WriterLoop(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                _initialized = true;

                Log("SESSION", $"Started Fajkpes 3D Viewer | OS={Environment.OSVersion} | CPUs={Environment.ProcessorCount} | Log={_logFilePath}");
            }
            catch
            {
                _initialized = true;
                _logFilePath = null;
            }
        }
    }

    public static void Log(string category, string message)
    {
        if (!_initialized) EnsureInitialized();
        if (_logFilePath is null) return;

        var ts = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        Queue.Enqueue($"[{ts}] [{category}] {message}");
        Signal.Set();
    }

    public static void LogSnapshot(string stage, long elapsedMs, string extra = "")
    {
        var snap = SystemStorageMonitor.CaptureSnapshot();
        var msg = string.Create(CultureInfo.InvariantCulture,
            $"{stage} | {elapsedMs} ms | WS={snap.WorkingSetMb} MB | Commit={snap.PrivateCommitMb} MB | SysRAM={snap.TotalSystemRamGb - snap.AvailableSystemRamGb:0.0}/{snap.TotalSystemRamGb:0.0} GB | CPU={snap.SystemCpuPercent:0.0}% (App {snap.ProcessCpuPercent:0.0}%) | GPU={snap.GpuPercent:0.0}%");
        if (!string.IsNullOrEmpty(extra))
            msg += $" | {extra}";
        Log("PERF", msg);
    }

    public static void Shutdown()
    {
        CancellationTokenSource? cts;
        Task? writer;
        lock (InitLock)
        {
            cts = _cts;
            writer = _writerTask;
            _cts = null;
            _writerTask = null;
        }
        if (cts is null) return;
        try
        {
            cts.Cancel();
            Signal.Set();
            writer?.Wait(1000);
        }
        catch { }
        finally
        {
            cts.Dispose();
        }
    }

    private static void WriterLoop(CancellationToken token)
    {
        var path = _logFilePath;
        if (string.IsNullOrEmpty(path)) return;

        var sb = new StringBuilder(4096);
        try
        {
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.SequentialScan);
            using var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            while (!token.IsCancellationRequested || !Queue.IsEmpty)
            {
                if (Queue.IsEmpty)
                {
                    Signal.WaitOne(500);
                    if (Queue.IsEmpty) continue;
                }

                sb.Clear();
                var drained = 0;
                while (drained < 256 && Queue.TryDequeue(out var line))
                {
                    sb.AppendLine(line);
                    drained++;
                }
                if (sb.Length > 0)
                {
                    writer.Write(sb);
                    writer.Flush();
                }
            }
        }
        catch
        {
            // Never crash the app from background diagnostic logging
        }
    }
}
