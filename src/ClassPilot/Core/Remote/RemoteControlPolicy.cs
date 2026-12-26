namespace ClassPilot.Core.Remote;

/// <summary>v1.8.0：手机遥控的权限角色。</summary>
public enum RemoteRole
{
    ReadOnly = 0,
    Student = 1,
    Manager = 2
}

public static class RemoteRoles
{
    public static string ToChinese(RemoteRole role) => role switch
    {
        RemoteRole.ReadOnly => "只读",
        RemoteRole.Student => "同学",
        RemoteRole.Manager => "班主任 / 授权同学",
        _ => "只读"
    };

    public static bool CanControl(RemoteRole role) => role >= RemoteRole.Student;
    public static bool CanModifyTimetable(RemoteRole role) => role == RemoteRole.Manager;

    public static bool TryParse(string? value, out RemoteRole role)
    {
        role = RemoteRole.ReadOnly;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value.Trim().ToLowerInvariant() switch
        {
            "readonly" or "read" or "只读" => Set(RemoteRole.ReadOnly, out role),
            "student" or "同学" => Set(RemoteRole.Student, out role),
            "manager" or "admin" or "管理" or "班主任" => Set(RemoteRole.Manager, out role),
            _ => false
        };
    }

    private static bool Set(RemoteRole value, out RemoteRole role)
    {
        role = value;
        return true;
    }
}

public static class RemotePolicy
{
    /// <summary>禁止在未开启的端口上暴露写操作；所有动作必须带有效会话。</summary>
    public static bool IsActionAllowed(RemoteRole role, string action) => action switch
    {
        "state" or "refresh" => true,
        "pick" or "timer.start" or "timer.stopwatch" or "timer.cancel"
            or "pet.show" or "pet.hide" or "table.show" or "table.hide" => RemoteRoles.CanControl(role),
        "timetable.set" or "timetable.clear" or "notice.send"
            or "auth.delete-self" or "auth.delete-key" => RemoteRoles.CanModifyTimetable(role),
        _ => false
    };
}

/// <summary>
/// 一次性配对码生成（6 位数字，默认 10 分钟有效、一次使用）。
/// v1.15：6 位码是产品既定设计（含开发者固定码这一设计后门）；永久授权密码登录后的角色固定为
/// <see cref="RemoteRole.Manager"/>（产品契约，传旨/改课/管理永久密码都依赖它），
/// 因此只能通过限流（每分钟 10 次/IP）、短有效期与不泄露码来加固，不能削弱该角色。
/// </summary>
public static class RemotePairCodes
{
    public static string NewCode(Func<int, int> nextInt)
    {
        var code = nextInt(900000) + 100000;
        return code.ToString();
    }

    public static bool IsWellFormed(string? code) =>
        !string.IsNullOrWhiteSpace(code) && code.Trim().Length == 6 && code.Trim().All(char.IsDigit);
}
