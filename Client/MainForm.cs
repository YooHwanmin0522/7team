using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Maze.Shared;

namespace Maze.Client;

public sealed record StageItem(int Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>화면 6개: 닉네임, 로비, 대기실, 인게임, 결과, 상대 이탈 안내.</summary>
public sealed class MainForm : Form
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private const string Title = "2인 협동 미로 탈출";

    private readonly GameState _state = new();
    private Net _net;
    private int _seq, _lastStage = 1;
    private long _lastTick, _nextRegister;
    private readonly bool[] _wasDown = new bool[4];

    private readonly Panel _nickScreen = new(), _lobbyScreen = new(), _waitScreen = new(),
        _gameScreen = new(), _resultScreen = new(), _leftScreen = new();

    private readonly TextBox _host = new() { Text = "127.0.0.1" };
    private readonly TextBox _nickname = new() { MaxLength = 12 };
    private readonly Label _nickMessage = new();
    private readonly Button _enter = new() { Text = "접속" };

    private readonly ComboBox _stages = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _code = new() { MaxLength = 6, CharacterCasing = CharacterCasing.Upper };
    private readonly Label _lobbyMessage = new();
    private readonly ListBox _list = new();

    private readonly Label _codeLabel = new();
    private readonly Label _info = new();
    private readonly Label _resultLabel = new();
    private readonly MazeView _view;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10 };

    public MainForm()
    {
        Text = Title;
        ClientSize = new Size(820, 520);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("맑은 고딕", 10);
        _view = new MazeView(_state) { Location = new Point(10, 26) };

        BuildScreens();
        _timer.Tick += (_, _) => Loop();
        _timer.Start();
        FormClosed += (_, _) => { _timer.Stop(); _net?.Dispose(); };
        ShowScreen(_nickScreen, _enter);
    }

    // ───────────── 화면 만들기 ─────────────

    private static T Put<T>(Panel screen, T control, int x, int y, int w, int h = 30) where T : Control
    {
        control.Bounds = new Rectangle(x, y, w, h);
        screen.Controls.Add(control);
        return control;
    }

    private static Button MakeButton(Panel screen, string text, int x, int y, int w, Action onClick)
    {
        var button = Put(screen, new Button { Text = text }, x, y, w, 34);
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Label Caption(string text, float size) =>
        new() { Text = text, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("맑은 고딕", size, FontStyle.Bold) };

    private void BuildScreens()
    {
        foreach (var screen in new[] { _nickScreen, _lobbyScreen, _waitScreen, _gameScreen, _resultScreen, _leftScreen })
        {
            screen.Dock = DockStyle.Fill;
            screen.Visible = false;
            Controls.Add(screen);
        }

        Put(_nickScreen, Caption(Title, 24), 0, 60, 820, 60);
        Put(_nickScreen, new Label { Text = "서버 주소" }, 260, 164, 90);
        Put(_nickScreen, _host, 360, 160, 200);
        Put(_nickScreen, new Label { Text = "닉네임" }, 260, 204, 90);
        Put(_nickScreen, _nickname, 360, 200, 200);
        Put(_nickScreen, _enter, 360, 250, 200, 36);
        _enter.Click += async (_, _) => await ConnectAsync();
        _nickMessage.TextAlign = ContentAlignment.MiddleCenter;
        Put(_nickScreen, _nickMessage, 0, 300, 820, 50);

        Put(_lobbyScreen, Caption("로비", 18), 0, 10, 820, 40);
        Put(_lobbyScreen, new Label { Text = "스테이지" }, 40, 74, 80);
        Put(_lobbyScreen, _stages, 125, 70, 180);
        MakeButton(_lobbyScreen, "방 만들기", 320, 68, 130, () =>
        {
            if (_stages.SelectedItem is StageItem s)
            {
                _lastStage = s.Id;
                _net?.Send(Msg.RoomCreate, new JsonObject { ["stageId"] = s.Id });
            }
        });
        Put(_lobbyScreen, new Label { Text = "입장 코드" }, 40, 124, 80);
        Put(_lobbyScreen, _code, 125, 120, 180);
        MakeButton(_lobbyScreen, "입장", 320, 118, 130, () =>
            _net?.Send(Msg.RoomJoin, new JsonObject { ["roomCode"] = _code.Text.Trim() }));
        MakeButton(_lobbyScreen, "스테이지 랭킹", 500, 68, 130, () =>
        {
            if (_stages.SelectedItem is StageItem s) _net?.Send(Msg.RankingReq, new JsonObject { ["stageId"] = s.Id });
        });
        MakeButton(_lobbyScreen, "최근 판 기록", 640, 68, 130, () => _net?.Send(Msg.LogReq));
        Put(_lobbyScreen, _lobbyMessage, 40, 170, 740);
        Put(_lobbyScreen, _list, 40, 205, 740, 290);

        Put(_waitScreen, Caption("대기실 — 상대에게 입장 코드를 알려 주세요", 14), 0, 90, 820, 40);
        _codeLabel.TextAlign = ContentAlignment.MiddleCenter;
        _codeLabel.Font = new Font("Consolas", 48, FontStyle.Bold);
        Put(_waitScreen, _codeLabel, 0, 160, 820, 100);
        MakeButton(_waitScreen, "나가기", 345, 320, 130, () => LeaveRoom());

        _gameScreen.Controls.Add(_view);
        Put(_gameScreen, _info, 634, 30, 180, 340);
        MakeButton(_gameScreen, "나가기", 640, 440, 160, () => LeaveRoom());

        Put(_resultScreen, Caption("클리어!", 28), 0, 60, 820, 60);
        _resultLabel.TextAlign = ContentAlignment.TopCenter;
        _resultLabel.Font = new Font("맑은 고딕", 15);
        Put(_resultScreen, _resultLabel, 0, 160, 820, 180);
        MakeButton(_resultScreen, "로비로", 345, 370, 130, () => ShowScreen(_lobbyScreen));

        Put(_leftScreen, Caption("상대가 나가서 판이 끝났습니다", 18), 0, 150, 820, 50);
        MakeButton(_leftScreen, "로비로", 345, 260, 130, () => ShowScreen(_lobbyScreen));
    }

    private void ShowScreen(Panel screen, Button accept = null)
    {
        foreach (var p in new[] { _nickScreen, _lobbyScreen, _waitScreen, _gameScreen, _resultScreen, _leftScreen })
            p.Visible = p == screen;
        AcceptButton = accept;
    }

    private void LeaveRoom()
    {
        _net?.Send(Msg.RoomLeave);
        ShowScreen(_lobbyScreen);
    }

    // ───────────── 통신 ─────────────

    private async Task ConnectAsync()
    {
        var nickname = _nickname.Text.Trim();
        if (nickname.Length < 2) { _nickMessage.Text = "닉네임은 2~12자입니다."; return; }

        _enter.Enabled = false;
        _nickMessage.Text = "접속 중...";
        _net?.Dispose();

        var net = new Net();
        _net = net;
        _state.MyId = 0;
        _seq = 0;
        _lastTick = 0;
        net.Received += OnMessage;
        net.StateReceived += text => _state.ApplyState(text, ref _lastTick);
        net.Disconnected += () =>
        {
            if (net != _net || IsDisposed) return;
            _state.MyId = 0;
            _enter.Enabled = true;
            _nickMessage.Text = "서버와 연결이 끊겼습니다.";
            ShowScreen(_nickScreen, _enter);
        };

        try
        {
            await net.ConnectAsync(_host.Text.Trim());
            net.Send(Msg.NicknameReq, new JsonObject { ["nickname"] = nickname });
        }
        catch (Exception ex)
        {
            net.Dispose();
            _nickMessage.Text = $"접속 실패: {ex.Message}";
            _enter.Enabled = true;
        }
    }

    private void OnMessage(JsonObject m)
    {
        switch ((int)m["type"])
        {
            case Msg.NicknameOk:
                _state.MyId = (int)m["playerId"];
                _stages.Items.Clear();
                foreach (var s in m["stages"].AsArray()) _stages.Items.Add(new StageItem((int)s["id"], (string)s["name"]));
                if (_stages.Items.Count > 0) _stages.SelectedIndex = 0;
                _nickMessage.Text = "";
                _enter.Enabled = true;
                _lobbyMessage.Text = "방을 만들거나 입장 코드를 입력하세요.";
                ShowScreen(_lobbyScreen);
                break;

            case Msg.NicknameFail:
                _nickMessage.Text = (string)m["reason"] == "DUPLICATE"
                    ? "이미 접속 중인 닉네임입니다."
                    : "닉네임은 2~12자의 한글, 영문, 숫자, _ 만 됩니다.";
                _enter.Enabled = true;
                break;

            case Msg.RoomCreated:
                _codeLabel.Text = (string)m["roomCode"];
                ShowScreen(_waitScreen);
                break;

            case Msg.RoomJoinFail:
                _lobbyMessage.Text = (string)m["reason"] switch
                {
                    "NOT_FOUND" => "없는 입장 코드입니다.",
                    "FULL" => "이미 2명인 방입니다.",
                    _ => "게임 중인 방입니다.",
                };
                break;

            case Msg.GameStart:
                _state.Start(m);
                ShowScreen(_gameScreen);
                Activate();
                break;

            case Msg.CoinPicked: _state.CoinPicked(m); break;
            case Msg.PlayerDied: _state.Died(m); break;
            case Msg.PlayerArrived: _state.Arrived((int)m["playerId"]); break;

            case Msg.StageClear:
                _state.Clock.Stop();
                _resultLabel.Text =
                    $"팀 점수  {(int)m["teamScore"]}점\n클리어 시간  {(int)m["clearTimeMs"] / 1000.0:0.0}초\n" +
                    $"시도 횟수  {(int)m["attempts"]}회\n이번 판 순위  {(int)m["rank"]}위";
                ShowScreen(_resultScreen);
                break;

            case Msg.PartnerLeft:
                _state.Clock.Stop();
                ShowScreen(_leftScreen);
                break;

            case Msg.Ranking:
                _list.Items.Clear();
                _lobbyMessage.Text = $"스테이지 {(int)m["stageId"]} 랭킹 (상위 10팀)";
                int rank = 1;
                foreach (var t in m["teams"].AsArray())
                    _list.Items.Add($"{rank++}위  {(string)t["nick1"]} & {(string)t["nick2"]}   {(int)t["score"]}점   " +
                                    $"{(int)t["timeMs"] / 1000.0:0.0}초   시도 {(int)t["attempts"]}");
                if (_list.Items.Count == 0) _list.Items.Add("아직 기록이 없습니다.");
                break;

            case Msg.Log:
                _list.Items.Clear();
                _lobbyMessage.Text = "최근 판 기록";
                foreach (var line in m["lines"].AsArray()) _list.Items.Add((string)line);
                if (_list.Items.Count == 0) _list.Items.Add("아직 기록이 없습니다.");
                break;
        }
    }

    // ───────────── 입력과 그리기 ─────────────

    private void Loop()
    {
        if (_net == null || _state.MyId == 0) return;

        long now = Environment.TickCount64;
        if (now >= _nextRegister)   // UDP 주소 등록 (유실될 수 있어 1초마다 반복)
        {
            _nextRegister = now + 1000;
            _net.SendUdp($"MOVE|{_state.MyId}|0|-");
        }

        // WASD 를 "새로 누른 순간"에만 한 번 보냄 (누르고 있어도 한 칸)
        const string keys = "WASD";
        for (int i = 0; i < keys.Length; i++)
        {
            bool down = (GetAsyncKeyState(keys[i]) & 0x8000) != 0;
            if (down && !_wasDown[i] && _gameScreen.Visible && ActiveForm == this && now >= _state.FrozenUntil)
                _net.SendUdp($"MOVE|{_state.MyId}|{++_seq}|{keys[i]}");
            _wasDown[i] = down;
        }

        if (!_gameScreen.Visible) return;
        _state.Animate();
        _info.Text = $"{_state.StageName}\n\n팀 점수   {_state.TeamScore}\n내 코인   {_state.MyCoins}\n" +
                     $"시도 횟수   {_state.Attempt}\n경과 시간   {_state.Clock.Elapsed.TotalSeconds:0}초\n\n" +
                     "파랑: 나\n주황: 상대\n\nWASD: 한 칸 이동\n빨간 삼각형: 장애물\n두 명 모두 G 에 도착!";
        _view.Invalidate();
    }
}
