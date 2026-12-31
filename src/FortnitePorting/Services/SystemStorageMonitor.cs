using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace FortnitePorting.Services;

public readonly record struct MemoryAndDiskSnapshot(
    long WorkingSetMb,
    long PrivateCommitMb,
    long PagedOutEstimateMb,
    double ProcessDiskWriteMb,
    double ProcessDiskReadMb,
    double TotalSystemRamGb,
    double AvailableSystemRamGb,
    double SystemCommitUsedGb,
    double SystemCommitLimitGb,
    bool IsHighRamPressure,
    double SystemCpuPercent = 0.0,
    double ProcessCpuPercent = 0.0,
    double GpuPercent = -1.0);

public sealed record CacheFolderInfo(
    string Label,
    string Description,
    string FullPath,
    long SizeBytes,
    int FileCount,
    bool Exists)
{
    public string SizeText => SystemStorageMonitor.FormatBytes(SizeBytes);
    public string DetailText => Exists
        ? $"{SizeText} ({FileCount:N0} files)"
        : "Not created yet (0 B)";
}

public sealed record StorageScanResult(
    string RootFolder,
    long TotalBytes,
    long ChunkCacheBytes,
    IReadOnlyList<CacheFolderInfo> Folders);

public static class SystemStorageMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32GetProcessMemoryInfo(IntPtr hProcess, out ProcessMemoryCountersEx ppsmemCounters, uint cb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IoCounters lpIoCounters);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out ulong lpIdleTime, out ulong lpKernelTime, out ulong lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr hProcess, out ulong lpCreationTime, out ulong lpExitTime, out ulong lpKernelTime, out ulong lpUserTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItem
    {
        public IntPtr SzName;
        public uint CStatus;
        private uint _pad;
        public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, IntPtr itemBuffer);

    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;

    private static readonly object _telemetryLock = new();
    private static bool _hasPrevCpu;
    private static ulong _prevSysIdle;
    private static ulong _prevSysKernel;
    private static ulong _prevSysUser;
    private static ulong _prevProcKernel;
    private static ulong _prevProcUser;
    private static double _lastSysCpuPct;
    private static double _lastProcCpuPct;

    private static bool _gpuPdhInitAttempted;
    private static IntPtr _gpuPdhQuery;
    private static IntPtr _gpuPdhCounter;
    private static bool _gpuPdhPrimed;
    private static double _lastGpuPct = -1.0;

    private static (double SysCpu, double ProcCpu, double GpuPct) SampleCpuAndGpu()
    {
        if (!OperatingSystem.IsWindows())
            return (0.0, 0.0, -1.0);

        lock (_telemetryLock)
        {
            // 1. Zero-alloc exact Win32 CPU% (System + Process)
            try
            {
                if (GetSystemTimes(out var sysIdle, out var sysKernel, out var sysUser)
                    && GetProcessTimes(GetCurrentProcess(), out _, out _, out var procKernel, out var procUser))
                {
                    if (_hasPrevCpu)
                    {
                        var dIdle = sysIdle - _prevSysIdle;
                        var dKernel = sysKernel - _prevSysKernel;
                        var dUser = sysUser - _prevSysUser;
                        var dSysTotal = dKernel + dUser;
                        if (dSysTotal > 0)
                        {
                            var busy = dSysTotal > dIdle ? (dSysTotal - dIdle) : 0UL;
                            _lastSysCpuPct = Math.Clamp(busy * 100.0 / dSysTotal, 0.0, 100.0);

                            var dProc = (procKernel - _prevProcKernel) + (procUser - _prevProcUser);
                            _lastProcCpuPct = Math.Clamp(dProc * 100.0 / dSysTotal, 0.0, 100.0);
                        }
                    }
                    _prevSysIdle = sysIdle;
                    _prevSysKernel = sysKernel;
                    _prevSysUser = sysUser;
                    _prevProcKernel = procKernel;
                    _prevProcUser = procUser;
                    _hasPrevCpu = true;
                }
            }
            catch { }

            // 2. Real WDDM 3D GPU Utilization % via Windows PDH (matches Task Manager GPU 3D % across NVIDIA/AMD/Intel!)
            try
            {
                if (!_gpuPdhInitAttempted)
                {
                    _gpuPdhInitAttempted = true;
                    if (PdhOpenQueryW(null, IntPtr.Zero, out var q) == 0
                        && PdhAddEnglishCounterW(q, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out var c) == 0)
                    {
                        _gpuPdhQuery = q;
                        _gpuPdhCounter = c;
                        PdhCollectQueryData(_gpuPdhQuery);
                    }
                }
                else if (_gpuPdhQuery != IntPtr.Zero && _gpuPdhCounter != IntPtr.Zero)
                {
                    if (PdhCollectQueryData(_gpuPdhQuery) == 0)
                    {
                        if (!_gpuPdhPrimed)
                        {
                            _gpuPdhPrimed = true;
                        }
                        else
                        {
                            uint bufSize = 0;
                            uint itemCount = 0;
                            var st = PdhGetFormattedCounterArrayW(_gpuPdhCounter, PdhFmtDouble, ref bufSize, ref itemCount, IntPtr.Zero);
                            if (st == PdhMoreData && bufSize > 0 && itemCount > 0 && bufSize < 2 * 1024 * 1024)
                            {
                                var ptr = Marshal.AllocHGlobal((int)bufSize);
                                try
                                {
                                    if (PdhGetFormattedCounterArrayW(_gpuPdhCounter, PdhFmtDouble, ref bufSize, ref itemCount, ptr) == 0)
                                    {
                                        var itemSize = Marshal.SizeOf<PdhFmtCounterValueItem>();
                                        double sum = 0.0;
                                        for (var i = 0; i < itemCount; i++)
                                        {
                                            var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(ptr + i * itemSize);
                                            if (item.CStatus == 0 && item.DoubleValue > 0.0 && item.DoubleValue <= 100.0)
                                                sum += item.DoubleValue;
                                        }
                                        _lastGpuPct = Math.Clamp(sum, 0.0, 100.0);
                                    }
                                }
                                finally
                                {
                                    Marshal.FreeHGlobal(ptr);
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            return (_lastSysCpuPct, _lastProcCpuPct, _lastGpuPct);
        }
    }

    public static long TotalSystemRamBytes { get; } = DetectTotalSystemRamBytes();
    public static bool IsConstrainedRamMachine => TotalSystemRamBytes > 0 && TotalSystemRamBytes <= 18L * 1024 * 1024 * 1024;

    private static long DetectTotalSystemRamBytes()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
                    return (long)status.ullTotalPhys;
            }
            catch { }
        }
        return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    }

    public static MemoryAndDiskSnapshot CaptureSnapshot()
    {
        long workingSetMb = 0;
        long privateCommitMb = 0;
        double writeMb = 0;
        double readMb = 0;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var hProc = GetCurrentProcess();
                var pmc = new ProcessMemoryCountersEx { cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>() };
                if (K32GetProcessMemoryInfo(hProc, out pmc, pmc.cb))
                {
                    workingSetMb = (long)((ulong)pmc.WorkingSetSize / (1024UL * 1024UL));
                    privateCommitMb = (long)((ulong)pmc.PrivateUsage / (1024UL * 1024UL));
                }
                if (GetProcessIoCounters(hProc, out var io))
                {
                    writeMb = io.WriteTransferCount / (1024.0 * 1024.0);
                    readMb = io.ReadTransferCount / (1024.0 * 1024.0);
                }
            }
            else
            {
                using var proc = Process.GetCurrentProcess();
                workingSetMb = proc.WorkingSet64 / (1024 * 1024);
                privateCommitMb = proc.PrivateMemorySize64 / (1024 * 1024);
            }
        }
        catch { }

        double totalRamGb = TotalSystemRamBytes / (1024.0 * 1024.0 * 1024.0);
        double availRamGb = 0;
        double commitUsedGb = 0;
        double commitLimitGb = 0;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref status))
                {
                    totalRamGb = status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                    availRamGb = status.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
                    commitLimitGb = status.ullTotalPageFile / (1024.0 * 1024.0 * 1024.0);
                    commitUsedGb = (status.ullTotalPageFile - status.ullAvailPageFile) / (1024.0 * 1024.0 * 1024.0);
                }
            }
            catch { }
        }

        var pagedOutEstimateMb = Math.Max(0, privateCommitMb - workingSetMb);
        var isHighPressure = (totalRamGb > 0 && availRamGb > 0 && (availRamGb < 1.8 || availRamGb / totalRamGb < 0.12))
                             || pagedOutEstimateMb > 1536;

        var (sysCpuPct, procCpuPct, gpuPct) = SampleCpuAndGpu();

        return new MemoryAndDiskSnapshot(
            workingSetMb,
            privateCommitMb,
            pagedOutEstimateMb,
            writeMb,
            readMb,
            totalRamGb,
            availRamGb,
            commitUsedGb,
            commitLimitGb,
            isHighPressure,
            sysCpuPct,
            procCpuPct,
            gpuPct);
    }

    public static Task<StorageScanResult> ScanStorageAsync(string activeAppDataRoot)
    {
        return Task.Run(() => ScanStorageSync(activeAppDataRoot));
    }

    public static StorageScanResult ScanStorageSync(string activeAppDataRoot)
    {
        var folders = new List<CacheFolderInfo>(8);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFolder(string label, string description, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full;
            try { full = Path.GetFullPath(path); }
            catch { return; }
            if (!seenPaths.Add(full)) return;

            if (!Directory.Exists(full))
            {
                folders.Add(new CacheFolderInfo(label, description, full, 0, 0, false));
                return;
            }

            long bytes = 0;
            int count = 0;
            try
            {
                var opts = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = true,
                    ReturnSpecialDirectories = false
                };
                foreach (var file in new DirectoryInfo(full).EnumerateFiles("*", opts))
                {
                    try
                    {
                        bytes += file.Length;
                        count++;
                    }
                    catch { }
                }
            }
            catch { }

            folders.Add(new CacheFolderInfo(label, description, full, bytes, count, true));
        }

        AddFolder("Chunk Cache (.cache)", "On-Demand / Texture Streaming chunks", Path.Combine(activeAppDataRoot, ".cache"));
        AddFolder("Data & Mappings (.data)", "Mappings (.usmap), settings & tools", Path.Combine(activeAppDataRoot, ".data"));
        AddFolder("Exported Assets", "Exported models & textures", Path.Combine(activeAppDataRoot, "Assets"));
        AddFolder("Exported Maps", "Exported minimap / heightmap images", Path.Combine(activeAppDataRoot, "Maps"));
        AddFolder("Logs", "Application log files", Path.Combine(activeAppDataRoot, "Logs"));

        // Also retroactively scan default LocalAppData\FortnitePorting if user configured a custom AppDataPath!
        var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortnitePorting");
        if (!string.Equals(Path.GetFullPath(activeAppDataRoot), Path.GetFullPath(defaultRoot), StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(defaultRoot))
        {
            AddFolder("Default .cache (Legacy)", "Previous default LocalAppData cache", Path.Combine(defaultRoot, ".cache"));
            AddFolder("Default AppData (Legacy)", "Previous default LocalAppData folder", defaultRoot);
        }

        long totalBytes = 0;
        long chunkCacheBytes = 0;
        foreach (var f in folders)
        {
            totalBytes += f.SizeBytes;
            if (f.Label.Contains(".cache", StringComparison.OrdinalIgnoreCase))
                chunkCacheBytes += f.SizeBytes;
        }

        return new StorageScanResult(activeAppDataRoot, totalBytes, chunkCacheBytes, folders);
    }

    public static Task<(int DeletedFiles, long FreedBytes)> ClearChunkCacheAsync(string activeAppDataRoot)
    {
        return Task.Run(() =>
        {
            var deleted = 0;
            long freed = 0;

            var targets = new List<string> { Path.Combine(activeAppDataRoot, ".cache") };
            var defaultCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortnitePorting", ".cache");
            if (!string.Equals(Path.GetFullPath(targets[0]), Path.GetFullPath(defaultCache), StringComparison.OrdinalIgnoreCase))
                targets.Add(defaultCache);

            foreach (var dirPath in targets)
            {
                if (!Directory.Exists(dirPath)) continue;
                try
                {
                    var dir = new DirectoryInfo(dirPath);
                    foreach (var file in dir.EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }))
                    {
                        try
                        {
                            var len = file.Length;
                            file.Delete();
                            deleted++;
                            freed += len;
                        }
                        catch { }
                    }
                    foreach (var sub in dir.EnumerateDirectories("*", SearchOption.AllDirectories).OrderByDescending(d => d.FullName.Length))
                    {
                        try
                        {
                            if (!sub.EnumerateFileSystemInfos().Any())
                                sub.Delete();
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return (deleted, freed);
        });
    }

    public static void OpenFolderInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var target = path;
            if (!Directory.Exists(target))
            {
                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                    target = parent;
                else
                    Directory.CreateDirectory(target);
            }

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{target}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }

    public static void ReleaseResources()
    {
        lock (_telemetryLock)
        {
            if (_gpuPdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_gpuPdhQuery); } catch { }
                _gpuPdhQuery = IntPtr.Zero;
                _gpuPdhCounter = IntPtr.Zero;
                _gpuPdhPrimed = false;
            }
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        return bytes switch
        {
            >= 1024L * 1024L * 1024L => $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB",
            >= 1024L * 1024L => $"{bytes / (1024.0 * 1024.0):0.0} MB",
            >= 1024L => $"{bytes / 1024.0:0.0} KB",
            _ => $"{bytes} B"
        };
    }

    public static string FormatMegabytes(double mb)
    {
        if (mb < 0) mb = 0;
        return mb >= 1024.0 ? $"{mb / 1024.0:0.00} GB" : $"{mb:0.1} MB";
    }
}
