using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Maze.Client;

public sealed class Walker
{
    public int Id, X, Y;
    public float DrawX, DrawY;       // 화면에는 칸 사이를 부드럽게 보간해서 그림
    public string Nickname;
    public bool Arrived;
}

/// <summary>서버가 알려 준 내용만 담습니다. 클라이언트는 아무것도 판정하지 않습니다.</summary>
public sealed class GameState
{
    public int MyId;
    public string StageName = "";
    public string[] Map = Array.Empty<string>();
    public readonly HashSet<(int X, int Y)> Coins = new();
    public readonly Dictionary<int, Walker> Walkers = new();
    public int TeamScore, MyCoins, Attempt;
    public readonly Stopwatch Clock = new();
    public string Banner = "";
    public long BannerUntil, FrozenUntil;

    public void Start(JsonObject m)
    {
        StageName = (string)m["stageName"];
        Map = m["map"].AsArray().Select(r => (string)r).ToArray();
        Walkers.Clear();
        TeamScore = MyCoins = 0;
        Attempt = (int)m["attempt"];
        Banner = "";
        BannerUntil = FrozenUntil = 0;
        ResetCoins();
        Place(m["players"].AsArray());
        Clock.Restart();
    }

    public void Died(JsonObject m)
    {
        var names = m["playerIds"].AsArray()
            .Select(n => Walkers.TryGetValue((int)n, out var w) ? w.Nickname : "?").ToList();
        Attempt = (int)m["attempt"];
        TeamScore = MyCoins = 0;
        ResetCoins();
        Place(m["players"].AsArray());
        Banner = $"{string.Join(", ", names)} 사망! 처음부터 다시";
        BannerUntil = Environment.TickCount64 + 1500;
        FrozenUntil = Environment.TickCount64 + 700;
    }

    public void CoinPicked(JsonObject m)
    {
        Coins.Remove(((int)m["x"], (int)m["y"]));
        TeamScore = (int)m["teamScore"];
        if ((int)m["playerId"] == MyId) MyCoins++;
    }

    public void Arrived(int playerId)
    {
        if (Walkers.TryGetValue(playerId, out var w)) w.Arrived = true;
    }

    /// <summary>STATE|tick|id,x,y|id,x,y</summary>
    public void ApplyState(string text, ref long lastTick)
    {
        var parts = text.Split('|');
        if (parts.Length < 3 || parts[0] != "STATE" || !long.TryParse(parts[1], out long tick) || tick <= lastTick) return;
        lastTick = tick;
        foreach (var part in parts.Skip(2))
        {
            var v = part.Split(',');
            if (v.Length != 3 || !int.TryParse(v[0], out int id) || !int.TryParse(v[1], out int x) || !int.TryParse(v[2], out int y)) continue;
            if (Walkers.TryGetValue(id, out var w)) { w.X = x; w.Y = y; }
        }
    }

    public void Animate()
    {
        foreach (var w in Walkers.Values)
        {
            float dx = w.X - w.DrawX, dy = w.Y - w.DrawY;
            if (Math.Abs(dx) + Math.Abs(dy) > 1.6f) { w.DrawX = w.X; w.DrawY = w.Y; }   // 순간이동
            else { w.DrawX += dx * 0.35f; w.DrawY += dy * 0.35f; }
        }
    }

    private void ResetCoins()
    {
        Coins.Clear();
        for (int y = 0; y < Map.Length; y++)
            for (int x = 0; x < Map[y].Length; x++)
                if (Map[y][x] == 'C') Coins.Add((x, y));
    }

    private void Place(JsonArray players)
    {
        foreach (var p in players)
        {
            int id = (int)p["id"], x = (int)p["x"], y = (int)p["y"];
            Walkers[id] = new Walker { Id = id, X = x, Y = y, DrawX = x, DrawY = y, Nickname = (string)p["nickname"] };
        }
    }
}
