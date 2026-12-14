using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MongoDB.Bson;
using MongoDB.Driver;
using MySqlConnector;
using StackExchange.Redis;

namespace Maze.Server;

/// <summary>MySQL(기획서의 6개 테이블), Redis(스테이지별 랭킹·캐시), MongoDB(판 로그).
/// 게임 루프는 DB 를 기다리지 않고 저장 큐에 넣기만 합니다.</summary>
public sealed class Database
{
    private readonly DbSettings _settings;
    private bool _mysql;
    private IDatabase _redis;
    private IMongoCollection<BsonDocument> _logs;
    private long _matchId;
    private int _memoryPlayerId;
    private int _coinTypeId = 1;

    private readonly Channel<Func<Task>> _queue = Channel.CreateUnbounded<Func<Task>>();
    private readonly object _memoryGate = new();
    private readonly List<(int StageId, long MatchId, string Nick1, string Nick2, int Score, int TimeMs, int Attempts)> _memoryRank = new();
    private readonly List<string> _memoryLogs = new();

    public List<Stage> Stages { get; private set; } = Stage.Defaults();
    public int CoinScore { get; private set; } = 10;

    public Database(DbSettings settings) => _settings = settings;

    public long NextMatchId() => Interlocked.Increment(ref _matchId);

    // ───────────── 시작 ─────────────

