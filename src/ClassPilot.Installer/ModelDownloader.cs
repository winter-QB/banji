using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;

namespace ClassPilot.Installer;

/// <summary>安装器可选下载：只下载一份适合本机内存的 Qwen2.5 GGUF，不自动加载、不强制。</summary>
public static class ModelDownloader
{
    public sealed record ModelFile(string Name, string FileName, string Url, long ExpectedSize);

    /// <summary>GGUF 文件头魔数（ASCII "GGUF"）。</summary>
    private static readonly byte[] GgufMagic = { 0x47, 0x47, 0x55, 0x46 };

    private const int MaxAttempts = 4;
    private const string UserAgent = "ClassPilot-Installer/1.0";
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(60);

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

    // 期望大小取 hf-mirror 上对应文件的精确 Content-Length（下载完成后按此精确校验）。
    public static ModelFile Recommended() => TotalRamGB() >= 15.5
        ? new ModelFile(
            "Qwen2.5 1.5B",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "https://hf-mirror.com/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            1_117_320_736)
        : new ModelFile(
            "Qwen2.5 0.5B",
            "qwen2.5-0.5b-instruct-q4_k_m.gguf",
            "https://hf-mirror.com/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            491_400_032);

    public static string ModelsDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "ClassPilot", "models");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>已有模型文件是否完整可用：大小必须与期望一致，且前 4 字节为 GGUF 魔数。</summary>
    public static bool IsValidModelFile(string path, ModelFile model)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != model.ExpectedSize) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return HasGgufMagic(stream);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasGgufMagic(Stream stream)
    {
        Span<byte> header = stackalloc byte[4];
        var read = 0;
        while (read < header.Length)
        {
            var n = stream.Read(header[read..]);
            if (n <= 0) return false;
            read += n;
        }
        return header.SequenceEqual(GgufMagic);
    }

