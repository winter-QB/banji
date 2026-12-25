using System.IO;
using System.Text.Json;
using Banji.Core.Infrastructure;

namespace Banji.Core.Remote;

public sealed class RemoteMessage
{
    public long Id { get; set; }
    public string Direction { get; set; } = "in";
    public string Sender { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    public string AttachmentId { get; set; } = "";
    public string AttachmentName { get; set; } = "";
    public long AttachmentSize { get; set; }
    public string ContentType { get; set; } = "";
}

/// <summary>v1.12.0：主端↔远端双向消息与附件存储（本地 JSON + remote-files 目录）。</summary>
public sealed class RemoteMessageStore
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly List<RemoteMessage> _messages = new();
    private readonly Dictionary<string, UploadInfo> _uploads = new();
    private long _nextId = 1;
    private readonly string _jsonPath;
    private readonly string _filesDir;
    private readonly string _uploadsDir;

    public event EventHandler<RemoteMessage>? MessageAdded;
    public string FilesDirectory => _filesDir;

    private sealed class UploadInfo { public string Name = ""; public long Size; public long Received; }

    public RemoteMessageStore(string? rootDir = null)
    {
        var root = string.IsNullOrWhiteSpace(rootDir) ? AppPaths.Root : rootDir;
        _jsonPath = Path.Combine(root, "remote-messages.json");
        _filesDir = Path.Combine(root, "remote-files");
        _uploadsDir = Path.Combine(_filesDir, "uploads");
        Directory.CreateDirectory(_filesDir);
        Directory.CreateDirectory(_uploadsDir);
        Load();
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
        try { File.WriteAllText(_jsonPath, JsonSerializer.Serialize(_messages, JsonOpts)); }
        catch (Exception ex) { Log.Warn("保存远端消息失败：" + ex.Message); }
    }

    public IReadOnlyList<RemoteMessage> GetAfter(long afterId, int limit = 200)
    {
        lock (_gate) return _messages.Where(m => m.Id > afterId).OrderBy(m => m.Id).Take(Math.Clamp(limit, 1, 500)).ToList();
    }

    public RemoteMessage AddIncoming(string text, string sender, string? attachmentFile = null, string attachmentName = "", string contentType = "")
    {
        RemoteMessage msg;
        lock (_gate)
        {
            msg = new RemoteMessage
            {
                Id = _nextId++, Direction = "in", Sender = sender ?? "远端", Text = text ?? "", Time = DateTime.Now,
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
            if (_messages.Count > 2000) _messages.RemoveRange(0, _messages.Count - 2000);
            Save();
        }
        MessageAdded?.Invoke(this, msg);
        return msg;
    }

    public RemoteMessage AddOutgoing(string text, string? attachmentPath = null, string sender = "主端")
    {
        RemoteMessage msg;
        lock (_gate)
        {
            msg = new RemoteMessage { Id = _nextId++, Direction = "out", Sender = sender, Text = text ?? "", Time = DateTime.Now };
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
            if (_messages.Count > 2000) _messages.RemoveRange(0, _messages.Count - 2000);
            Save();
        }
        MessageAdded?.Invoke(this, msg);
        return msg;
    }

    public string BeginUpload(string name, long size)
    {
        var id = Guid.NewGuid().ToString("N");
        lock (_gate) _uploads[id] = new UploadInfo { Name = name ?? "file", Size = Math.Max(0, size) };
        return id;
    }

    public long AppendChunk(string uploadId, byte[] data)
    {
        UploadInfo info;
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out info!)) return -1;
            if (info.Size > 0 && info.Received + data.Length > info.Size) throw new InvalidOperationException("上传超过声明大小");
            var part = Path.Combine(_uploadsDir, uploadId + ".part");
            using (var fs = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None))
                fs.Write(data, 0, data.Length);
            info.Received += data.Length;
            return info.Received;
        }
    }

    public RemoteMessage FinishUpload(string uploadId, string sender, string text = "")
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
        var msg = AddIncoming(string.IsNullOrWhiteSpace(text) ? "发送了文件：" + name : text, sender, part, name);
        return msg;
    }

    public bool TryReadAttachment(string id, long offset, int count, out byte[] data, out long total, out string name)
    {
        data = Array.Empty<byte>(); total = 0; name = "";
        lock (_gate)
        {
            if (!long.TryParse(id, out var msgId)) return false;
            var msg = _messages.FirstOrDefault(m => m.Id == msgId && m.AttachmentId.Length > 0);
            if (msg is null) return false;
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

    private static string Sanitize(string? name)
    {
        var n = Path.GetFileName(string.IsNullOrWhiteSpace(name) ? "file" : name);
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return n.Length == 0 ? "file" : n;
    }
}
