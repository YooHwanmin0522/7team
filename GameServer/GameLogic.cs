using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Maze.Shared;

namespace Maze.Server;

public sealed class Room
{
    public string Code;
    public Stage Stage;
    public List<Session> Members = new();
    public Match Match;                 // null 이면 대기 중
}

public sealed class Walker
{
    public Session Session;
    public int X, Y, Coins, Deaths;
    public bool Arrived;
}

public sealed class Match
{
    public MatchRecord Record;
    public List<Walker> Walkers = new();
    public HashSet<(int X, int Y)> Coins = new();
    public List<(Walker Walker, char Dir)> Pending = new();   // 도착한 순서대로
    public Stopwatch Clock = Stopwatch.StartNew();
    public long FrozenUntil;
}

/// <summary>모든 판정. 스레드 안전하지 않으므로 Server 가 lock 을 잡고 호출합니다.</summary>
public sealed class GameLogic
{
    private const string CodeChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // 0 O 1 I 제외
    private const int MinMoveIntervalMs = 50;   // 매크로로 순간이동하듯 달리는 것 방지
    private const int RestartFreezeMs = 700;

    private readonly Database _database;
    private readonly Dictionary<string, Room> _rooms = new();
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private int _tick;

    public GameLogic(Database database) => _database = database;

    // ───────────── 방 ─────────────

    public void CreateRoom(Session s, int stageId)
    {
        var stage = _database.Stages.FirstOrDefault(x => x.Id == stageId);
        if (s.Room != null || stage == null) return;

        string code;
        do code = new string(Enumerable.Range(0, 6).Select(_ => CodeChars[RandomNumberGenerator.GetInt32(CodeChars.Length)]).ToArray());
        while (_rooms.ContainsKey(code));

        var room = new Room { Code = code, Stage = stage };
        room.Members.Add(s);
        s.Room = room;
        _rooms[code] = room;
        s.Send(Wire.Encode(Msg.RoomCreated, new JsonObject { ["roomCode"] = code }));
    }

    public void JoinRoom(Session s, string code)
    {
        if (s.Room != null) return;
        code = (code ?? "").Trim().ToUpperInvariant();

        string reason = !_rooms.TryGetValue(code, out var room) ? "NOT_FOUND"
            : room.Match != null ? "PLAYING"
            : room.Members.Count >= 2 ? "FULL" : null;
        if (reason != null)
        {
            s.Send(Wire.Encode(Msg.RoomJoinFail, new JsonObject { ["reason"] = reason }));
            return;
        }

        room.Members.Add(s);
        s.Room = room;
        Broadcast(room, Msg.RoomJoined, new JsonObject
        {
            ["roomCode"] = code,
            ["nicknames"] = new JsonArray(room.Members.Select(m => (JsonNode)m.Nickname).ToArray()),
        });
        StartMatch(room);
    }

    /// <summary>방 나가기와 접속 끊김 모두 여기로.</summary>
    public void Leave(Session s)
    {
        var room = s.Room;
        if (room == null) return;

        if (room.Match != null)
        {
            foreach (var other in room.Members.Where(m => m != s)) other.Send(Wire.Encode(Msg.PartnerLeft));
            Finish(room, "ABANDON");
        }
        else
        {
            s.Room = null;
            _rooms.Remove(room.Code);   // 대기실의 방장이 나가면 방 삭제
        }
    }

    // ───────────── 게임 ─────────────

    private void StartMatch(Room room)
    {
        var match = new Match
        {
            Record = new MatchRecord
            {
                Id = _database.NextMatchId(), StageId = room.Stage.Id, RoomCode = room.Code, StartedAt = DateTime.UtcNow,
            },
        };
        foreach (var s in room.Members) match.Walkers.Add(new Walker { Session = s });
        room.Match = match;
        Place(room);
        _database.MatchStarted(match.Record.Id, room.Stage.Id, room.Code, match.Record.StartedAt);

        Broadcast(room, Msg.GameStart, new JsonObject
        {
            ["matchId"] = match.Record.Id,
            ["stageName"] = room.Stage.Name,
            ["map"] = new JsonArray(room.Stage.Rows.Select(r => (JsonNode)r).ToArray()),
            ["players"] = Positions(match),
            ["attempt"] = match.Record.Attempts,
        });
    }

