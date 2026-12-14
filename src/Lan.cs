using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace SharedKingdom;

// Pump on Unity's main thread. Bound frame sizes and work per tick.
internal sealed class Lan : IDisposable
{
    public const int Port = 28741;
    public readonly Room Room = new Room();
    public int Me { get; private set; }
    public bool Hosting => listener != null;
    readonly List<Peer> peers = new List<Peer>();
    TcpListener listener;
    Task connecting;
    string code;

    sealed class Peer : IDisposable
    {
        public readonly TcpClient Client;
        public int Id;
        public DateTime Last = DateTime.UtcNow;
        string pending = "";
        readonly byte[] buffer;
        readonly int limit;
        Task writing;
        public Peer(TcpClient client, bool receivesFrames = false)
        {
            Client = client;
            Client.NoDelay = true;
            limit = receivesFrames ? 1024 * 1024 : 1024;
            buffer = new byte[receivesFrames ? 131072 : 1024];
        }
        public void Snapshot(string line)
        {
            if (writing != null && !writing.IsCompleted) return;
            writing?.GetAwaiter().GetResult();
            var bytes = Encoding.ASCII.GetBytes(line + "\n");
            writing = Client.GetStream().WriteAsync(bytes, 0, bytes.Length);
        }
        public void Dispose() => Client.Close();
        public void Send(string line)
        {
            byte[] data = Encoding.ASCII.GetBytes(line + "\n");
            var socket = Client.Client;
            if (!socket.Poll(0, SelectMode.SelectWrite) || socket.Send(data) != data.Length)
                throw new SocketException();
        }
        public void Receive(Action<string> handle)
        {
            var socket = Client.Client;
            if ((DateTime.UtcNow - Last).TotalSeconds > 12) throw new TimeoutException();
            if (!socket.Poll(0, SelectMode.SelectRead)) return;
            int n = socket.Receive(buffer);
            if (n == 0) throw new Exception("Room closed, full, in progress or wrong code");
            pending += Encoding.ASCII.GetString(buffer, 0, n);
            int end, count = 0;
            while ((end = pending.IndexOf('\n')) >= 0)
            {
                if (++count > 32 || end > limit) throw new FormatException();
                handle(pending.Substring(0, end));
                pending = pending.Substring(end + 1);
                Last = DateTime.UtcNow;
            }
            if (pending.Length > limit) throw new FormatException();
        }
    }

    public void Host(string pin, IPAddress bind = null)
    {
        listener = new TcpListener(bind ?? IPAddress.Any, Port);
        listener.Start();
        Me = 1;
        code = pin;
    }

    public void Join(string address, string pin)
    {
        var peer = new Peer(new TcpClient(), true);
        peers.Add(peer);
        code = pin;
        connecting = peer.Client.ConnectAsync(IPAddress.Parse(address), Port);
    }

    public void ConfirmSave(RunAwards a)
    {
        if(!Hosting && Me>1) peers[0].Send($"saved|{a.Run}|{a.Points}");
    }

    public void Command(string action)
    {
        var line = Room.Seats[Me].Revision + "|" + action;
        if (Hosting) Room.Command(1, line);
        else if (Me > 1) peers[0].Send(line);
    }

    public void Tick()
    {
        if (!Hosting)
        {
            var peer = peers[0];
            if (connecting != null)
            {
                if (!connecting.IsCompleted)
                {
                    if ((DateTime.UtcNow - peer.Last).TotalSeconds > 12) throw new TimeoutException();
                    return;
                }
                connecting.GetAwaiter().GetResult();
                connecting = null;
                peer.Send("SK5|" + code);
            }
            peer.Receive(line => Me = Room.Read(line));
            if (Me != 0) peer.Send(".");
            return;
        }
        if (listener.Pending())
        {
            var c = listener.AcceptTcpClient();
            if (Room.Locked || peers.Count >= Room.MaxPlayers - 1) c.Close();
            else peers.Add(new Peer(c));
        }
        for (int i = peers.Count - 1; i >= 0; i--)
        {
            var peer = peers[i];
            try
            {
                peer.Receive(line =>
                {
                    if (peer.Id != 0) Room.Command(peer.Id, line);
                    else if (line == "SK5|" + code && (peer.Id = Room.Join()) > 0) return;
                    else throw new FormatException();
                });
                if (peer.Id != 0) peer.Snapshot(Room.Snapshot(peer.Id));
            }
            catch (Exception)
            {
                Room.Leave(peer.Id);
                peer.Dispose();
                peers.RemoveAt(i);
            }
        }
    }

    public void Dispose()
    {
        listener?.Stop();
        foreach (var peer in peers) peer.Dispose();
        peers.Clear();
    }
}
