using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace SharedKingdom;

internal interface IChannel : IDisposable
{
    ulong Account { get; }
    bool Ready { get; }
    void Send(string line);
    bool Snapshot(string line);
    void Receive(Action<string> handle);
}

internal interface ISteamLink : IDisposable
{
    bool Hosting { get; }
    IChannel Accept();
    IChannel Connect();
}

// Both transports use the same handshake, seat ownership and command checks.
internal sealed class Lan : IDisposable
{
    public const int Port = 28741;
    public readonly Room Room = new Room();
    public int Me { get; private set; }
    public bool Hosting => listener != null || steam?.Hosting == true;
    public bool Steam => steam != null;
    public bool Reconnecting { get; private set; }
    public int Rejoins { get; private set; }
    public bool Connected => Me != 0 && !Reconnecting;
    public Action<string> Trace { get; set; }
    readonly List<Peer> peers = new List<Peer>();
    readonly string secret = Guid.NewGuid().ToString("N");
    TcpListener listener;
    ISteamLink steam;
    IPAddress address;
    string code;
    DateTime retry;
    const int MaxHandshakeFailures = 6;
    int handshakeFailures;
    DateTime lastSent = DateTime.MinValue;
    string lastPointer = "";
    bool hello;

    public Lan(string resumeKey = null)
    {
        if (resumeKey != null && Guid.TryParseExact(resumeKey, "N", out _)) secret = resumeKey;
    }

    sealed class Peer : IDisposable
    {
        public readonly IChannel Link;
        public int Id;
        DateTime last = DateTime.UtcNow;
        string lastSnapshot;
        DateTime snapshotSent;
        public Peer(IChannel link) { Link = link; }
        public void SendSnapshot(string snapshot)
        {
            var now = DateTime.UtcNow;
            if (snapshot == lastSnapshot && (now - snapshotSent).TotalSeconds < 1) return;
            if (!Link.Snapshot(snapshot)) return;
            lastSnapshot = snapshot;
            snapshotSent = now;
        }
        public void Receive(Action<string> handle)
        {
            // Unity may block the main thread during scene loading. Drain any
            // messages queued while loading before declaring the peer idle.
            if (Link.Ready) Link.Receive(line => { last = DateTime.UtcNow; handle(line); });
            if ((DateTime.UtcNow - last).TotalSeconds > (Id == 0 ? 24 : 30)) throw new TimeoutException("Room timed out");
        }
        public void Dispose() => Link.Dispose();
    }

    sealed class TcpChannel : IChannel
    {
        public readonly TcpClient Client;
        public ulong Account => 0;
        public Task Connecting;
        public bool Ready
        {
            get
            {
                if (Connecting == null) return true;
                if (!Connecting.IsCompleted) return false;
                Connecting.GetAwaiter().GetResult();
                return true;
            }
        }

        readonly byte[] buffer;
        readonly byte[] scratch = new byte[8192];
        readonly int limit;
        byte[] rxBuffer;
        int rxCount;
        Task writing;
        public bool Writing => writing != null && !writing.IsCompleted;

        public TcpChannel(TcpClient client, bool receivesFrames = false)
        {
            Client = client;
            Client.NoDelay = true;
            limit = receivesFrames ? SteamWire.MaxRaw : 1024;
            buffer = new byte[receivesFrames ? 131072 : 4096];
            rxBuffer = new byte[receivesFrames ? 131072 : 4096];
        }

        static byte[] BuildFrame(string line, int maxRaw)
        {
            var raw = Encoding.ASCII.GetBytes(line);
            if (raw.Length == 0 || raw.Length > maxRaw) throw new InvalidDataException("Invalid room frame length");
            var payload = SteamWire.CompressFrame(raw, out byte flag);
            int bodyLen = 1 + payload.Length;
            var frame = new byte[4 + bodyLen];
            frame[0] = (byte)bodyLen;
            frame[1] = (byte)(bodyLen >> 8);
            frame[2] = (byte)(bodyLen >> 16);
            frame[3] = (byte)(bodyLen >> 24);
            frame[4] = flag;
            Buffer.BlockCopy(payload, 0, frame, 5, payload.Length);
            return frame;
        }

        public bool Snapshot(string line)
        {
            if (Writing) return false;
            writing?.GetAwaiter().GetResult();
            var frame = BuildFrame(line, SteamWire.MaxRaw);
            writing = Client.GetStream().WriteAsync(frame, 0, frame.Length);
            return true;
        }

        public void Dispose() => Client.Close();

        public void Send(string line)
        {
            var frame = BuildFrame(line, SteamWire.MaxRaw);
            var socket = Client.Client;
            int sent = 0;
            while (sent < frame.Length)
            {
                if (!socket.Poll(50_000, SelectMode.SelectWrite))
                    throw new SocketException();
                int n = socket.Send(frame, sent, frame.Length - sent, SocketFlags.None);
                if (n <= 0) throw new SocketException();
                sent += n;
            }
        }

        void EnsureCapacity(int needed)
        {
            if (needed <= rxBuffer.Length) return;
            int next = rxBuffer.Length * 2;
            while (next < needed) next *= 2;
            Array.Resize(ref rxBuffer, next);
        }

