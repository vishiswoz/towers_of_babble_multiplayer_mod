using System;
using Steamworks;
using SticksAndStones.Meta;
using SticksAndStones.Net;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    Callback<GameRichPresenceJoinRequested_t> joinRequest;
    Callback<NewUrlLaunchParameters_t> launchRequest;
    string inviteKey, pendingKey;
    ulong pendingHost;
    bool lanForm, friends;
    Vector2 friendScroll;
    int observedRejoins;
    string invitedIdentity;
    const string InviteSent="Invitation sent. Wait for your friend to appear in the room before choosing a level.";
    static bool InSteamTutorial=>FirstTimeExperienceUI.Active && !FirstTimeExperienceUI.TutorialDone;

    void DisposeInvites()
    {
        joinRequest?.Dispose();
        joinRequest=null;
        launchRequest?.Dispose();
        launchRequest=null;
    }

    void ReadSteamLaunch()
    {
        if(SteamApps.GetLaunchCommandLine(out string cmd,2048)>0) QueueInvite(cmd,0);
    }

    void SteamUpdate()
    {
        if(!SteamService.Ready || quitting) return;
        if(joinRequest==null)
        {
            joinRequest=Callback<GameRichPresenceJoinRequested_t>.Create(e=>
                QueueInvite(e.m_rgchConnect,e.m_steamIDFriend.m_SteamID));
            launchRequest=Callback<NewUrlLaunchParameters_t>.Create(_=>ReadSteamLaunch());
            QueueInvite(Environment.CommandLine,0);
            if(pendingHost==0) ReadSteamLaunch();
        }
        if(lan!=null)
        {
            if(status==InviteSent)
                foreach(var seat in lan.Room.Seats.Values)
                    if(seat.Connected && seat.Identity==invitedIdentity) { status=""; break; }
            return;
        }
        if(pendingHost==0 || IntroCinematic.Active || InSteamTutorial || LevelContext.InLevel) return;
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
            (sender!=0 && sender!=user) || !new CSteamID(user).IsValid())
        {
            if(sender!=0)
            {
                Logger.LogWarning("Ignored invalid or incompatible Steam invitation.");
                if(lan==null)
                {
                    visible=true;
                    status="Incompatible invitation. Update both players to Shared Kingdom 0.7.1.";
                }
            }
            return;
        }
        if(lan!=null || (LevelContext.InLevel && !IntroCinematic.Active && !InSteamTutorial))
        {
            if(lan?.Steam==true && !lan.Hosting && key==inviteKey)
            {
                if(lan.Reconnecting) lan.Retry(true);
                return;
            }
            Logger.LogInfo("Steam invitation received while already in a room or level.");
            if(LevelContext.InLevel) Toast("Leave the current room or level before accepting a new invite.");
            else { visible=true; status="Leave this room before accepting a new invite."; }
            return;
        }
        Logger.LogInfo("Steam invitation received. Waiting for the main menu.");
        pendingHost=user;
        pendingKey=key;
    }

    void OpenSteam(ulong user,string key)
    {
        inviteKey=key;
        visible=true;
        status="";
        friends=false;
        lan=new Lan { Trace=message=>Logger.LogInfo(message) };
        lan.OpenSteam(new SteamLink(user,lan.Trace),key);
        Logger.LogInfo(user==0?"Steam room listening.":"Connecting to invited Steam room.");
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
                if(SteamFriends.InviteUserToGame(id,connect))
                {
                    invitedIdentity="steam:"+id.m_SteamID;
                    status=InviteSent;
                    Logger.LogInfo("Steam invitation sent. Awaiting connection.");
                    friends=false;
                    return;
                }
                status="Steam couldn't send the invitation.";
            }
            if(shown==0) GUILayout.Label("No friends online.");
        }
        finally { GUILayout.EndScrollView(); }
    }
}
