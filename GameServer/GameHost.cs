using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Maze.Shared;

namespace Maze.Server;

public sealed class GameHost
{
    private readonly Database _database;
    private readonly GameLogic _logic;
    private readonly object _gate = new();
    private readonly Dictionary<int, Session> _sessions = new();
    private readonly HashSet<string> _nicknames = new(StringComparer.OrdinalIgnoreCase);
    private UdpClient _udp;

    public GameHost(Database database)
    {
        _database = database;
        _logic = new GameLogic(database);
    }

    public async Task RunAsync()
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Any, Wire.TcpPort));
        listener.Listen(32);
        _udp = new UdpClient(Wire.UdpPort);
        Console.WriteLine($"미로 탈출 서버 시작: TCP {Wire.TcpPort}, UDP {Wire.UdpPort} (종료: Ctrl+C)");

        _ = Task.Run(UdpLoopAsync);
        _ = Task.Run(TickLoopAsync);

        while (true)
        {
            var socket = await listener.AcceptAsync();
            socket.NoDelay = true;
            _ = HandleAsync(socket);
        }
    }

    private async Task TickLoopAsync()
    {
        var clock = Stopwatch.StartNew();
        double step = 1000.0 / 30, next = 0;
        while (true)
        {
            if (clock.Elapsed.TotalMilliseconds < next) { await Task.Delay(2); continue; }
            next += step;
            if (clock.Elapsed.TotalMilliseconds - next > 500) next = clock.Elapsed.TotalMilliseconds;

            try
            {
                List<(byte[] Data, IPEndPoint Target)> states;
                lock (_gate)
                {
                    _logic.Tick();
                    states = _logic.States();
                }
                foreach (var (data, target) in states) _udp.Send(data, data.Length, target);
            }
            catch (Exception ex) { Console.WriteLine($"[틱 오류] {ex.Message}"); }
        }
    }

    private async Task UdpLoopAsync()
    {
        while (true)
        {
            try
            {
                var received = await _udp.ReceiveAsync();   // Buffer 길이 = 받은 바이트 수
                if (received.Buffer.Length > 64) continue;
                var parts = Encoding.UTF8.GetString(received.Buffer).Split('|');
                if (parts.Length != 4 || parts[0] != "MOVE") continue;
                if (!int.TryParse(parts[1], out int id) || !int.TryParse(parts[2], out int seq)) continue;
                lock (_gate) _logic.Move(id, seq, parts[3], received.RemoteEndPoint, _sessions);
            }
            catch (SocketException) { }   // Windows: 상대가 닫혔을 때의 ICMP 오류 무시
            catch (Exception ex) { Console.WriteLine($"[UDP 오류] {ex.Message}"); }
        }
    }

    private async Task HandleAsync(Socket socket)
    {
        Session session = null;
        try
        {
            session = new Session(socket);
            while (true)
            {
                var message = await Wire.ReadAsync(socket);
                if (message == null) { Console.WriteLine("[경고] 깨진 패킷을 버렸습니다."); continue; }
                try { await DispatchAsync(session, message); }
                catch (Exception ex) { Console.WriteLine($"[경고] 처리할 수 없는 패킷: {ex.Message}"); }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        catch (Exception ex) { Console.WriteLine($"[접속 오류] {ex.Message}"); }
        finally
        {
            if (session != null) Disconnect(session);
        }
    }

    private void Disconnect(Session session)
    {
        lock (_gate)
        {
            _logic.Leave(session);
            if (session.PlayerId != 0)
            {
                _sessions.Remove(session.PlayerId);
                _nicknames.Remove(session.Nickname);
                _database.PlayerLeft(session.PlayerId);
                Console.WriteLine($"퇴장: {session.Nickname}");
            }
        }
        session.Close();
    }

    private async Task DispatchAsync(Session session, JsonObject m)
    {
        int type = (int)m["type"];

        if (session.PlayerId == 0)
        {
            if (type == Msg.NicknameReq) await RegisterAsync(session, (string)m["nickname"]);
            return;
        }

        switch (type)
        {
            case Msg.RoomCreate:
                int stageId = (int)m["stageId"];
                lock (_gate) _logic.CreateRoom(session, stageId);
                break;
            case Msg.RoomJoin:
                var code = (string)m["roomCode"];
                lock (_gate) _logic.JoinRoom(session, code);
                break;
            case Msg.RoomLeave:
                lock (_gate) _logic.Leave(session);
                break;
            case Msg.RankingReq:
                int stage = (int)m["stageId"];
                var teams = await _database.RankingAsync(stage);
                session.Send(Wire.Encode(Msg.Ranking, new JsonObject { ["stageId"] = stage, ["teams"] = teams }));
                break;
            case Msg.LogReq:
                var lines = await _database.RecentLogsAsync();
                session.Send(Wire.Encode(Msg.Log, new JsonObject { ["lines"] = lines }));
                break;
        }
    }

    private async Task RegisterAsync(Session session, string nickname)
    {
        nickname = (nickname ?? "").Trim();
        void Fail(string reason) => session.Send(Wire.Encode(Msg.NicknameFail, new JsonObject { ["reason"] = reason }));

        if (nickname.Length < 2 || nickname.Length > 12 || !nickname.All(c => char.IsLetterOrDigit(c) || c == '_'))
        {
            Fail("INVALID");
            return;
        }
        bool reserved;
        lock (_gate) reserved = _nicknames.Add(nickname);
        if (!reserved) { Fail("DUPLICATE"); return; }

        int id = await _database.AddPlayerAsync(nickname, session.Ip.ToString());
        lock (_gate)
        {
            session.Nickname = nickname;
            session.PlayerId = id;
            _sessions[id] = session;
        }
        Console.WriteLine($"접속: {nickname} (ID {id})");

        session.Send(Wire.Encode(Msg.NicknameOk, new JsonObject
        {
            ["playerId"] = id,
            ["stages"] = new JsonArray(_database.Stages.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name }).ToArray()),
        }));
    }
}
