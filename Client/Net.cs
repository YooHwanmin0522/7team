using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Maze.Shared;

namespace Maze.Client;

/// <summary>TCP(JSON) + UDP(문자열). UI 스레드에서 시작하므로 이벤트도 UI 스레드에서 불립니다.</summary>
public sealed class Net : IDisposable
{
    private readonly Socket _tcp = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
    private UdpClient _udp;
    private bool _closed;

    public event Action<JsonObject> Received;
    public event Action<string> StateReceived;
    public event Action Disconnected;

    public async Task ConnectAsync(string host)
    {
        using var timeout = new CancellationTokenSource(5000);
        await _tcp.ConnectAsync(host, Wire.TcpPort, timeout.Token);

        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));   // 먼저 Bind 한 뒤에 받기 시작
        _udp.Connect(host, Wire.UdpPort);

        _ = TcpLoopAsync();
        _ = UdpLoopAsync();
    }

    public void Send(int type, JsonObject body = null)
    {
        if (_closed) return;
        try { _tcp.Send(Wire.Encode(type, body)); }
        catch (Exception) { Close(); }
    }

    public void SendUdp(string text)
    {
        if (_closed || _udp == null) return;
        var data = Encoding.UTF8.GetBytes(text);
        try { _udp.Send(data, data.Length); }
        catch (SocketException) { }
    }

    private async Task TcpLoopAsync()
    {
        try
        {
            while (!_closed)
            {
                var message = await Wire.ReadAsync(_tcp);
                if (message != null && !_closed) Received?.Invoke(message);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        Close();
    }

    private async Task UdpLoopAsync()
    {
        while (!_closed)
        {
            try
            {
                var result = await _udp.ReceiveAsync();
                if (!_closed) StateReceived?.Invoke(Encoding.UTF8.GetString(result.Buffer));
            }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { await Task.Delay(100); }
        }
    }

    private void Close()
    {
        if (_closed) return;
        Dispose();
        Disconnected?.Invoke();
    }

    public void Dispose()
    {
        _closed = true;
        _tcp.Dispose();
        _udp?.Dispose();
    }
}