        public void Receive(Action<string> handle)
        {
            var socket = Client.Client;
            int reads = 0;
            while (reads < 64 && socket.Poll(0, SelectMode.SelectRead))
            {
                reads++;
                int n = socket.Receive(buffer);
                if (n == 0) throw new IOException("Room closed, full, in progress or wrong code");
                if (rxCount + n > Math.Max(limit * 2, 65536)) throw new FormatException();
                EnsureCapacity(rxCount + n);
                Buffer.BlockCopy(buffer, 0, rxBuffer, rxCount, n);
                rxCount += n;
            }

            int pos = 0;
            int frames = 0;
            while (rxCount - pos >= 4)
            {
                int bodyLen = rxBuffer[pos]
                    | (rxBuffer[pos + 1] << 8)
                    | (rxBuffer[pos + 2] << 16)
                    | (rxBuffer[pos + 3] << 24);
                if (bodyLen < 2 || bodyLen > limit + 1) throw new FormatException();
                if (rxCount - pos < 4 + bodyLen) break;
                if (++frames > 512) break;

                byte flag = rxBuffer[pos + 4];
                int payloadOffset = pos + 5;
                int payloadLen = bodyLen - 1;
                string line;
                if (flag == 0)
                {
                    line = Encoding.ASCII.GetString(rxBuffer, payloadOffset, payloadLen);
                }
                else if (flag == 2)
                {
                    byte[] inflated = SteamWire.DecompressFrame(rxBuffer, payloadOffset, payloadLen, limit, scratch);
                    line = Encoding.ASCII.GetString(inflated);
                }
                else throw new FormatException();

                pos += 4 + bodyLen;
                handle(line);
            }

            if (pos > 0)
            {
                int remaining = rxCount - pos;
                if (remaining > 0) Buffer.BlockCopy(rxBuffer, pos, rxBuffer, 0, remaining);
                rxCount = remaining;
            }
        }
    }

    public void Host(string pin, IPAddress bind = null)
    {
        listener = new TcpListener(bind ?? IPAddress.Any, Port);
        listener.Start();
        Me = 1;
        code = pin;
    }

    public void Join(string ip, string pin)
    {
        address = IPAddress.Parse(ip);
        code = pin;
        Connect();
    }

    public void OpenSteam(ISteamLink transport, string key)
    {
        steam = transport;
        code = key;
        if (Hosting) Me = 1;
        else Connect();
    }

    void Connect()
    {
        hello = false;
        lastSent = DateTime.MinValue;
        lastPointer = "";
        if (Steam) peers.Add(new Peer(steam.Connect()));
        else
        {
            var link = new TcpChannel(new TcpClient(), true);
            try
            {
                link.Connecting = link.Client.ConnectAsync(address, Port);
                peers.Add(new Peer(link));
            }
            catch { link.Dispose(); throw; }
        }
    }

    // A broken link must never throw through the game's native input code.
    void Send(string line)
    {
        if (!Connected || Hosting) return;
        try
        {
            peers[0].Link.Send(line);
            lastSent = DateTime.UtcNow;
        }
        catch (Exception e) when (NetworkError(e)) { Retry(); }
    }

    public void ConfirmSave(RunAwards a) => Send($"saved|{a.Run}|{a.Points}");
    public void Pick(string[] words, string[] mastered = null, string talents = null) =>
        Send($"pick|{Room.Selection}|" + (words == null ? "-" : string.Join(",", words)) + "|" + string.Join(",", mastered ?? Array.Empty<string>()) +
            (string.IsNullOrEmpty(talents) ? "" : "|" + talents));
    public void ConfirmLoaded(int run) => Send("loaded|" + run);

    public string Pointer { get; set; } = ".";

    public void Vote(int option)
    {
        if (!Connected || Room.Team == null) return;
        string message = $"vote|{Room.Team.Run}|{Room.Team.Ballot}|{option}";
        if (Hosting) Room.Command(1, message);
        else Send(message);
    }

    public void CancelWave(int run = 0, int wave = 0, int timerId = 0)
    {
        if (!Connected) return;
        string message = run == 0 && wave == 0 && timerId == 0
            ? "!cancel_wave" : $"!cancel_wave|{run}|{wave}|{timerId}";
        if (Hosting) Room.Command(1, message);
        else Send(message);
    }

    public void PickDraft(int option)
    {
        if (!Connected) return;
        string message = "!draft," + option;
        if (Hosting) Room.Command(1, message);
        else Send(message);
    }

    public void ClaimSlot(int buildingId)
    {
        if (!Connected) return;
        string message = "!slot," + buildingId;
        if (Hosting) Room.Command(1, message);
        else Send(message);
    }

    public void SetTarget(int buildingId, int mode)
    {
        if (!Connected) return;
        string message = $"!target,{buildingId},{mode}";
        if (Hosting) Room.Command(1, message);
        else Send(message);
    }

    public void Command(string action)
    {
        if (!Connected) return;
        var line = Room.Seats[Me].Revision + "|" + action;
        if (Hosting) Room.Command(1, line);
        else Send(line);
    }

