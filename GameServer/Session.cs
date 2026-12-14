using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Maze.Shared;

namespace Maze.Server;

/// <summary>접속 하나. Send 는 큐에 넣기만 해서 어느 스레드에서 불러도 안전합니다.</summary>
public sealed class Session
{
    private readonly Channel<byte[]> _outbox = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });

    public Socket Socket { get; }
    public IPAddress Ip { get; }
    public int PlayerId;               // 0 이면 아직 닉네임 등록 전
    public string Nickname;
    public IPEndPoint Udp;             // 처음 등록된 UDP 주소
    public Room Room;
    public int LastSeq;
    public long LastMoveAt;

    public Session(Socket socket)
    {
        Socket = socket;
        Ip = ((IPEndPoint)socket.RemoteEndPoint).Address;
        _ = Task.Run(WriteLoopAsync);
    }

    public void Send(byte[] packet) => _outbox.Writer.TryWrite(packet);

    public void Close()
    {
        _outbox.Writer.TryComplete();
        Socket.Close();
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var packet in _outbox.Reader.ReadAllAsync())
                await Wire.SendAsync(Socket, packet);
        }
        catch (Exception) { Socket.Close(); }
    }
}
