using System;
using Steamworks;
using SticksAndStones.Meta;
using SticksAndStones.Net;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    Callback<GameRichPresenceJoinRequested_t> joinRequest;
    string inviteKey, pendingKey;
    ulong pendingHost;
    bool lanForm, friends;
    Vector2 friendScroll;
    int observedRejoins;

    void SteamUpdate()
    {
        if(!SteamService.Ready || quitting) return;
        if(joinRequest==null)
        {
            joinRequest=Callback<GameRichPresenceJoinRequested_t>.Create(e=>
                QueueInvite(e.m_rgchConnect,e.m_steamIDFriend.m_SteamID));
            QueueInvite(Environment.CommandLine,0);
            if(pendingHost==0 && SteamApps.GetLaunchCommandLine(out string cmd,2048)>0)
                QueueInvite(cmd,0);
        }
        if(pendingHost==0 || IntroCinematic.Active || LevelContext.InLevel || lan!=null) return;
        ulong user=pendingHost;
        pendingHost=0;
        if(SteamFriends.GetFriendRelationship(new CSteamID(user))!=EFriendRelationship.k_EFriendRelationshipFriend)
        {
            visible=true;
            status="Only Steam friends can join a Steam room.";
            return;
        }
        OpenSteam(user,pendingKey);
    }

    void QueueInvite(string text,ulong sender)
    {
        if(!SteamInvite.Parse(text,out ulong user,out string key) || user==SteamService.SteamId64 ||
            (sender!=0 && sender!=user) || !new CSteamID(user).IsValid()) return;
        if(lan!=null || (LevelContext.InLevel && !IntroCinematic.Active))
        {
            if(lan?.Reconnecting==true && lan.Steam && key==inviteKey) lan.Retry(true);
            else Toast("Leave the current room or level before accepting a new invite.");
            return;
        }
        pendingHost=user;
        pendingKey=key;
    }

    void OpenSteam(ulong user,string key)
    {
        inviteKey=key;
        visible=true;
        status="";
        friends=false;
        lan=new Lan();
        lan.OpenSteam(new SteamLink(user),key);
    }

    void SteamInvites()
    {
        if(!SteamService.Ready) { GUILayout.Label("Waiting for Steam…"); return; }
        string connect=SteamInvite.Format(SteamService.SteamId64,inviteKey);
        if(!friends && SteamUtils.IsOverlayEnabled() && GUILayout.Button("Invite Steam friends",GUILayout.Height(34)))
            SteamFriends.ActivateGameOverlayInviteDialogConnectString(connect);
        if(GUILayout.Button(friends?"Back to room":"Choose a Steam friend")) friends=!friends;
        if(!friends) return;
        const EFriendFlags flags=EFriendFlags.k_EFriendFlagImmediate;
        int count=SteamFriends.GetFriendCount(flags);
        friendScroll=GUILayout.BeginScrollView(friendScroll,GUILayout.Height(208));
        try
        {
            int shown=0;
            for(int i=0;i<count;i++)
            {
                var id=SteamFriends.GetFriendByIndex(i,flags);
                if(SteamFriends.GetFriendPersonaState(id)==EPersonaState.k_EPersonaStateOffline) continue;
                shown++;
                if(!GUILayout.Button("Invite   "+SteamFriends.GetFriendPersonaName(id))) continue;
                status=SteamFriends.InviteUserToGame(id,connect)?"Steam invitation sent.":"Steam couldn't send the invitation.";
            }
            if(shown==0) GUILayout.Label("No friends online.");
        }
        finally { GUILayout.EndScrollView(); }
    }
}
