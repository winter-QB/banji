using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace ClassPilot.Installer;

/// <summary>安装器可选下载：只下载一份适合本机内存的 Qwen2.5 GGUF，不自动加载、不强制。</summary>
public static class ModelDownloader
{
    public sealed record ModelFile(string Name, string FileName, string Url, long ExpectedSize);

    [StructLayout(LayoutKind.Sequential)]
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
        public ulong ullExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    public static double TotalRamGB()
    {
        try
        {
            var m = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref m)) return m.ullTotalPhys / 1024.0 / 1024.0 / 1024.0;
        }
        catch { }
        return 8;
    }

    public static ModelFile Recommended() => TotalRamGB() >= 15.5
        ? new ModelFile(
            "Qwen2.5 1.5B",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "https://hf-mirror.com/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            1_117_327_000)
        : new ModelFile(
            "Qwen2.5 0.5B",
            "qwen2.5-0.5b-instruct-q4_k_m.gguf",
            "https://hf-mirror.com/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            491_389_000);

    public static string ModelsDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "ClassPilot", "models");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static async Task<string> DownloadAsync(ModelFile model, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var dir = ModelsDirectory();
        var path = Path.Combine(dir, model.FileName);
        if (File.Exists(path) && new FileInfo(path).Length > 10L * 1024 * 1024)
        {
            progress?.Report(100);
            return path;
        }
        var part = path + ".part";
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ClassPilot-Installer/1.0");
        using var resp = await http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? model.ExpectedSize;
        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long readTotal = 0;
        int lastPercent = -1;
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read <= 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            readTotal += read;
            var percent = total > 0 ? (int)Math.Min(100, readTotal * 100 / total) : 0;
            if (percent != lastPercent)
            {
                lastPercent = percent;
                progress?.Report(percent);
            }
        }
        await output.FlushAsync(ct);
        output.Close();
        if (File.Exists(path)) File.Delete(path);
        File.Move(part, path);
        progress?.Report(100);
        return path;
    }
}
