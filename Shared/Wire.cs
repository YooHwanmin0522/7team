using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Maze.Shared;

/// <summary>TCP 메시지 종류 (기획서의 Type 번호).</summary>
public static class Msg
{
    public const int NicknameReq = 1, NicknameOk = 2, NicknameFail = 3;
    public const int RoomCreate = 10, RoomCreated = 11, RoomJoin = 12, RoomJoined = 13, RoomJoinFail = 14, RoomLeave = 15;
    public const int GameStart = 20, CoinPicked = 21, PlayerDied = 22, PlayerArrived = 23, StageClear = 24, PartnerLeft = 25;
    public const int RankingReq = 30, Ranking = 31;
    public const int LogReq = 40, Log = 41;   // 추가: MongoDB 최근 판 기록 조회
}

/// <summary>TCP = [본문 길이 4바이트(리틀 엔디언)][UTF-8 JSON 본문]. JSON 의 "type" 이 메시지 종류입니다.</summary>
public static class Wire
{
    public const int TcpPort = 7777;
    public const int UdpPort = 7778;
    private const int MaxBody = 64 * 1024;

    public static byte[] Encode(int type, JsonObject body = null)
    {
        body ??= new JsonObject();
        body["type"] = type;
        var json = Encoding.UTF8.GetBytes(body.ToJsonString());
        var packet = new byte[4 + json.Length];
        BitConverter.TryWriteBytes(packet.AsSpan(0, 4), json.Length);
        json.CopyTo(packet, 4);
        return packet;
    }

    /// <summary>요청한 길이를 다 받을 때까지 ReceiveAsync 를 반복합니다.</summary>
    private static async Task ReadExactAsync(Socket socket, byte[] buffer)
    {
        int done = 0;
        while (done < buffer.Length)
        {
            int n = await socket.ReceiveAsync(buffer.AsMemory(done), SocketFlags.None);
            if (n == 0) throw new IOException("연결이 끊겼습니다.");
            done += n;
        }
    }

    /// <summary>메시지 하나를 읽습니다. 본문 JSON 이 깨졌으면 null (그 패킷만 버림).</summary>
    public static async Task<JsonObject> ReadAsync(Socket socket)
    {
        var header = new byte[4];
        await ReadExactAsync(socket, header);
        int length = BitConverter.ToInt32(header, 0);
        if (length <= 0 || length > MaxBody) throw new IOException($"잘못된 길이 {length}");

        var body = new byte[length];
        await ReadExactAsync(socket, body);
        try { return JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject; }
        catch (JsonException) { return null; }
    }

    public static async Task SendAsync(Socket socket, byte[] data)
    {
        int done = 0;
        while (done < data.Length)
            done += await socket.SendAsync(data.AsMemory(done), SocketFlags.None);
    }
}
