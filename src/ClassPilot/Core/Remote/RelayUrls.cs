namespace ClassPilot.Core.Remote;

/// <summary>v1.9.0 多教室中转地址工具：房间码、密钥、WebSocket/手机 URL 互转。</summary>
public static class RelayUrls
{
    private const string RoomAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string NewRoomId(int length = 8)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
            chars[i] = RoomAlphabet[Random.Shared.Next(RoomAlphabet.Length)];
        return new string(chars);
    }

    public static string NewSecret()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static bool IsValidRoom(string? room) =>
        !string.IsNullOrWhiteSpace(room) && room.Length is >= 4 and <= 16 && room.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'));

    /// <summary>去掉末尾 /agent、统一成 base（例如 https://host/classpilot）。</summary>
    public static string NormalizeBase(string? url)
    {
        var value = (url ?? "").Trim();
        if (value.EndsWith("/agent", StringComparison.OrdinalIgnoreCase))
            value = value[..^"/agent".Length];
        return value.TrimEnd('/');
    }

    public static string RoomAgentUrl(string? baseUrl, string room) =>
        $"{NormalizeBase(baseUrl)}/{room}/agent";

    public static string RoomPhoneUrl(string? baseUrl, string room)
    {
        var b = NormalizeBase(baseUrl);
        if (b.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            b = "https://" + b[6..];
        else if (b.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
            b = "http://" + b[5..];
        return $"{b}/{room}/";
    }
}
