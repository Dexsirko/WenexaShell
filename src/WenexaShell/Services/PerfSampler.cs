using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>Une mesure des performances (toutes les valeurs sont deja calculees, prete pour l'interface).</summary>
public sealed record PerfSample(
    double Cpu, double? CpuGhz, int Processes,
    double Memory, double MemUsedGb, double MemTotalGb,
    double? Gpu, double? GpuMemUsedGb, double? GpuMemTotalGb,
    double? DiskReadBps, double? DiskWriteBps, double? DiskActive,
    double DiskUsed, double DiskFreeGb,
    double DownKbps, double UpKbps);

/// <summary>Noms du materiel (lus une fois dans le registre).</summary>
public static class HardwareInfo
{
    private static readonly Lazy<(string Cpu, double Mhz)> CpuInfo = new(() =>
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = (k?.GetValue("ProcessorNameString") as string ?? "Processeur").Trim();
            double mhz = k?.GetValue("~MHz") is int m ? m : 0;
            return (System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " "), mhz);
        }
        catch { return ("Processeur", 0); }
    });

    private static readonly Lazy<(string Name, double TotalGb)> GpuInfo = new(() =>
    {
        string best = ""; long bestMem = 0;
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in cls?.GetSubKeyNames() ?? [])
            {
                if (!int.TryParse(sub, out _)) continue;
                try
                {
                    using var k = cls!.OpenSubKey(sub);
                    if (k == null) continue;
                    var name = k.GetValue("DriverDesc") as string ?? "";
                    long mem = k.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => l,
                        byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                        _ => k.GetValue("HardwareInformation.MemorySize") switch
                        {
                            int i => (uint)i,
                            byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
                            _ => 0,
                        },
                    };
                    if (name.Length == 0 || name.Contains("Basic", StringComparison.OrdinalIgnoreCase) && mem == 0) continue;
                    if (mem > bestMem || best.Length == 0) { best = name; bestMem = Math.Max(bestMem, mem); }
                }
                catch { }
            }
        }
        catch { }
        return (best.Length > 0 ? best : "Carte graphique", bestMem / 1073741824.0);
    });

    public static string CpuName => CpuInfo.Value.Cpu;
    /// <summary>Nom court : « AMD Ryzen 7 5700X » au lieu de « AMD Ryzen 7 5700X 8-Core Processor ».</summary>
    public static string CpuShortName => Short(CpuName, @"\(R\)|\(TM\)|\bCPU\b|@.*$|\d+-Core Processor|\bProcessor\b|with Radeon.*$");
    /// <summary>Nom court : « GeForce RTX 5070 Ti » au lieu de « NVIDIA GeForce RTX 5070 Ti ».</summary>
    public static string GpuShortName => Short(GpuName, @"\(R\)|\(TM\)|^NVIDIA\s+|^AMD\s+|^Intel\s+|\bGraphics\b");

    private static string Short(string name, string pattern)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(name, pattern, " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 0 ? s : name;
    }
    public static double CpuBaseMhz => CpuInfo.Value.Mhz;
    public static string GpuName => GpuInfo.Value.Name;
    public static double GpuMemoryGb => GpuInfo.Value.TotalGb;
}

