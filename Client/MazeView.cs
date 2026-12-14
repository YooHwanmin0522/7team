using System.Drawing.Drawing2D;

namespace Maze.Client;

public sealed class MazeView : Control
{
    private const int Cell = 36;
    private readonly GameState _state;
    private readonly Font _font = new("맑은 고딕", 9, FontStyle.Bold);
    private readonly Font _big = new("맑은 고딕", 18, FontStyle.Bold);
    private readonly StringFormat _center = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

    public MazeView(GameState state)
    {
        _state = state;
        Size = new Size(17 * Cell, 13 * Cell);
        DoubleBuffered = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(232, 224, 205));

        for (int y = 0; y < _state.Map.Length; y++)
            for (int x = 0; x < _state.Map[y].Length; x++)
            {
                int px = x * Cell, py = y * Cell;
                switch (_state.Map[y][x])
                {
                    case '#':
                        g.FillRectangle(Brushes.DimGray, px, py, Cell, Cell);
                        g.DrawRectangle(Pens.Gray, px, py, Cell - 1, Cell - 1);
                        break;
                    case 'X':
                        g.FillPolygon(Brushes.Firebrick, new[]
                            { new Point(px + 4, py + Cell - 5), new Point(px + Cell / 2, py + 4), new Point(px + Cell - 4, py + Cell - 5) });
                        break;
                    case 'G':
                        g.FillRectangle(Brushes.MediumSeaGreen, px + 2, py + 2, Cell - 4, Cell - 4);
                        g.DrawString("G", _big, Brushes.White, new RectangleF(px, py, Cell, Cell), _center);
                        break;
                }
            }

        foreach (var (x, y) in _state.Coins)
        {
            g.FillEllipse(Brushes.Gold, x * Cell + 10, y * Cell + 10, 16, 16);
            g.DrawEllipse(Pens.DarkGoldenrod, x * Cell + 10, y * Cell + 10, 16, 16);
        }

        foreach (var w in _state.Walkers.Values.OrderBy(p => p.Id == _state.MyId))   // 내 캐릭터를 위에
        {
            float px = w.DrawX * Cell, py = w.DrawY * Cell;
            var color = w.Id == _state.MyId ? Brushes.RoyalBlue : Brushes.DarkOrange;
            float size = w.Id == _state.MyId ? 22 : 28;   // 같은 칸에서도 둘 다 보이게
            float off = (Cell - size) / 2;
            g.FillEllipse(color, px + off, py + off, size, size);
            g.DrawString(w.Arrived ? $"{w.Nickname} (대기 중)" : w.Nickname, _font, Brushes.Black,
                new RectangleF(px - 50, py - 12 + (w.Id == _state.MyId ? 0 : Cell), Cell + 100, 14), _center);
        }

        if (Environment.TickCount64 < _state.BannerUntil)
        {
            using var back = new SolidBrush(Color.FromArgb(190, 0, 0, 0));
            g.FillRectangle(back, 0, Height / 2 - 30, Width, 60);
            g.DrawString(_state.Banner, _big, Brushes.White, new RectangleF(0, Height / 2 - 30, Width, 60), _center);
        }
    }
}
