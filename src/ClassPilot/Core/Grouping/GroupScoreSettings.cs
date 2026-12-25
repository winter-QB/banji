namespace ClassPilot.Core.Grouping;

public sealed class GroupScoreItem
{
    public string Name { get; set; } = "";
    public List<string> Members { get; set; } = new();
    public int Score { get; set; }
}

/// <summary>v1.10.0：小组积分榜的持久化数据（只保存组名/成员快照/分数）。</summary>
public sealed class GroupScoreSettings
{
    public string RosterId { get; set; } = "";
    public List<GroupScoreItem> Groups { get; set; } = new();

    public void Normalize()
    {
        Groups ??= new List<GroupScoreItem>();
        Groups.RemoveAll(g => g is null);
        foreach (var g in Groups)
        {
            g.Members ??= new List<string>();
            if (string.IsNullOrWhiteSpace(g.Name)) g.Name = "小组";
        }
    }

    public GroupScoreSettings Clone()
    {
        var copy = (GroupScoreSettings)MemberwiseClone();
        copy.Groups = Groups.Select(g => new GroupScoreItem
        {
            Name = g.Name,
            Score = g.Score,
            Members = new List<string>(g.Members)
        }).ToList();
        return copy;
    }
}
