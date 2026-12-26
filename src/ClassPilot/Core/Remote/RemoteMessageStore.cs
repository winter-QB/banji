using System.IO;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Core.Remote;

public sealed class RemoteMessage
{
    public long Id { get; set; }
    public string Direction { get; set; } = "in";
    public string Sender { get; set; } = "";
    /// <summary>发送该消息的远端客户端稳定 ID；主端发出的消息为空。</summary>
    public string SenderId { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    /// <summary>是否发送给所有人。旧版没有该字段的主端消息按“所有人”兼容。</summary>
    public bool ToAll { get; set; }
    /// <summary>定向发送对象的远端客户端 ID 列表；为空且 ToAll=false 的旧主端消息视为所有人。</summary>
    public List<string> RecipientIds { get; set; } = new();
    public List<string> RecipientNames { get; set; } = new();
    public string AttachmentId { get; set; } = "";
    public string AttachmentName { get; set; } = "";
    public long AttachmentSize { get; set; }
    public string ContentType { get; set; } = "";
}

/// <summary>v1.12.0：主端↔远端双向消息与附件存储（本地 JSON + remote-files 目录）。v1.12.1 支持定向发送；v1.13.0 支持可调保留条数。</summary>
public sealed class RemoteMessageStore
{
    /// <summary>v1.15（R14）：单个附件的硬上限（1GB）。声明 size=0 的分块上传同样受此限制，避免无限追加写满磁盘。</summary>
    public const long MaxAttachmentBytes = 1024L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly List<RemoteMessage> _messages = new();
    private readonly Dictionary<string, UploadInfo> _uploads = new();
    private long _nextId = 1;
    private int _historyLimit = 500;
    private readonly string _jsonPath;
    private readonly string _filesDir;
    private readonly string _uploadsDir;

    public event EventHandler<RemoteMessage>? MessageAdded;
    public string FilesDirectory => _filesDir;
    /// <summary>v1.13.0：对话记录最多保留多少条（超出后自动顶掉最早的记录及其附件）。</summary>
    public int HistoryLimit { get { lock (_gate) return _historyLimit; } }

    public void SetHistoryLimit(int limit)
    {
        var pendingDeletes = new List<string>();
        lock (_gate)
        {
            _historyLimit = Math.Clamp(limit, 20, 10000);
            TrimLocked(pendingDeletes);
            Save();
        }
        DeleteFilesOutsideLock(pendingDeletes);
    }

    private sealed class UploadInfo { public string Name = ""; public long Size; public long Received; }

    public RemoteMessageStore(string? rootDir = null)
    {
        var root = string.IsNullOrWhiteSpace(rootDir) ? AppPaths.Root : rootDir;
        _jsonPath = Path.Combine(root, "remote-messages.json");
        _filesDir = Path.Combine(root, "remote-files");
        _uploadsDir = Path.Combine(_filesDir, "uploads");
        Directory.CreateDirectory(_filesDir);
        Directory.CreateDirectory(_uploadsDir);
        CleanupStaleUploads();
        Load();
    }

