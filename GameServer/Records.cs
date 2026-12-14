namespace Maze.Server;

public sealed class DbSettings
{
    public string MySql { get; set; } = "";
    public string Redis { get; set; } = "";
    public string Mongo { get; set; } = "";
}

public sealed class PlayerResult
{
    public int PlayerId;
    public string Nickname;
    public int Coins, Deaths, Score;
}

public sealed record Pickup(int PlayerId, int Attempt, int X, int Y, DateTime At);
public sealed record MatchEvent(int Ms, int PlayerId, string Kind, int X, int Y);

/// <summary>한 판의 기록. 판 중에는 메모리에 쌓고, 끝날 때 한 번에 DB 로 보냅니다.</summary>
public sealed class MatchRecord
{
    public long Id;
    public int StageId;
    public string RoomCode;
    public string Status;             // CLEAR / ABANDON
    public int Attempts = 1;
    public DateTime StartedAt, EndedAt;
    public int? ClearTimeMs;
    public int TeamScore;
    public List<PlayerResult> Players = new();
    public List<Pickup> Pickups = new();
    public List<MatchEvent> Events = new();
}
