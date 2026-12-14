namespace Maze.Server;

/// <summary>맵 한 장. 평소에는 DB stages 테이블에서 읽고, MySQL 이 없을 때만 Defaults 를 씁니다.</summary>
public sealed class Stage
{
    public int Id { get; }
    public string Name { get; }
    public string[] Rows { get; }
    public List<(int X, int Y)> Spawns { get; }
    public List<(int X, int Y)> Coins { get; } = new();
    public int Width => Rows[0].Length;
    public int Height => Rows.Length;

    public Stage(int id, string name, string[] rows, List<(int X, int Y)> spawns = null)
    {
        Id = id;
        Name = name;
        Rows = rows;
        Spawns = spawns ?? new();
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
            {
                if (rows[y][x] == 'C') Coins.Add((x, y));
                if (spawns == null && rows[y][x] == 'S') Spawns.Add((x, y));
            }
    }

    public char At(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? '#' : Rows[y][x];

    public static List<Stage> Defaults() => new()
    {
        new(1, "1. 첫걸음", new[]
        {
            "#################",
            "#S.....C.......S#",
            "#.##.###.###.##.#",
            "#.C..#.....#..C.#",
            "#.##.#.###.#.##.#",
            "#....X.....X....#",
            "#.##...#G#...##.#",
            "#....X.....X....#",
            "#.##.#.###.#.##.#",
            "#.C..#.....#..C.#",
            "#.##.###.###.##.#",
            "#S.....C.......S#",
            "#################",
        }),
        new(2, "2. 가시 통로", new[]
        {
            "#################",
            "#S...C..#......S#",
            "#.##X##.#.##X##.#",
            "#.#C....#....C#.#",
            "#.#.###...###.#.#",
            "#...X.......X...#",
            "###.#.##G##.#.###",
            "#...X.......X...#",
            "#.#.###...###.#.#",
            "#.#C....#....C#.#",
            "#.##X##.#.##X##.#",
            "#S.....C#C.....S#",
            "#################",
        }),
        new(3, "3. 함정 정원", new[]
        {
            "#################",
            "#S..C..X....C..S#",
            "#.##.#...#.#.##.#",
            "#....#.X.#.#....#",
            "#X##...#...#.##X#",
            "#C...#.#X#.....C#",
            "#.##.#..G..#.##.#",
            "#C.....#X#.#...C#",
            "#X##.#...#...##X#",
            "#....#.#.X.#....#",
            "#.##.#.#...#.##.#",
            "#S..C....X..C..S#",
            "#################",
        }),
    };
}
