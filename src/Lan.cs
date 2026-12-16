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
    void Snapshot(string line);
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
    public bool Hosting => listener!=null || steam?.Hosting==true;
    public bool Steam => steam!=null;
    public bool Reconnecting { get; private set; }
    public int Rejoins { get; private set; }
    public bool Connected => Me!=0 && !Reconnecting;
    public Action<string> Trace { get; set; }
    readonly List<Peer> peers=new List<Peer>();
    readonly string secret=Guid.NewGuid().ToString("N");
    TcpListener listener;
    ISteamLink steam;
    IPAddress address;
    string code;
    DateTime retry;
    bool hello;
    public Lan(string resumeKey=null)
    {
        if(resumeKey!=null && Guid.TryParseExact(resumeKey,"N",out _)) secret=resumeKey;
    }
    sealed class Peer : IDisposable
    {
        public readonly IChannel Link;
        public int Id;
        DateTime last=DateTime.UtcNow;
        public Peer(IChannel link) { Link=link; }
        public void Receive(Action<string> handle)
        {
            // Unity may block the main thread during scene loading. Drain any
            // messages queued while loading before declaring the peer idle.
            if(Link.Ready) Link.Receive(line=>{ last=DateTime.UtcNow; handle(line); });
            if((DateTime.UtcNow-last).TotalSeconds>(Id==0?24:30)) throw new TimeoutException("Room timed out");
        }
        public void Dispose()=>Link.Dispose();
    }

    sealed class TcpChannel : IChannel
    {
        public readonly TcpClient Client;
        public ulong Account=>0;
        public Task Connecting;
        public bool Ready
        {
            get
            {
                if(Connecting==null) return true;
                if(!Connecting.IsCompleted) return false;
                Connecting.GetAwaiter().GetResult();
                return true;
            }
        }
        string pending = "";
        readonly byte[] buffer;
        readonly int limit;
        Task writing;
        public TcpChannel(TcpClient client, bool receivesFrames = false)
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
            if (!socket.Poll(0, SelectMode.SelectRead)) return;
            int n = socket.Receive(buffer);
            if (n == 0) throw new IOException("Room closed, full, in progress or wrong code");
            pending += Encoding.ASCII.GetString(buffer, 0, n);
            int end, count = 0;
            while ((end = pending.IndexOf('\n')) >= 0)
            {
                if (++count > 32 || end > limit) throw new FormatException();
                handle(pending.Substring(0, end));
                pending = pending.Substring(end + 1);
            }
            if (pending.Length > limit) throw new FormatException();
        }
    }


    public void Host(string pin,IPAddress bind=null)
    {
        listener=new TcpListener(bind??IPAddress.Any,Port);
        listener.Start();
        Me=1;
        code=pin;
    }

    public void Join(string ip,string pin)
    {
        address=IPAddress.Parse(ip);
        code=pin;
        Connect();
    }

    public void OpenSteam(ISteamLink transport,string key)
    {
        steam=transport;
        code=key;
        if(Hosting) Me=1;
        else Connect();
    }

    void Connect()
    {
        hello=false;
        if(Steam) peers.Add(new Peer(steam.Connect()));
        else
        {
            var link=new TcpChannel(new TcpClient(),true);
            try
            {
                link.Connecting=link.Client.ConnectAsync(address,Port);
                peers.Add(new Peer(link));
            }
            catch { link.Dispose(); throw; }
        }
    }

    // A broken link must never throw through the game's native input code.
    void Send(string line)
    {
        if(!Connected || Hosting) return;
        try { peers[0].Link.Send(line); }
        catch(Exception e) when(NetworkError(e)) { Retry(); }
    }

    public void ConfirmSave(RunAwards a)=>Send($"saved|{a.Run}|{a.Points}");
    public void Pick(string[] words,string[] mastered=null) =>
        Send($"pick|{Room.Selection}|"+(words==null ? "-" : string.Join(",",words))+"|"+string.Join(",",mastered??Array.Empty<string>()));
    public void ConfirmLoaded(int run)=>Send("loaded|"+run);

    public string Pointer { get; set; }=".";

    public void Vote(int option)
    {
        if(!Connected || Room.Team==null) return;
        string message=$"vote|{Room.Team.Run}|{Room.Team.Ballot}|{option}";
        if(Hosting) Room.Command(1,message);
        else Send(message);
    }

    public void Command(string action)
    {
        if(!Connected) return;
        var line=Room.Seats[Me].Revision+"|"+action;
        if(Hosting) Room.Command(1,line);
        else Send(line);
    }

    static bool NetworkError(Exception e)=>e is IOException || e is SocketException ||
        e is TimeoutException || e is ObjectDisposedException;

    public void Retry(bool now=false)
    {
        if(Me<=1) return;
        foreach(var p in peers) p.Dispose();
        peers.Clear();
        Reconnecting=true;
        retry=DateTime.UtcNow.AddSeconds(now?0:2);
    }

    void ClientTick()
    {
        if(peers.Count==0)
        {
            if(DateTime.UtcNow<retry) return;
            Connect();
        }
        var peer=peers[0];
        if(!hello && peer.Link.Ready)
        {
            peer.Link.Send("SK8|"+code+"|"+secret+"|"+(Me==0?"":Room.Session));
            hello=true;
            Trace?.Invoke("Room handshake sent.");
        }
        peer.Receive(line=>
        {
            int? previousRun=Room.State?.Run;
            int id=Room.Read(line);
            if(peer.Id==0) Trace?.Invoke("Received first room snapshot as P"+id+".");
            if(Room.State!=null && Room.State.Run!=previousRun)
                Trace?.Invoke("Received board for run "+Room.State.Run+" as P"+id+".");
            if(Reconnecting) Rejoins++;
            Reconnecting=false;
            peer.Id=Me=id;
        });
        if(hello && Connected) peer.Link.Send(Pointer);
    }

    int Admit(Peer peer,string line)
    {
        var f=line.Split('|');
        if(f.Length!=4 || f[0]!="SK8" || f[1]!=code || !Guid.TryParseExact(f[2],"N",out _) ||
            (f[3]!="" && f[3]!=Room.Session)) return 0;
        // Steam identifies the connection. Never trust a Steam ID in a packet.
        if(Steam && peer.Link.Account==0) return 0;
        return Room.Join(Steam ? "steam:"+peer.Link.Account : "lan:"+f[2]);
    }

    public void Tick()
    {
        if(!Hosting)
        {
            try { ClientTick(); }
            catch(Exception e) when(Me>1 && NetworkError(e))
            {
                Trace?.Invoke("Lost connection to room. Retrying. "+e.Message);
                Retry();
            }
            return;
        }
        IChannel incoming=Steam ? steam.Accept() :
            listener.Pending() ? new TcpChannel(listener.AcceptTcpClient()) : null;
        if(incoming!=null)
        {
            if(peers.Count>=Room.MaxPlayers+2) incoming.Dispose();
            else peers.Add(new Peer(incoming));
        }
        for(int i=peers.Count-1;i>=0;i--)
        {
            var peer=peers[i];
            try
            {
                peer.Receive(line=>
                {
                    if(peer.Id!=0)
                    {
                        var seat=Room.Seats[peer.Id];
                        int previous=seat.LoadedRun;
                        bool picked=seat.Picked;
                        Room.Command(peer.Id,line);
                        if(picked!=seat.Picked)
                            Trace?.Invoke($"P{peer.Id} {(seat.Picked ? "confirmed" : "reopened")} tower selection for {Room.Preview}.");
                        if(seat.LoadedRun!=previous)
                            Trace?.Invoke("P"+peer.Id+" loaded run "+seat.LoadedRun+".");
                    }
                    else if((peer.Id=Admit(peer,line))==0)
                        throw new FormatException("Room handshake refused.");
                    else Trace?.Invoke("Room handshake accepted for P"+peer.Id+".");
                });
                if(peer.Id!=0) peer.Link.Snapshot(Room.Snapshot(peer.Id));
            }
            catch(Exception error)
            {
                string reason=NetworkError(error) ? error.Message : error.GetType().Name;
                Trace?.Invoke((peer.Id==0 ? "Handshake failed" : "Lost P"+peer.Id)+
                    " (locked="+Room.Locked+", seats="+Room.Seats.Count+"). "+reason);
                Room.Leave(peer.Id);
                peer.Dispose();
                peers.RemoveAt(i);
            }
        }
    }

    public void Dispose()
    {
        listener?.Stop();
        foreach(var peer in peers) peer.Dispose();
        peers.Clear();
        steam?.Dispose();
    }
}