    public async Task InitAsync()
    {
        _matchId = DateTimeOffset.UtcNow.ToUnixTimeSeconds();   // MySQL 이 없을 때의 시작 번호
        try
        {
            await InitMySqlAsync();
            _mysql = true;
            Console.WriteLine("[DB] MySQL 연결 성공");
        }
        catch (Exception ex) { Console.WriteLine($"[DB] MySQL 없음 -> 메모리 사용 ({ex.Message})"); }

        try
        {
            var mux = await ConnectionMultiplexer.ConnectAsync(_settings.Redis);
            _redis = mux.GetDatabase();
            if (_mysql) await RebuildRankCacheAsync();
            Console.WriteLine("[DB] Redis 연결 성공");
        }
        catch (Exception ex) { Console.WriteLine($"[DB] Redis 없음 -> MySQL/메모리 사용 ({ex.Message})"); }

        try
        {
            var mongo = MongoClientSettings.FromConnectionString(_settings.Mongo);
            mongo.ServerSelectionTimeout = TimeSpan.FromSeconds(2);
            var db = new MongoClient(mongo).GetDatabase("maze");
            await db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));
            _logs = db.GetCollection<BsonDocument>("playlogs");
            Console.WriteLine("[DB] MongoDB 연결 성공");
        }
        catch (Exception ex) { Console.WriteLine($"[DB] MongoDB 없음 -> 메모리 사용 ({ex.Message})"); }

        _ = Task.Run(async () =>
        {
            await foreach (var job in _queue.Reader.ReadAllAsync()) await job();
        });
    }

    private async Task<MySqlConnection> OpenAsync()
    {
        var conn = new MySqlConnection(_settings.MySql);
        await conn.OpenAsync();
        return conn;
    }

    private static async Task<int> ExecAsync(MySqlConnection conn, MySqlTransaction tx, string sql,
        params (string Name, object Value)[] args)
    {
        await using var cmd = new MySqlCommand(sql, conn, tx);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync();
    }

    private async Task InitMySqlAsync()
    {
        var builder = new MySqlConnectionStringBuilder(_settings.MySql) { Database = "" };
        await using (var conn = new MySqlConnection(builder.ConnectionString))
        {
            await conn.OpenAsync();
            var schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "schema.sql"));
            await ExecAsync(conn, null, schema);
        }

        await using var db = await OpenAsync();
        // 지난번에 서버가 비정상 종료됐다면 남은 행 정리
        await ExecAsync(db, null, "UPDATE players SET left_at = UTC_TIMESTAMP(3) WHERE left_at IS NULL");
        await ExecAsync(db, null, "UPDATE matches SET status = 'ABANDON', ended_at = UTC_TIMESTAMP(3) WHERE ended_at IS NULL");

        await using (var cmd = new MySqlCommand("SELECT COALESCE(MAX(id), 0) FROM matches", db))
            _matchId = Convert.ToInt64(await cmd.ExecuteScalarAsync());

        await using (var cmd = new MySqlCommand("SELECT id, score FROM item_types WHERE code = 'COIN'", db))
        await using (var reader = await cmd.ExecuteReaderAsync())
            if (await reader.ReadAsync())
            {
                _coinTypeId = reader.GetInt32(0);
                CoinScore = reader.GetInt32(1);
            }

        var stages = new List<Stage>();
        await using (var cmd = new MySqlCommand("SELECT id, name, map_data, spawn_points FROM stages ORDER BY id", db))
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync())
            {
                var rows = JsonSerializer.Deserialize<string[]>(reader.GetString(2));
                var spawns = JsonSerializer.Deserialize<int[][]>(reader.GetString(3)).Select(p => (p[0], p[1])).ToList();
                stages.Add(new Stage(reader.GetInt32(0), reader.GetString(1), rows, spawns));
            }
        if (stages.Count > 0) Stages = stages;
    }

    // ───────────── 접속 기록 ─────────────

    public async Task<int> AddPlayerAsync(string nickname, string ip)
    {
        if (_mysql)
        {
            try
            {
                await using var conn = await OpenAsync();
                await using var cmd = new MySqlCommand(
                    "INSERT INTO players(nickname, ip, joined_at) VALUES(@n, @ip, UTC_TIMESTAMP(3))", conn);
                cmd.Parameters.AddWithValue("@n", nickname);
                cmd.Parameters.AddWithValue("@ip", ip);
                await cmd.ExecuteNonQueryAsync();
                return (int)cmd.LastInsertedId;
            }
            catch (Exception ex) { Console.WriteLine($"[DB] 접속 기록 실패: {ex.Message}"); }
        }
        return 1_000_000 + Interlocked.Increment(ref _memoryPlayerId);
    }

    private void Enqueue(string what, Func<Task> action) => _queue.Writer.TryWrite(() => RetryAsync(what, action));

    private static async Task RetryAsync(string what, Func<Task> action)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try { await action(); return; }
            catch (Exception ex)
            {
                Console.WriteLine($"[DB] {what} 저장 실패 {attempt}/3: {ex.Message}");
                await Task.Delay(500 * attempt);
            }
        }
    }

    public void PlayerLeft(int playerId) => Enqueue("접속 종료", async () =>
    {
        if (!_mysql) return;
        await using var conn = await OpenAsync();
        await ExecAsync(conn, null, "UPDATE players SET left_at = UTC_TIMESTAMP(3) WHERE id = @id", ("@id", playerId));
    });

    // ───────────── 판 기록 ─────────────

    public void MatchStarted(long id, int stageId, string roomCode, DateTime startedAt) => Enqueue("판 시작", async () =>
    {
        if (!_mysql) return;
        await using var conn = await OpenAsync();
        await ExecAsync(conn, null,
            "INSERT IGNORE INTO matches(id, stage_id, room_code, started_at) VALUES(@id, @s, @c, @t)",
            ("@id", id), ("@s", stageId), ("@c", roomCode), ("@t", startedAt));
    });

    /// <summary>판 결과를 저장한 뒤 순위를 구해 onSaved 로 알려 줍니다. (ABANDON 이면 순위 0)</summary>
    public void MatchEnded(MatchRecord m, Action<int> onSaved) => _queue.Writer.TryWrite(async () =>
    {
        await RetryAsync("MySQL", () => SaveMySqlAsync(m));
        await RetryAsync("MongoDB", () => SaveLogAsync(m));
        int rank = 0;
        if (m.Status == "CLEAR") await RetryAsync("랭킹", async () => rank = await SaveRankAsync(m));
        onSaved?.Invoke(rank);
    });

    /// <summary>matches, match_results, item_pickups 를 트랜잭션 하나로 저장.</summary>
    private async Task SaveMySqlAsync(MatchRecord m)
    {
        if (!_mysql) return;
        await using var conn = await OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await ExecAsync(conn, tx, @"INSERT INTO matches(id, stage_id, room_code, status, attempt_count, started_at, ended_at, clear_time_ms, team_score)
            VALUES(@id, @s, @c, @st, @a, @b, @e, @ms, @score)
            ON DUPLICATE KEY UPDATE status = @st, attempt_count = @a, ended_at = @e, clear_time_ms = @ms, team_score = @score",
            ("@id", m.Id), ("@s", m.StageId), ("@c", m.RoomCode), ("@st", m.Status), ("@a", m.Attempts),
            ("@b", m.StartedAt), ("@e", m.EndedAt), ("@ms", m.ClearTimeMs), ("@score", m.TeamScore));

        foreach (var p in m.Players)
            await ExecAsync(conn, tx,
                "INSERT INTO match_results(match_id, player_id, coins_collected, deaths_count, score) VALUES(@m, @p, @c, @d, @s)",
                ("@m", m.Id), ("@p", p.PlayerId), ("@c", p.Coins), ("@d", p.Deaths), ("@s", p.Score));

        foreach (var k in m.Pickups)
            await ExecAsync(conn, tx,
                @"INSERT INTO item_pickups(match_id, player_id, item_type_id, attempt_no, pos_x, pos_y, picked_at)
                  VALUES(@m, @p, @i, @a, @x, @y, @t)",
                ("@m", m.Id), ("@p", k.PlayerId), ("@i", _coinTypeId), ("@a", k.Attempt),
                ("@x", k.X), ("@y", k.Y), ("@t", k.At));

        await tx.CommitAsync();
    }

    private async Task SaveLogAsync(MatchRecord m)
    {
        var names = m.Players.Select(p => p.Nickname).ToList();
        lock (_memoryGate) _memoryLogs.Add(Summary(DateTime.Now, names, m.Status, m.StageId, m.TeamScore, m.Attempts));
        if (_logs == null) return;

        var doc = new BsonDocument
        {
            { "_id", m.Id },
            { "createdAt", DateTime.UtcNow },
            { "stageId", m.StageId },
            { "status", m.Status },
            { "players", new BsonArray(names) },
            { "teamScore", m.TeamScore },
            { "attempts", m.Attempts },
            { "events", new BsonArray(m.Events.Select(e => new BsonDocument
                { { "ms", e.Ms }, { "playerId", e.PlayerId }, { "kind", e.Kind }, { "x", e.X }, { "y", e.Y } })) },
        };
        await _logs.ReplaceOneAsync(Builders<BsonDocument>.Filter.Eq("_id", m.Id), doc, new ReplaceOptions { IsUpsert = true });
    }

    private static string Summary(DateTime time, IEnumerable<string> names, string status, int stage, int score, int attempts) =>
        $"{time:MM-dd HH:mm} 스테이지{stage} {(status == "CLEAR" ? "클리어" : "중간 이탈")} {score}점 시도{attempts} ({string.Join(", ", names)})";

    public async Task<JsonArray> RecentLogsAsync()
    {
        List<string> lines = null;
        if (_logs != null)
        {
            try
            {
                var docs = await _logs.Find(Builders<BsonDocument>.Filter.Empty)
                    .Sort(Builders<BsonDocument>.Sort.Descending("createdAt")).Limit(8).ToListAsync();
                lines = docs.Select(d => Summary(d["createdAt"].ToUniversalTime().ToLocalTime(),
                    d["players"].AsBsonArray.Select(v => v.AsString), d["status"].AsString,
                    d["stageId"].AsInt32, d["teamScore"].AsInt32, d["attempts"].AsInt32)).ToList();
            }
            catch (Exception ex) { Console.WriteLine($"[DB] 로그 조회 실패: {ex.Message}"); }
        }
        if (lines == null)
            lock (_memoryGate) lines = _memoryLogs.AsEnumerable().Reverse().Take(8).ToList();
        return new JsonArray(lines.Select(s => (JsonNode)s).ToArray());
    }

    // ───────────── 랭킹 ─────────────

    private static string RankKey(int stageId) => $"maze:rank:{stageId}";
    private const string InfoKey = "maze:matchinfo";

    /// <summary>점수 높은 순 → 시간 짧은 순 → 시도 적은 순을 Sorted Set 점수 하나로 표현.</summary>
    private static double RankScore(int score, int timeMs, int attempts) =>
        score * 100_000_000_000d
        + (99_999_999 - Math.Min(timeMs, 99_999_999)) * 1_000d
        + (999 - Math.Min(attempts, 999));

    private static JsonObject Entry(string nick1, string nick2, int score, int timeMs, int attempts) => new()
    {
        ["nick1"] = nick1, ["nick2"] = nick2, ["score"] = score, ["timeMs"] = timeMs, ["attempts"] = attempts,
    };

    private async Task CacheAsync(int stageId, long matchId, string nick1, string nick2, int score, int timeMs, int attempts)
    {
        await _redis.HashSetAsync(InfoKey, matchId, Entry(nick1, nick2, score, timeMs, attempts).ToJsonString());
        await _redis.SortedSetAddAsync(RankKey(stageId), matchId, RankScore(score, timeMs, attempts));
    }

    /// <summary>서버 시작 때 MySQL 의 뷰로 Redis 랭킹을 다시 만듭니다.</summary>
    private async Task RebuildRankCacheAsync()
    {
        foreach (var stage in Stages) await _redis.KeyDeleteAsync(RankKey(stage.Id));
        await _redis.KeyDeleteAsync(InfoKey);

        var rows = new List<(int, long, string, string, int, int, int)>();
        await using (var conn = await OpenAsync())
        await using (var cmd = new MySqlCommand(
            "SELECT stage_id, match_id, nickname1, nickname2, team_score, clear_time_ms, attempt_count FROM v_rankings", conn))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
                rows.Add((r.GetInt32(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6)));

        foreach (var (stageId, matchId, n1, n2, score, time, attempts) in rows)
            await CacheAsync(stageId, matchId, n1, n2, score, time, attempts);
    }

    private async Task<int> SaveRankAsync(MatchRecord m)
    {
        var names = m.Players.Select(p => p.Nickname).OrderBy(n => n).ToList();
        int time = m.ClearTimeMs ?? 0;
        double mine = RankScore(m.TeamScore, time, m.Attempts);

        int memoryRank;
        lock (_memoryGate)
        {
            _memoryRank.RemoveAll(e => e.MatchId == m.Id);
            _memoryRank.Add((m.StageId, m.Id, names[0], names[^1], m.TeamScore, time, m.Attempts));
            memoryRank = 1 + _memoryRank.Count(e => e.StageId == m.StageId && RankScore(e.Score, e.TimeMs, e.Attempts) > mine);
        }

        if (_redis != null)
        {
            await CacheAsync(m.StageId, m.Id, names[0], names[^1], m.TeamScore, time, m.Attempts);
            long? index = await _redis.SortedSetRankAsync(RankKey(m.StageId), m.Id, Order.Descending);
            if (index != null) return (int)index.Value + 1;
        }
        if (_mysql)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new MySqlCommand(@"SELECT COUNT(*) + 1 FROM v_rankings WHERE stage_id = @s AND
                (team_score > @score OR (team_score = @score AND clear_time_ms < @t)
                 OR (team_score = @score AND clear_time_ms = @t AND attempt_count < @a))", conn);
            cmd.Parameters.AddWithValue("@s", m.StageId);
            cmd.Parameters.AddWithValue("@score", m.TeamScore);
            cmd.Parameters.AddWithValue("@t", time);
            cmd.Parameters.AddWithValue("@a", m.Attempts);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }
        return memoryRank;
    }

    /// <summary>상위 10팀. Redis(캐시) → MySQL 뷰 → 메모리 순으로 조회.</summary>
    public async Task<JsonArray> RankingAsync(int stageId)
    {
        try
        {
            if (_redis != null)
            {
                var list = new JsonArray();
                foreach (var id in await _redis.SortedSetRangeByRankAsync(RankKey(stageId), 0, 9, Order.Descending))
                {
                    var json = await _redis.HashGetAsync(InfoKey, id);
                    if (!json.IsNullOrEmpty) list.Add(JsonNode.Parse(json.ToString()));
                }
                return list;
            }
            if (_mysql)
            {
                var list = new JsonArray();
                await using var conn = await OpenAsync();
                await using var cmd = new MySqlCommand(@"SELECT nickname1, nickname2, team_score, clear_time_ms, attempt_count
                    FROM v_rankings WHERE stage_id = @s ORDER BY team_score DESC, clear_time_ms, attempt_count LIMIT 10", conn);
                cmd.Parameters.AddWithValue("@s", stageId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    list.Add(Entry(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4)));
                return list;
            }
        }
        catch (Exception ex) { Console.WriteLine($"[DB] 랭킹 조회 실패: {ex.Message}"); }

        lock (_memoryGate)
            return new JsonArray(_memoryRank.Where(e => e.StageId == stageId)
                .OrderByDescending(e => RankScore(e.Score, e.TimeMs, e.Attempts)).Take(10)
                .Select(e => (JsonNode)Entry(e.Nick1, e.Nick2, e.Score, e.TimeMs, e.Attempts)).ToArray());
    }
}