    /// <summary>코인을 다시 깔고, 서로 다른 출발점 2곳에 랜덤 배치.</summary>
    private void Place(Room room)
    {
        var match = room.Match;
        match.Coins = new HashSet<(int X, int Y)>(room.Stage.Coins);
        var spawns = room.Stage.Spawns.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).ToList();
        for (int i = 0; i < match.Walkers.Count; i++)
        {
            var w = match.Walkers[i];
            (w.X, w.Y) = spawns[i % spawns.Count];
            w.Coins = 0;
            w.Arrived = false;
            Record(match, w, "SPAWN");
        }
        match.Pending.Clear();
    }

    private static JsonArray Positions(Match match) => new(match.Walkers.Select(w => (JsonNode)new JsonObject
    {
        ["id"] = w.Session.PlayerId, ["nickname"] = w.Session.Nickname, ["x"] = w.X, ["y"] = w.Y,
    }).ToArray());

    private static void Record(Match match, Walker w, string kind) =>
        match.Record.Events.Add(new MatchEvent((int)match.Clock.ElapsedMilliseconds, w.Session.PlayerId, kind, w.X, w.Y));

    /// <summary>UDP 이동 입력. 사칭, 중복·역순, 너무 빠른 입력은 버립니다.</summary>
    public void Move(int playerId, int seq, string dir, IPEndPoint from, Dictionary<int, Session> sessions)
    {
        if (!sessions.TryGetValue(playerId, out var s)) return;
        if (!from.Address.Equals(s.Ip)) return;              // TCP 접속과 다른 컴퓨터
        if (s.Udp == null) s.Udp = from;
        else if (!s.Udp.Equals(from)) return;                // 처음 등록된 주소만 인정

        if (dir is not ("W" or "A" or "S" or "D")) return;   // "-" 는 주소 등록용
        if (seq <= s.LastSeq) return;
        s.LastSeq = seq;

        var match = s.Room?.Match;
        if (match == null || _uptime.ElapsedMilliseconds < match.FrozenUntil) return;
        if (_uptime.ElapsedMilliseconds - s.LastMoveAt < MinMoveIntervalMs) return;
        s.LastMoveAt = _uptime.ElapsedMilliseconds;

        var walker = match.Walkers.FirstOrDefault(w => w.Session == s);
        if (walker != null && match.Pending.Count < 6) match.Pending.Add((walker, dir[0]));
    }

    /// <summary>1/30초마다. 한 틱 안의 일은 "같은 순간"으로 봅니다.</summary>
    public void Tick()
    {
        _tick++;
        foreach (var room in _rooms.Values.Where(r => r.Match != null).ToList())
            Step(room);
    }

    private void Step(Room room)
    {
        var match = room.Match;
        var died = new List<Walker>();
        var picked = new List<(Walker Walker, int X, int Y)>();
        var arrived = new List<Walker>();
        var moved = new HashSet<Walker>();

        for (int i = 0; i < match.Pending.Count;)
        {
            var (w, dir) = match.Pending[i];
            if (!moved.Add(w)) { i++; continue; }    // 한 사람당 한 틱에 한 칸, 나머지는 다음 틱
            match.Pending.RemoveAt(i);
            if (w.Arrived) continue;                 // 종점에서는 대기

            int nx = w.X + (dir == 'D' ? 1 : dir == 'A' ? -1 : 0);
            int ny = w.Y + (dir == 'S' ? 1 : dir == 'W' ? -1 : 0);

            char cell = room.Stage.At(nx, ny);
            if (cell == '#') continue;               // 1. 벽
            w.X = nx;
            w.Y = ny;
            Record(match, w, "MOVE");

            if (cell == 'X') died.Add(w);                                    // 2. 장애물
            else if (match.Coins.Remove((nx, ny))) picked.Add((w, nx, ny));  // 3. 코인
            else if (cell == 'G') arrived.Add(w);                            // 4. 종점
        }

        foreach (var (w, x, y) in picked)
        {
            w.Coins++;
            match.Record.Pickups.Add(new Pickup(w.Session.PlayerId, match.Record.Attempts, x, y, DateTime.UtcNow));
        }

        if (died.Count > 0) { Restart(room, died); return; }   // 사망이 도착보다 우선

        foreach (var (w, x, y) in picked)
            Broadcast(room, Msg.CoinPicked, new JsonObject
            {
                ["playerId"] = w.Session.PlayerId, ["x"] = x, ["y"] = y, ["teamScore"] = TeamScore(match),
            });

        foreach (var w in arrived)
        {
            w.Arrived = true;
            Record(match, w, "ARRIVE");
        }
        if (match.Walkers.All(w => w.Arrived)) Finish(room, "CLEAR");
        else foreach (var w in arrived)
            Broadcast(room, Msg.PlayerArrived, new JsonObject { ["playerId"] = w.Session.PlayerId });
    }

    private void Restart(Room room, List<Walker> died)
    {
        var match = room.Match;
        foreach (var w in died) { w.Deaths++; Record(match, w, "DEATH"); }
        match.Record.Attempts++;                 // 동시에 죽어도 한 번만
        Place(room);
        match.FrozenUntil = _uptime.ElapsedMilliseconds + RestartFreezeMs;

        Broadcast(room, Msg.PlayerDied, new JsonObject
        {
            ["playerIds"] = new JsonArray(died.Select(w => (JsonNode)w.Session.PlayerId).ToArray()),
            ["attempt"] = match.Record.Attempts,
            ["players"] = Positions(match),
        });
    }

    private int TeamScore(Match match) => match.Walkers.Sum(w => w.Coins) * _database.CoinScore;

    private void Finish(Room room, string status)
    {
        var match = room.Match;
        var record = match.Record;
        int elapsed = (int)match.Clock.ElapsedMilliseconds;
        record.Status = status;
        record.EndedAt = DateTime.UtcNow;
        record.ClearTimeMs = status == "CLEAR" ? elapsed : null;
        record.TeamScore = TeamScore(match);
        record.Players = match.Walkers.Select(w => new PlayerResult
        {
            PlayerId = w.Session.PlayerId, Nickname = w.Session.Nickname,
            Coins = w.Coins, Deaths = w.Deaths, Score = w.Coins * _database.CoinScore,
        }).ToList();

        var members = room.Members.ToList();
        foreach (var s in members) s.Room = null;
        room.Match = null;
        _rooms.Remove(room.Code);

        Action<int> onSaved = rank =>
        {
            var packet = Wire.Encode(Msg.StageClear, new JsonObject
            {
                ["teamScore"] = record.TeamScore, ["clearTimeMs"] = elapsed,
                ["attempts"] = record.Attempts, ["rank"] = rank,
            });
            foreach (var s in members) s.Send(packet);
        };
        _database.MatchEnded(record, status == "CLEAR" ? onSaved : null);
    }

    private static void Broadcast(Room room, int type, JsonObject body)
    {
        var packet = Wire.Encode(type, body);
        foreach (var s in room.Members) s.Send(packet);
    }

    /// <summary>UDP 로 보낼 위치 묶음: STATE|tick|id,x,y|id,x,y</summary>
    public List<(byte[] Data, IPEndPoint Target)> States()
    {
        var result = new List<(byte[], IPEndPoint)>();
        foreach (var room in _rooms.Values)
        {
            if (room.Match == null) continue;
            var text = new StringBuilder($"STATE|{_tick}");
            foreach (var w in room.Match.Walkers) text.Append($"|{w.Session.PlayerId},{w.X},{w.Y}");
            var data = Encoding.UTF8.GetBytes(text.ToString());
            foreach (var s in room.Members)
                if (s.Udp != null) result.Add((data, s.Udp));
        }
        return result;
    }
}