/// <summary>
/// Echantillonnage des performances hors du fil d'interface, une fois par seconde.
/// Tableau de bord ferme : seulement les mesures bon marche (processeur, memoire, reseau, disque) pour garder un petit historique.
/// Tableau de bord ouvert : en plus la carte graphique (compteurs « GPU Engine », plus couteux).
/// </summary>
public sealed class PerfSampler : IDisposable
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly SystemStats _stats = new();
    private readonly object _gate = new();
    private Timer? _timer;
    private volatile bool _detailed;
    private int _busy;
    private Pdh.Query? _cheap, _gpu;
    private IntPtr _read, _write, _idle, _perf, _procs, _engine, _vram;

    /// <summary>Nouvelle mesure (appele sur le fil d'interface).</summary>
    public event Action<PerfSample>? Sampled;
    public PerfSample? Last { get; private set; }

    /// <summary>Lance l'echantillonnage (idempotent).</summary>
    public void Start()
    {
        if (_timer != null) return;
        _timer = new Timer(_ => Sample(), null, 0, 1000);
    }

    /// <summary>Mesures detaillees (GPU) : seulement quand le tableau de bord est ouvert.</summary>
    public bool Detailed
    {
        get => _detailed;
        set => _detailed = value; // les compteurs GPU sont liberes a la mesure suivante
    }

    private void Sample()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return; // mesure precedente pas finie (compteurs GPU lents)
        try
        {
            PerfSample s;
            lock (_gate)
            {
                _stats.Refresh();
                EnsureCheap();
                double? read = null, write = null, active = null, ghz = null;
                int procs = 0;
                if (_cheap != null && _cheap.Collect())
                {
                    read = Pdh.Value(_read);
                    write = Pdh.Value(_write);
                    if (Pdh.Value(_idle) is double idle) active = Math.Clamp(1 - idle / 100, 0, 1);
                    if (Pdh.Value(_perf) is double perf && HardwareInfo.CpuBaseMhz > 0) ghz = HardwareInfo.CpuBaseMhz * perf / 100 / 1000;
                    procs = (int)(Pdh.Value(_procs) ?? 0);
                }

                double? gpu = null, vram = null;
                if (!_detailed && _gpu != null) { _gpu.Dispose(); _gpu = null; }
                if (_detailed)
                {
                    EnsureGpu();
                    if (_gpu != null && _gpu.Collect())
                    {
                        gpu = GpuUsage();
                        if (Pdh.Array(_vram) is { Count: > 0 } mem) vram = mem.Max(x => x.Value) / 1073741824.0;
                    }
                }
                double? vramTotal = HardwareInfo.GpuMemoryGb > 0 ? HardwareInfo.GpuMemoryGb : null;
                s = new PerfSample(_stats.Cpu, ghz, procs, _stats.Memory, _stats.MemoryUsedGb, _stats.MemoryTotalGb,
                    gpu, vram, vramTotal, read, write, active, _stats.Disk, _stats.DiskFreeGb, _stats.DownKbps, _stats.UpKbps);
            }
            _ui.BeginInvoke(() => { Last = s; Sampled?.Invoke(s); });
        }
        catch (Exception ex) { Log.Error("Mesure des performances", ex); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private void EnsureCheap()
    {
        if (_cheap != null) return;
        _cheap = Pdh.Query.Open();
        if (_cheap == null) return;
        _read = _cheap.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _write = _cheap.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        _idle = _cheap.Add(@"\PhysicalDisk(_Total)\% Idle Time");
        _perf = _cheap.Add(@"\Processor Information(_Total)\% Processor Performance");
        _procs = _cheap.Add(@"\System\Processes");
        _cheap.Collect(); // premiere lecture : les debits ont besoin de deux mesures
    }

    private void EnsureGpu()
    {
        if (_gpu != null) return;
        _gpu = Pdh.Query.Open();
        if (_gpu == null) return;
        _engine = _gpu.Add(@"\GPU Engine(*)\Utilization Percentage");
        _vram = _gpu.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _gpu.Collect();
    }

    /// <summary>Comme le Gestionnaire des taches : somme des processus par moteur, puis le moteur le plus charge.</summary>
    private double? GpuUsage()
    {
        var items = Pdh.Array(_engine);
        if (items == null) return null;
        var perEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, v) in items)
        {
            int i = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            string key = i >= 0 ? name[i..] : name;
            perEngine[key] = perEngine.GetValueOrDefault(key) + v;
        }
        return perEngine.Count == 0 ? 0 : Math.Clamp(perEngine.Values.Max() / 100, 0, 1);
    }

    public void Dispose()
    {
        _timer?.Dispose(); _timer = null;
        lock (_gate) { _cheap?.Dispose(); _gpu?.Dispose(); _cheap = _gpu = null; }
    }
}

/// <summary>Compteurs de performance Windows (PDH), noms anglais (fonctionne sur un Windows en francais).</summary>
internal static class Pdh
{
    private const uint FmtDouble = 0x200, FmtNoCap100 = 0x8000;
    private const int MoreData = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct FmtValue { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double Double; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    public sealed class Query : IDisposable
    {
        private IntPtr _h;
        private Query(IntPtr h) => _h = h;
        public static Query? Open() => PdhOpenQueryW(null, IntPtr.Zero, out var h) == 0 ? new Query(h) : null;
        public IntPtr Add(string path) => _h != IntPtr.Zero && PdhAddEnglishCounterW(_h, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;
        public bool Collect() => _h != IntPtr.Zero && PdhCollectQueryData(_h) == 0;
        public void Dispose() { if (_h != IntPtr.Zero) PdhCloseQuery(_h); _h = IntPtr.Zero; }
    }

    public static double? Value(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        if (PdhGetFormattedCounterValue(counter, FmtDouble | FmtNoCap100, out _, out var v) != 0 || v.CStatus > 1) return null;
        return v.Double;
    }

    public static List<(string Name, double Value)>? Array(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        uint size = 0;
        int r = PdhGetFormattedCounterArrayW(counter, FmtDouble | FmtNoCap100, ref size, out uint count, IntPtr.Zero);
        if (r != MoreData || size == 0) return r == 0 ? [] : null;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, FmtDouble | FmtNoCap100, ref size, out count, buf) != 0) return null;
            var list = new List<(string, double)>((int)count);
            int stride = IntPtr.Size + 16; // PDH_FMT_COUNTERVALUE_ITEM_W : nom + valeur
            for (int i = 0; i < count; i++)
            {
                var item = buf + i * stride;
                var v = Marshal.PtrToStructure<FmtValue>(item + IntPtr.Size);
                if (v.CStatus > 1) continue;
                list.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", v.Double));
            }
            return list;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