    static bool NetworkError(Exception e) => e is IOException || e is SocketException ||
        e is TimeoutException || e is ObjectDisposedException;

    public void Retry(bool now = false)
    {
        if (Me <= 1) return;
        foreach (var p in peers) p.Dispose();
        peers.Clear();
        Reconnecting = true;
        int delay = Math.Min(15, 2 << Math.Min(handshakeFailures, 3));
        retry = DateTime.UtcNow.AddSeconds(now ? 0 : delay);
    }

    void ClientTick()
    {
        if (peers.Count == 0)
        {
            if (DateTime.UtcNow < retry) return;
            Connect();
        }
        var peer = peers[0];
        if (!hello && peer.Link.Ready)
        {
            peer.Link.Send("SK10|" + code + "|" + secret + "|" + (Me == 0 ? "" : Room.Session));
            hello = true;
            lastSent = DateTime.UtcNow;
            Trace?.Invoke("Room handshake sent.");
        }
        peer.Receive(line =>
        {
            // An award acknowledgement can fail and dispose this peer mid-batch.
            if (peers.Count == 0 || peers[0] != peer) return;
            int? previousRun = Room.State?.Run;
            int id = Room.Read(line, deferAwards: true);
            if (peer.Id == 0) Trace?.Invoke("Received first room snapshot as P" + id + ".");
            if (Room.State != null && Room.State.Run != previousRun)
                Trace?.Invoke("Received board for run " + Room.State.Run + " as P" + id + ".");
            if (Reconnecting) Rejoins++;
            Reconnecting = false;
            peer.Id = Me = id;
            handshakeFailures = 0;
            if (Room.Awards != null) Room.OnAwards?.Invoke(Room.Awards);
        });
        if (hello && Connected)
        {
            string pointer = Pointer ?? ".";
            if (pointer != lastPointer || (DateTime.UtcNow - lastSent).TotalSeconds >= 1.0)
            {
                peer.Link.Send(pointer);
                lastPointer = pointer;
                lastSent = DateTime.UtcNow;
            }
        }
    }

    int Admit(Peer peer, string line)
    {
        var f = line.Split('|');
        if (f.Length != 4 || f[0] != "SK10" || f[1] != code || !Guid.TryParseExact(f[2], "N", out _) ||
            (f[3] != "" && f[3] != Room.Session)) return 0;
        // Steam identifies the connection. Never trust a Steam ID in a packet.
        if (Steam && peer.Link.Account == 0) return 0;
        return Room.Join(Steam ? "steam:" + peer.Link.Account : "lan:" + f[2]);
    }

    public void Tick()
    {
        if (!Hosting)
        {
            try { ClientTick(); }
            catch (Exception e) when (Me > 1 && NetworkError(e))
            {
                if (Reconnecting && ++handshakeFailures >= MaxHandshakeFailures)
                    throw new IOException("Could not rejoin the room. The session may have expired. Request a new invite or room code.", e);
                Trace?.Invoke("Lost connection to room. Retrying. " + e.Message);
                Retry();
            }
            return;
        }
        IChannel incoming = Steam ? steam.Accept() :
            listener.Pending() ? new TcpChannel(listener.AcceptTcpClient()) : null;
        if (incoming != null)
        {
            if (peers.Count >= Room.MaxPlayers + 2) incoming.Dispose();
            else peers.Add(new Peer(incoming));
        }
        for (int i = peers.Count - 1; i >= 0; i--)
        {
            if (i >= peers.Count) continue;
            var peer = peers[i];
            try
            {
                peer.Receive(line =>
                {
                    if (peer.Id != 0)
                    {
                        var seat = Room.Seats[peer.Id];
                        int previous = seat.LoadedRun;
                        bool picked = seat.Picked;
                        Room.Command(peer.Id, line);
                        if (picked != seat.Picked)
                            Trace?.Invoke($"P{peer.Id} {(seat.Picked ? "confirmed" : "reopened")} tower selection for {Room.Preview}.");
                        if (seat.LoadedRun != previous)
                            Trace?.Invoke("P" + peer.Id + " loaded run " + seat.LoadedRun + ".");
                    }
                    else if ((peer.Id = Admit(peer, line)) == 0)
                        throw new FormatException("Room handshake refused.");
                    else
                    {
                        // Supersede any stale connection still holding the same authenticated seat.
                        for (int j = peers.Count - 1; j >= 0; j--)
                        {
                            if (peers[j] == peer || peers[j].Id != peer.Id) continue;
                            peers[j].Dispose();
                            peers.RemoveAt(j);
                            if (j < i) i--;
                        }
                        Trace?.Invoke("Room handshake accepted for P" + peer.Id + ".");
                    }
                });
                if (peer.Id != 0) peer.SendSnapshot(Room.Snapshot(peer.Id));
            }
            catch (Exception error)
            {
                string reason = NetworkError(error) ? error.Message : error.GetType().Name;
                Trace?.Invoke((peer.Id == 0 ? "Handshake failed" : "Lost P" + peer.Id) +
                    " (locked=" + Room.Locked + ", seats=" + Room.Seats.Count + "). " + reason);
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
        steam?.Dispose();
    }
}
