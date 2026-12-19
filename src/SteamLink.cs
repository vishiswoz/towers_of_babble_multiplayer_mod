using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Steamworks;
using State=Steamworks.ESteamNetworkingConnectionState;
using Net=Steamworks.SteamNetworkingSockets;

namespace SharedKingdom;

// Only connections on our virtual port belong to the mod. SteamService owns
// Steam initialization and runs callbacks for both the game and the plugin.
internal sealed class SteamLink : ISteamLink
{
    const int Port=614;
    readonly ulong host;
    readonly Action<string> trace;
    readonly Queue<SteamChannel> incoming=new Queue<SteamChannel>();
    HSteamListenSocket listener;
    Callback<SteamNetConnectionStatusChangedCallback_t> changed;
    public bool Hosting=>host==0;

    static SteamNetworkingConfigValue_t Option(ESteamNetworkingConfigValue setting,int value)
        =>new SteamNetworkingConfigValue_t {m_eValue=setting,
            m_eDataType=ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32,
            m_val=new SteamNetworkingConfigValue_t.OptionValue {m_int32=value}};

    static readonly SteamNetworkingConfigValue_t[] options={
        Option(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize,2*1024*1024),
        Option(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_P2P_Transport_ICE_Enable,0)
    };

    public SteamLink(ulong remote=0,Action<string> trace=null)
    {
        host=remote;
        this.trace=trace;
        SteamNetworkingUtils.InitRelayNetworkAccess();
        if(!Hosting) return;
        listener=Net.CreateListenSocketP2P(Port,options.Length,options);
        if(listener==HSteamListenSocket.Invalid) throw new IOException("Steam room unavailable. Check Steam and retry.");
        changed=Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnConnection);
    }

    void OnConnection(SteamNetConnectionStatusChangedCallback_t e)
    {
        if(e.m_info.m_hListenSocket!=listener || e.m_info.m_eState!=State.k_ESteamNetworkingConnectionState_Connecting) return;
        var user=e.m_info.m_identityRemote.GetSteamID();
        if(incoming.Count>=6 || !user.IsValid() ||
            SteamFriends.GetFriendRelationship(user)!=EFriendRelationship.k_EFriendRelationshipFriend ||
            Net.AcceptConnection(e.m_hConn)!=EResult.k_EResultOK)
        {
            trace?.Invoke("Steam rejected incoming connection during friend or socket checks.");
            Net.CloseConnection(e.m_hConn,1000,"Invite unavailable",false);
            return;
        }
        trace?.Invoke("Steam connection accepted. Awaiting room handshake.");
        incoming.Enqueue(new SteamChannel(e.m_hConn,user.m_SteamID,false));
    }
    public IChannel Accept()=>incoming.Count>0 ? incoming.Dequeue() : null;

    public IChannel Connect()
    {
        var peer=new SteamNetworkingIdentity();
        peer.SetSteamID64(host);
        var socket=Net.ConnectP2P(ref peer,Port,options.Length,options);
        if(socket==HSteamNetConnection.Invalid) throw new IOException("Steam connection unavailable.");
        return new SteamChannel(socket,host,true);
    }
    public void Dispose()
    {
        changed?.Dispose();
        while(incoming.Count>0) incoming.Dequeue().Dispose();
        if(listener!=HSteamListenSocket.Invalid) Net.CloseListenSocket(listener);
        listener=HSteamListenSocket.Invalid;
    }
}

internal sealed class SteamChannel : IChannel
{
    readonly HSteamNetConnection socket;
    readonly IntPtr[] messages=new IntPtr[16];
    readonly SteamWire wire;
    readonly bool guest;
    readonly byte[] receiveBuf = new byte[SteamWire.Chunk + 1];
    public ulong Account { get; }
    public SteamChannel(HSteamNetConnection socket,ulong account,bool guest)
    {
        this.socket=socket;
        Account=account;
        this.guest=guest;
        wire=new SteamWire(guest);
    }

    public bool Ready
    {
        get
        {
            if(!Net.GetConnectionInfo(socket,out var info)) throw new IOException("Steam connection lost.");
            switch(info.m_eState)
            {
                case State.k_ESteamNetworkingConnectionState_Connected: return true;
                case State.k_ESteamNetworkingConnectionState_Connecting:
                case State.k_ESteamNetworkingConnectionState_FindingRoute: return false;
                default: throw new IOException("Steam room closed or unavailable (reason "+info.m_eEndReason+").");
            }
        }
    }
    public bool Snapshot(string line)
    {
        var status=new SteamNetConnectionRealTimeStatus_t();
        var lane=new SteamNetConnectionRealTimeLaneStatus_t();
        if(Net.GetConnectionRealTimeStatus(socket,ref status,0,ref lane)!=EResult.k_EResultOK)
            throw new IOException("Steam connection lost.");
        // Skip obsolete updates when a slower connection is still sending.
        if(status.m_cbPendingReliable!=0) return false;
        Send(line);
        return true;
    }
    public void Send(string line)=>SteamWire.Encode(line,SendPacket);

    void SendPacket(byte[] data)
    {
        var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
        try
        {
            var result=Net.SendMessageToConnection(socket,pin.AddrOfPinnedObject(),(uint)data.Length,
                Constants.k_nSteamNetworkingSend_ReliableNoNagle,out _);
            if(result!=EResult.k_EResultOK) throw new IOException("Steam send failed ("+result+").");
        }
        finally { pin.Free(); }
    }

    public void Receive(Action<string> handle)
    {
        int maxLen = (guest ? SteamWire.Chunk : 1024) + 1;
        for (int batch = 0; batch < 8; batch++)
        {
            int n = Net.ReceiveMessagesOnConnection(socket, messages, messages.Length);
            if (n < 0) throw new IOException("Steam receive failed.");
            if (n == 0) break;
            try
            {
                for (int i = 0; i < n; i++)
                {
                    var msg = SteamNetworkingMessage_t.FromIntPtr(messages[i]);
                    if (msg.m_cbSize < 2 || msg.m_cbSize > maxLen) throw new InvalidDataException();
                    Marshal.Copy(msg.m_pData, receiveBuf, 0, msg.m_cbSize);
                    wire.Accept(receiveBuf, 0, msg.m_cbSize, handle);
                }
            }
            finally
            {
                for (int i = 0; i < n; i++) SteamNetworkingMessage_t.Release(messages[i]);
            }
            if (n < messages.Length) break;
        }
    }
    public void Dispose()=>Net.CloseConnection(socket,1000,"Room closed",false);
}