    private static bool IsPermanentHttpError(Exception ex) =>
        ex is HttpRequestException { StatusCode: not null } http &&
        (int)http.StatusCode >= 400 && (int)http.StatusCode < 500 &&
        http.StatusCode != HttpStatusCode.RequestTimeout &&
        (int)http.StatusCode != 429;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理失败不覆盖原始异常
        }
    }

    /// <summary>
    /// 下载模型到 %APPDATA%\ClassPilot\models。支持断点续传（.part + HTTP Range）与有限重试；
    /// 结束后校验文件大小与 GGUF 魔数。网络失败/用户取消时保留 .part，下次调用可续传。
    /// 同名但无效的已有文件会先改名为 .old 备份：仅在新文件校验通过并原子改名后才删除；
    /// 下载失败/取消时把 .old 移回原文件名（若正式文件名仍为空），避免丢失用户原文件。
    /// </summary>
    public static async Task<string> DownloadAsync(ModelFile model, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var dir = ModelsDirectory();
        var path = Path.Combine(dir, model.FileName);
        var part = path + ".part";
        var old = path + ".old";

        // 已有文件必须通过大小 + 魔数校验，而不是“大于 10MiB 就当真”。
        if (IsValidModelFile(path, model))
        {
            TryDelete(part);
            TryDelete(old);
            progress?.Report(100);
            return path;
        }

        // 上次失败/中断可能留下 .old 备份：若它本身是合法模型则优先恢复；无效的残留不占用备份名。
        if (File.Exists(old))
        {
            if (IsValidModelFile(old, model))
            {
                TryDelete(part);
                TryDelete(path); // 能走到这里说明 path 不存在或不是合法模型
                try
                {
                    File.Move(old, path);
                }
                catch (Exception ex)
                {
                    InstallerLog.Warn($"恢复旧模型备份失败（保留 .old 继续下载）：{ex.Message}");
                }
                if (IsValidModelFile(path, model))
                {
                    progress?.Report(100);
                    return path;
                }
            }
            else if (!File.Exists(path))
            {
                TryDelete(old);
            }
        }

        // 同名但无效的已有模型：先重命名为 .old 备份，而不是直接删除。
        // 只有新文件校验通过并原子改名到正式文件名后才删除 .old；失败/取消时在 finally 中恢复原文件名。
        string? backupPath = null;
        if (File.Exists(path))
        {
            TryDelete(old);
            try
            {
                File.Move(path, old);
            }
            catch (Exception ex)
            {
                throw new InstallerException(
                    $"无法备份将被替换的旧模型文件（可能正被其它程序占用）：{model.FileName}。请先关闭占用它的程序后重试。", ex);
            }
            backupPath = old;
        }

        var succeeded = false;
        try
        {
            Exception? lastError = null;
            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await DownloadAttemptAsync(model, part, progress, ct);
                    if (!IsValidModelFile(part, model))
                    {
                        // 内容校验失败（大小不符 / 不是 GGUF）：丢弃 .part，避免下次把坏数据当作续传基础
                        TryDelete(part);
                        throw new InstallerException(
                            $"模型文件校验失败：下载内容的大小或 GGUF 文件头与预期不符（{model.FileName}）。");
                    }

                    File.Move(part, path, overwrite: true);
                    succeeded = true;
                    TryDelete(old); // 新模型已就位，旧备份不再需要
                    progress?.Report(100);
                    return path;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // 用户取消：保留 .part，下次可从断点继续；旧模型备份在 finally 中恢复原文件名
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    if (attempt >= MaxAttempts || IsPermanentHttpError(ex)) break;
                    InstallerLog.Warn($"模型下载第 {attempt} 次尝试失败，将重试：{ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
                }
            }

            throw new InstallerException(
                $"模型下载失败：{lastError?.Message}\n" +
                "网络中断时已下载的部分会保留（.part），可在应用内或重新运行安装器时继续下载。",
                lastError);
        }
        finally
        {
            // 失败/取消：若正式文件名还空着，把旧模型从 .old 移回原文件名；移回失败则保留 .old，下次会优先恢复。
            if (!succeeded && backupPath is not null && File.Exists(backupPath) && !File.Exists(path))
            {
                try
                {
                    File.Move(backupPath, path);
                }
                catch (Exception ex)
                {
                    InstallerLog.Warn($"恢复旧模型备份失败，已保留 {Path.GetFileName(backupPath)}：{ex.Message}");
                }
            }
        }
    }

    private static async Task DownloadAttemptAsync(ModelFile model, string part, IProgress<int>? progress, CancellationToken ct)
    {
        var resumeOffset = File.Exists(part) ? new FileInfo(part).Length : 0;

        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.None,
        };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
        if (resumeOffset > 0) request.Headers.Range = new RangeHeaderValue(resumeOffset, null);

        HttpResponseMessage resp;
        try
        {
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerCts.CancelAfter(HeaderTimeout);
            resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("连接模型服务器超时，请检查网络后重试。");
        }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && resumeOffset > 0)
            {
                // .part 与服务端文件对不上（例如之前是另一个版本的残留）：丢弃后从头下载
                TryDelete(part);
                throw new IOException("已下载的临时文件与服务端不一致，已丢弃并重新开始下载。");
            }
            resp.EnsureSuccessStatusCode();

            long offset;
            bool append;
            long? total;
            if (resumeOffset > 0 && resp.StatusCode == HttpStatusCode.PartialContent)
            {
                offset = resumeOffset;
                append = true;
                total = resp.Content.Headers.ContentRange?.Length;
                if (total.HasValue && offset > total.Value)
                {
                    TryDelete(part);
                    throw new IOException("临时文件大于服务端文件，已丢弃并重新开始下载。");
                }
            }
            else
            {
                // 首次下载，或服务器忽略 Range 返回 200：从零开始覆盖
                offset = 0;
                append = false;
                total = resp.Content.Headers.ContentLength;
            }
            if (!total.HasValue || total.Value <= 0) total = model.ExpectedSize;

            using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var mode = append ? FileMode.Append : FileMode.Create;
            await using var output = new FileStream(part, mode, FileAccess.Write, FileShare.None, 81920, true);
            await using var input = await resp.Content.ReadAsStreamAsync(idleCts.Token);

            var buffer = new byte[81920];
            long readTotal = offset;
            var lastPercent = -1;
            void ReportProgress()
            {
                var percent = (int)Math.Min(99, readTotal * 100 / total.Value);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(percent);
                }
            }
            ReportProgress();

            while (true)
            {
                idleCts.CancelAfter(IdleReadTimeout); // 空闲超时：每收到一块数据就重新计时
                int read;
                try
                {
                    read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), idleCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IOException("下载超时（长时间没有收到数据）。");
                }
                if (read <= 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                readTotal += read;
                ReportProgress();
            }
            await output.FlushAsync(ct);

            if (readTotal < total.Value)
                throw new IOException($"下载不完整：只收到 {readTotal} / {total.Value} 字节。");
            if (readTotal > total.Value)
                throw new IOException($"下载大小异常：收到 {readTotal} 字节，超过预期的 {total.Value} 字节。");
        }
    }
}
