using System.Globalization;

namespace ClassPilot.Core.Updates;

/// <summary>最小 SemVer 2.0 实现（支持 v 前缀、预发布、构建元数据）。</summary>
public sealed class SemVer : IComparable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public IReadOnlyList<string> PreRelease { get; }
    public string Raw { get; }

    private SemVer(int major, int minor, int patch, IReadOnlyList<string> preRelease, string raw)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease;
        Raw = raw;
    }

    public bool IsPreRelease => PreRelease.Count > 0;

    public static SemVer Zero { get; } = new(0, 0, 0, Array.Empty<string>(), "0.0.0");

    public static bool TryParse(string? text, out SemVer version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var raw = text.Trim();
        var value = raw;
        if (value.StartsWith('v') || value.StartsWith('V')) value = value[1..];
        var plus = value.IndexOf('+');
        if (plus >= 0) value = value[..plus];
        var dash = value.IndexOf('-');
        var core = dash >= 0 ? value[..dash] : value;
        var pre = dash >= 0 ? value[(dash + 1)..] : "";
        var parts = core.Split('.');
        if (parts.Length != 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
            return false;
        var preList = string.IsNullOrEmpty(pre)
            ? Array.Empty<string>()
            : pre.Split('.');
        version = new SemVer(major, minor, patch, preList, raw);
        return true;
    }

    public int CompareTo(SemVer? other)
    {
        if (other is null) return 1;
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        if (PreRelease.Count == 0 && other.PreRelease.Count == 0) return 0;
        if (PreRelease.Count == 0) return 1;  // 正式版 > 预发布
        if (other.PreRelease.Count == 0) return -1;
        var count = Math.Max(PreRelease.Count, other.PreRelease.Count);
        for (var i = 0; i < count; i++)
        {
            if (i >= PreRelease.Count) return -1;
            if (i >= other.PreRelease.Count) return 1;
            var id = PreRelease[i];
            var otherId = other.PreRelease[i];
            var numericA = int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var a);
            var numericB = int.TryParse(otherId, NumberStyles.None, CultureInfo.InvariantCulture, out var b);
            if (numericA && numericB)
            {
                c = a.CompareTo(b);
                if (c != 0) return c;
            }
            else
            {
                var numeric = int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _);
                var otherNumeric = int.TryParse(otherId, NumberStyles.None, CultureInfo.InvariantCulture, out _);
                if (numeric != otherNumeric) return numeric ? -1 : 1;
                c = string.CompareOrdinal(id, otherId);
                if (c != 0) return c;
            }
        }
        return 0;
    }

    public override string ToString() => Raw;
}
