using ClassPilot.Core.Remote;

namespace ClassPilot.Tests;

/// <summary>v1.9.0 多教室房间：房间码/密钥与 URL 工具。</summary>
public static class RelayRoomTests
{
    [ClassPilotTest(Name = "v1.9 多教室：房间码与密钥格式")]
    public static void v19房间格式()
    {
        var room = RelayUrls.NewRoomId();
        Assert.Equal(8, room.Length);
        Assert.True(RelayUrls.IsValidRoom(room));
        Assert.False(RelayUrls.IsValidRoom(""));
        Assert.False(RelayUrls.IsValidRoom("ab"));
        Assert.False(RelayUrls.IsValidRoom("中文房间"));
        var secret = RelayUrls.NewSecret();
        Assert.Equal(32, secret.Length);
        Assert.True(secret != RelayUrls.NewSecret());
    }

    [ClassPilotTest(Name = "v1.9 多教室：房间手机/中继地址")]
    public static void v19房间地址()
    {
        Assert.Equal("wss://gy7.example/banji", RelayUrls.NormalizeBase("wss://gy7.example/banji/agent"));
        Assert.Equal("wss://gy7.example/banji", RelayUrls.NormalizeBase("wss://gy7.example/banji/"));
        Assert.Equal("wss://gy7.example/banji/ABCD2345/agent",
            RelayUrls.RoomAgentUrl("wss://gy7.example/banji/agent", "ABCD2345"));
        Assert.Equal("https://gy7.example/banji/ABCD2345/",
            RelayUrls.RoomPhoneUrl("wss://gy7.example/banji/agent", "ABCD2345"));
        Assert.Equal("http://127.0.0.1:8090/TEST2345/",
            RelayUrls.RoomPhoneUrl("ws://127.0.0.1:8090", "TEST2345"));
    }
}