    /// <summary>清理上次运行遗留的分片上传文件（超过 24 小时），避免 uploads 目录无限增长。</summary>
    private void CleanupStaleUploads()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddHours(-24);
            foreach (var part in Directory.EnumerateFiles(_uploadsDir, "*.part"))
            {
                if (File.GetLastWriteTimeUtc(part) < cutoff)
                {
                    try { File.Delete(part); } catch { /* 占用则下次再清 */ }
                }
            }
        }
        catch (Exception ex) { Log.Warn("清理过期上传分片失败：" + ex.Message); }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_jsonPath)) return;
            var list = JsonSerializer.Deserialize<List<RemoteMessage>>(File.ReadAllText(_jsonPath), JsonOpts);
            if (list is null) return;
            _messages.AddRange(list.OrderBy(m => m.Id));
            _nextId = _messages.Count == 0 ? 1 : _messages.Max(m => m.Id) + 1;
        }
        catch (Exception ex) { Log.Warn("读取远端消息失败：" + ex.Message); }
    }

    private void Save()
    {
        // v1.15（R14）：原子保存——先写 .tmp，再用 File.Replace 替换并保留上一版为 .bak（与 SafeJsonStore 一致），
        // 避免写入中途断电/崩溃把 remote-messages.json 截断成半个文件；保留 Web 缩进选项。
        try
        {
            var json = JsonSerializer.Serialize(_messages, JsonOpts);
            var tmp = _jsonPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(_jsonPath))
            {
                var bak = _jsonPath + ".bak";
                try { File.Replace(tmp, _jsonPath, bak, ignoreMetadataErrors: true); }
                catch
                {
                    // 某些文件系统/被占用时 File.Replace 会失败：退回“先备份旧文件再覆盖”，仍保留 .bak。
                    try { File.Copy(_jsonPath, bak, overwrite: true); } catch { /* 备份失败不阻塞保存 */ }
                    File.Copy(tmp, _jsonPath, overwrite: true);
                    try { File.Delete(tmp); } catch { /* ignore */ }
                }
            }
            else
            {
                File.Move(tmp, _jsonPath);
            }
        }
        catch (Exception ex) { Log.Warn("保存远端消息失败：" + ex.Message); }
    }

    public IReadOnlyList<RemoteMessage> GetAfter(long afterId, int limit = 200)
    {
        lock (_gate) return _messages.Where(m => m.Id > afterId).OrderBy(m => m.Id).Take(Math.Clamp(limit, 1, 500)).ToList();
    }

    /// <summary>某个远端会话能看到的消息：主端发给所有人或发给自己的；自己发给主端的；以及旧版本未区分对象的兼容消息。
    /// 老师单文件客户端（includeAllIncoming=true）额外能看到所有学生发给主端的来信。</summary>
    public IReadOnlyList<RemoteMessage> GetAfterForClient(long afterId, string? clientId, int limit = 200, bool includeAllIncoming = false)
    {
        var id = clientId ?? "";
        lock (_gate)
            return _messages.Where(m => m.Id > afterId && (IsVisibleToClient(m, id) || (includeAllIncoming && m.Direction == "in")))
                .OrderBy(m => m.Id).Take(Math.Clamp(limit, 1, 500)).ToList();
    }

    public static bool IsVisibleToClient(RemoteMessage message, string? clientId)
    {
        var id = clientId ?? "";
        if (message.Direction == "out")
        {
            // 旧版主端消息没有 RecipientIds，也没有 ToAll 标记：保持原来的“所有人可见”。
            if (message.ToAll || message.RecipientIds.Count == 0) return true;
            return id.Length > 0 && message.RecipientIds.Contains(id, StringComparer.Ordinal);
        }
        if (message.Direction == "in")
        {
            // 旧版远端消息没有 SenderId：保持原来的群聊可见；新版消息只回显给发送者本人。
            if (string.IsNullOrEmpty(message.SenderId)) return true;
            return id.Length > 0 && string.Equals(message.SenderId, id, StringComparison.Ordinal);
        }
        return false;
    }

    public RemoteMessage AddIncoming(string text, string sender, string? attachmentFile = null, string attachmentName = "", string contentType = "", string senderId = "")
    {
        RemoteMessage msg;
        var pendingDeletes = new List<string>();
        lock (_gate)
        {
            msg = new RemoteMessage
            {
                Id = _nextId++, Direction = "in", Sender = sender ?? "远端", Text = text ?? "", Time = DateTime.Now,
                SenderId = senderId ?? "",
                AttachmentName = attachmentName ?? "", ContentType = contentType ?? ""
            };
            if (!string.IsNullOrWhiteSpace(attachmentFile) && File.Exists(attachmentFile))
            {
                var safe = Sanitize(attachmentName);
                var dest = Path.Combine(_filesDir, $"{msg.Id}_{safe}");
                File.Move(attachmentFile, dest, overwrite: true);
                msg.AttachmentId = msg.Id.ToString();
                msg.AttachmentName = attachmentName.Length > 0 ? attachmentName : safe;
                msg.AttachmentSize = new FileInfo(dest).Length;
            }
            _messages.Add(msg);
            TrimLocked(pendingDeletes);
            Save();
        }
        DeleteFilesOutsideLock(pendingDeletes);
        MessageAdded?.Invoke(this, msg);
        return msg;
    }

    public RemoteMessage AddOutgoing(string text, string? attachmentPath = null, string sender = "主端", bool toAll = true,
        IEnumerable<string>? recipientIds = null, IEnumerable<string>? recipientNames = null)
    {
        RemoteMessage msg;
        var pendingDeletes = new List<string>();
        lock (_gate)
        {
            msg = new RemoteMessage
            {
                Id = _nextId++, Direction = "out", Sender = sender, Text = text ?? "", Time = DateTime.Now, ToAll = toAll
            };
            if (!toAll)
            {
                var ids = (recipientIds ?? Array.Empty<string>())
                    .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToList();
                var names = (recipientNames ?? Array.Empty<string>()).ToList();
                for (var i = 0; i < ids.Count; i++)
                {
                    msg.RecipientIds.Add(ids[i]);
                    msg.RecipientNames.Add(i < names.Count ? names[i] : ids[i]);
                }
                if (msg.RecipientIds.Count == 0) throw new InvalidOperationException("请选择至少一个发送对象");
            }
            if (!string.IsNullOrWhiteSpace(attachmentPath) && File.Exists(attachmentPath))
            {
                var name = Path.GetFileName(attachmentPath);
                var safe = Sanitize(name);
                var dest = Path.Combine(_filesDir, $"{msg.Id}_{safe}");
                File.Copy(attachmentPath, dest, overwrite: true);
                msg.AttachmentId = msg.Id.ToString();
                msg.AttachmentName = name;
                msg.AttachmentSize = new FileInfo(dest).Length;
            }
            _messages.Add(msg);
            TrimLocked(pendingDeletes);
            Save();
        }
        DeleteFilesOutsideLock(pendingDeletes);
        MessageAdded?.Invoke(this, msg);
        return msg;
    }

    public string BeginUpload(string name, long size)
    {
        // v1.15（R14）：声明大小超过 1GB 直接拒绝（HTTP 层会转成 400 JSON 中文错误）。
        if (size > MaxAttachmentBytes) throw new InvalidOperationException("附件超过大小上限（1 GB）");
        var id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            _uploads[id] = new UploadInfo { Name = name ?? "file", Size = Math.Max(0, size) };
            // 先创建空的 .part：0 字节文件不会发送任何 chunk，FinishUpload 仍能把它作为空附件归档。
            try { using var _ = new FileStream(Path.Combine(_uploadsDir, id + ".part"), FileMode.Create, FileAccess.Write, FileShare.None); }
            catch (Exception ex) { Log.Warn("创建上传临时文件失败：" + ex.Message); }
        }
        return id;
    }

    public long AppendChunk(string uploadId, byte[] data)
    {
        UploadInfo info;
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out info!)) return -1;
            // v1.15（R14）：即使声明 size=0（旧客户端对未知大小这样上报），累计写入也不能超过 1GB 硬上限；
            // 声明 size>0 时仍校验累计总量不超过声明大小。
            ValidateChunkSize(info.Size, info.Received, data.Length);
            var part = Path.Combine(_uploadsDir, uploadId + ".part");
            using (var fs = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None))
                fs.Write(data, 0, data.Length);
            info.Received += data.Length;
            return info.Received;
        }
    }

    /// <summary>v1.15（R14）：分块大小校验（纯逻辑，便于单测）：声明大小、已收字节、本次分块长度。</summary>
    public static void ValidateChunkSize(long declaredSize, long received, int incoming)
    {
        if (received < 0 || incoming < 0) throw new InvalidOperationException("上传分块大小无效");
        if (received + incoming > MaxAttachmentBytes) throw new InvalidOperationException("上传超过大小上限（1 GB）");
        if (declaredSize > 0 && received + incoming > declaredSize) throw new InvalidOperationException("上传超过声明大小");
    }

    public RemoteMessage FinishUpload(string uploadId, string sender, string text = "", string senderId = "")
    {
        string name, part;
        UploadInfo info;
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out info!)) throw new InvalidOperationException("上传任务不存在");
            name = info.Name;
            part = Path.Combine(_uploadsDir, uploadId + ".part");
            _uploads.Remove(uploadId);
        }
        if (!File.Exists(part)) throw new InvalidOperationException("上传文件不存在");
        var msg = AddIncoming(string.IsNullOrWhiteSpace(text) ? "发送了文件：" + name : text, sender, part, name, senderId: senderId);
        return msg;
    }

    public bool TryReadAttachment(string id, long offset, int count, out byte[] data, out long total, out string name, string? clientId = null, bool includeAllIncoming = false)
    {
        data = Array.Empty<byte>(); total = 0; name = "";
        lock (_gate)
        {
            if (!long.TryParse(id, out var msgId)) return false;
            var msg = _messages.FirstOrDefault(m => m.Id == msgId && m.AttachmentId.Length > 0);
            if (msg is null) return false;
            if (clientId is not null && !IsVisibleToClient(msg, clientId) && !(includeAllIncoming && msg.Direction == "in")) return false;
            var file = Directory.EnumerateFiles(_filesDir, msg.Id + "_*").FirstOrDefault();
            if (file is null) return false;
            var fi = new FileInfo(file);
            total = fi.Length; name = msg.AttachmentName;
            offset = Math.Clamp(offset, 0, total);
            count = Math.Clamp(count, 1, 512 * 1024);
            var len = (int)Math.Min(count, total - offset);
            data = new byte[len];
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(offset, SeekOrigin.Begin);
            var read = 0;
            while (read < len) { var n = fs.Read(data, read, len - read); if (n <= 0) break; read += n; }
            if (read < len) Array.Resize(ref data, read);
            return true;
        }
    }

    /// <summary>主端确认接收附件时，把已暂存的附件复制到用户选择的位置。</summary>
    public bool TryCopyAttachmentTo(string id, string destinationPath, string? clientId = null, bool includeAllIncoming = false)
    {
        if (string.IsNullOrWhiteSpace(destinationPath)) return false;
        string? file;
        lock (_gate)
        {
            if (!long.TryParse(id, out var msgId)) return false;
            var msg = _messages.FirstOrDefault(m => m.Id == msgId && m.AttachmentId.Length > 0);
            if (msg is null) return false;
            if (clientId is not null && !IsVisibleToClient(msg, clientId) && !(includeAllIncoming && msg.Direction == "in")) return false;
            file = Directory.EnumerateFiles(_filesDir, msg.Id + "_*").FirstOrDefault();
        }
        if (file is null) return false;
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.Copy(file, destinationPath, overwrite: true);
        return true;
    }

    /// <summary>裁剪超出保留条数的旧消息：锁内只收集待删附件路径，真正删除文件交给锁外（避免持锁做磁盘 IO 阻塞其它请求）。</summary>
    private void TrimLocked(List<string> pendingDeletes)
    {
        while (_messages.Count > _historyLimit)
        {
            var old = _messages[0];
            _messages.RemoveAt(0);
            if (!string.IsNullOrEmpty(old.AttachmentId))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(_filesDir, old.Id + "_*")) pendingDeletes.Add(file);
                }
                catch (Exception ex) { Log.Warn("收集被顶掉的旧附件失败：" + ex.Message); }
            }
        }
    }

    private static void DeleteFilesOutsideLock(List<string> pendingDeletes)
    {
        foreach (var file in pendingDeletes)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception ex) { Log.Warn("清理被顶掉的旧附件失败：" + ex.Message); }
        }
    }

    private static string Sanitize(string? name)
    {
        var n = Path.GetFileName(string.IsNullOrWhiteSpace(name) ? "file" : name);
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return n.Length == 0 ? "file" : n;
    }
}
