using System.Text.Json;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Core.Remote;

/// <summary>v1.8.0 永久授权密码（API Key 式，6 位数字，永久有效）。</summary>
public sealed class PermanentAccessKey
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Code { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string Subject { get; set; } = "";
    public bool IsClassTeacher { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public PermanentAccessKey Clone() => new()
    {
        Id = Id, Code = Code, OwnerName = OwnerName, Subject = Subject,
        IsClassTeacher = IsClassTeacher, CreatedAt = CreatedAt
    };
}

/// <summary>
/// 永久授权密码存储（%APPDATA%\ClassPilot\remote-keys.json）。
/// 开发者固定密码永远有效且不可删除（不对外显示）；其他密码由用户在ClassPilot 端添加，
/// 所有者可以在自己的网页上删除自己的，班主任/开发者可以删除任意非开发者密码。
/// </summary>
public sealed class PermanentAccessStore
{
    public const string DeveloperCode = "250614";
    public const string DeveloperId = "developer";
    public const string DeveloperName = "ClassPilot 开发者";

    private readonly string _path;
    private readonly object _gate = new();
    private List<PermanentAccessKey> _keys = new();

    public PermanentAccessStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(AppPaths.Root, "remote-keys.json")
            : path;
        Load();
    }

    public PermanentAccessKey DeveloperKey => new()
    {
        Id = DeveloperId,
        Code = DeveloperCode,
        OwnerName = DeveloperName,
        Subject = "",
        IsClassTeacher = true,
        CreatedAt = new DateTime(2026, 1, 1)
    };

    public static bool IsDeveloperId(string? id) =>
        string.Equals(id, DeveloperId, StringComparison.OrdinalIgnoreCase);

    public static bool IsDeveloperCode(string? code) => code?.Trim() == DeveloperCode;

    public IReadOnlyList<PermanentAccessKey> Snapshot()
    {
        lock (_gate) return _keys.Select(k => k.Clone()).ToList();
    }

    public PermanentAccessKey? FindByCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var trimmed = code.Trim();
        if (trimmed == DeveloperCode) return DeveloperKey;
        lock (_gate)
        {
            var found = _keys.FirstOrDefault(k => k.Code == trimmed);
            return found?.Clone();
        }
    }

    public PermanentAccessKey? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (IsDeveloperId(id)) return DeveloperKey;
        lock (_gate) return _keys.FirstOrDefault(k => k.Id == id)?.Clone();
    }

    /// <summary>创建永久密码；返回包含明文的 key（只显示一次）。</summary>
    public PermanentAccessKey Create(string ownerName, string? subject, bool isClassTeacher)
    {
        if (string.IsNullOrWhiteSpace(ownerName)) throw new InvalidOperationException("所有者不能为空");
        lock (_gate)
        {
            string code;
            do { code = NextCode(); }
            while (code == DeveloperCode || _keys.Any(k => k.Code == code));
            var key = new PermanentAccessKey
            {
                Code = code,
                OwnerName = ownerName.Trim(),
                Subject = (subject ?? "").Trim(),
                IsClassTeacher = isClassTeacher,
                CreatedAt = DateTime.Now
            };
            _keys.Add(key);
            Save();
            return key.Clone();
        }
    }

    /// <summary>删除永久密码（开发者固定密码不可删除）。</summary>
    public bool Delete(string id)
    {
        if (IsDeveloperId(id)) return false;
        lock (_gate)
        {
            var removed = _keys.RemoveAll(k => k.Id == id) > 0;
            if (removed) Save();
            return removed;
        }
    }

    private static string NextCode()
    {
        var value = Random.Shared.Next(100000, 1000000);
        return value.ToString();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var json = File.ReadAllText(_path);
            var data = JsonSerializer.Deserialize<List<PermanentAccessKey>>(json);
            if (data is not null) _keys = data.Where(k => !string.IsNullOrWhiteSpace(k.Code)).ToList();
        }
        catch (Exception ex)
        {
            Log.Warn($"读取永久授权密码失败：{ex.Message}");
        }
    }

    private void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(_keys, new JsonSerializerOptions { WriteIndented = true });
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("保存永久授权密码失败", ex);
        }
    }
}
