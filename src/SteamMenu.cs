using System;
using System.Collections.Generic;
using Steamworks;
using SticksAndStones.Meta;
using SticksAndStones.Net;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    Callback<GameRichPresenceJoinRequested_t> joinRequest;
    Callback<NewUrlLaunchParameters_t> launchRequest;
    string inviteKey;
    (ulong host, string key) pendingInvite;
    bool lanForm, friends;
    Vector2 friendScroll;
    int observedRejoins;
    string invitedIdentity;
    float refreshFriends;
    readonly List<(CSteamID id, string name)> onlineFriends = new List<(CSteamID, string)>();
    const string InviteSent = "Invitation sent. Wait for your friend to appear in the room before choosing a level.";
    static bool InSteamTutorial => FirstTimeExperienceUI.Active && !FirstTimeExperienceUI.TutorialDone;

    void DisposeInvites()
    {
        joinRequest?.Dispose();
        joinRequest = null;
        launchRequest?.Dispose();
        launchRequest = null;
    }

    void ReadSteamLaunch()
    {
        if (SteamApps.GetLaunchCommandLine(out string cmd, 2048) > 0) QueueInvite(cmd, 0);
    }

    void SteamUpdate()
    {
        if (!SteamService.Ready || quitting) return;
        if (joinRequest == null)
        {
            joinRequest = Callback<GameRichPresenceJoinRequested_t>.Create(e =>
                QueueInvite(e.m_rgchConnect, e.m_steamIDFriend.m_SteamID));
            launchRequest = Callback<NewUrlLaunchParameters_t>.Create(_ => ReadSteamLaunch());
            QueueInvite(Environment.CommandLine, 0);
            if (pendingInvite.host == 0) ReadSteamLaunch();
        }
        if (lan != null)
        {
            pendingInvite = default;
            if (status == InviteSent)
                foreach (var seat in lan.Room.Seats.Values)
                    if (seat.Connected && seat.Identity == invitedIdentity) { status = ""; break; }
            return;
        }
        if (pendingInvite.host == 0 || IntroCinematic.Active || InSteamTutorial || LevelContext.InLevel) return;
        var (user, key) = pendingInvite;
        pendingInvite = default;
        if (SteamFriends.GetFriendRelationship(new CSteamID(user)) != EFriendRelationship.k_EFriendRelationshipFriend)
        {
            visible = true;
            status = "Only Steam friends can join a Steam room.";
            return;
        }
        OpenSteam(user, key);
    }

    void QueueInvite(string text, ulong sender)
    {
        if (!SteamInvite.Parse(text, out ulong user, out string key) || user == SteamService.SteamId64 ||
            (sender != 0 && sender != user) || !new CSteamID(user).IsValid())
        {
            if (sender != 0)
            {
                Logger.LogWarning("Ignored invalid or incompatible Steam invitation.");
                if (lan == null)
                {
                    visible = true;
                    status = "Incompatible invitation. Update both players to Shared Kingdom 0.9.10.";
                }
            }
            return;
        }
        if (lan != null || (LevelContext.InLevel && !IntroCinematic.Active && !InSteamTutorial))
        {
            if (lan?.Steam == true && !lan.Hosting && key == inviteKey)
            {
                if (lan.Reconnecting) lan.Retry(true);
                return;
            }
            Logger.LogInfo("Steam invitation received while already in a room or level.");
            if (LevelContext.InLevel) Toast("Leave the current room or level before accepting a new invite.");
            else { visible = true; status = "Leave this room before accepting a new invite."; }
            return;
        }
        if (pendingInvite.host != 0)
        {
            if (pendingInvite.host != user || pendingInvite.key != key)
                Logger.LogInfo("Ignored another Steam invitation while a join is pending.");
            return;
        }
        Logger.LogInfo("Steam invitation received. Waiting for the main menu.");
        pendingInvite = (user, key);
    }

    void OpenSteam(ulong user, string key)
    {
        inviteKey = key;
        visible = true;
        status = "";
        friends = false;
        lan = new Lan { Trace = message => Logger.LogInfo(message) };
        lan.OpenSteam(new SteamLink(user, lan.Trace), key);
        Logger.LogInfo(user == 0 ? "Steam room listening." : "Connecting to invited Steam room.");
    }

    void SteamInvites()
    {
        if (!SteamService.Ready) { GUILayout.Label("Waiting for Steam…", winLabel); return; }
        string connect = SteamInvite.Format(SteamService.SteamId64, inviteKey);
        if (!friends && SteamUtils.IsOverlayEnabled() && GUILayout.Button("Invite Steam friends", winPrimaryBtn, GUILayout.Height(34)))
            SteamFriends.ActivateGameOverlayInviteDialogConnectString(connect);
        if (GUILayout.Button(friends ? "Back to room" : "Choose a Steam friend", winBtn))
        {
            friends = !friends;
            refreshFriends = 0;
        }
        if (!friends) return;
        if (Time.realtimeSinceStartup >= refreshFriends)
        {
            refreshFriends = Time.realtimeSinceStartup + 1f;
            onlineFriends.Clear();
            const EFriendFlags flags = EFriendFlags.k_EFriendFlagImmediate;
            int count = SteamFriends.GetFriendCount(flags);
            for (int i = 0; i < count; i++)
            {
                var id = SteamFriends.GetFriendByIndex(i, flags);
                if (SteamFriends.GetFriendPersonaState(id) == EPersonaState.k_EPersonaStateOffline) continue;
                onlineFriends.Add((id, SteamFriends.GetFriendPersonaName(id)));
            }
        }
        friendScroll = GUILayout.BeginScrollView(friendScroll, GUILayout.Height(208));
        try
        {
            if (onlineFriends.Count == 0) GUILayout.Label("No friends online.", winLabel);
            for (int i = 0; i < onlineFriends.Count; i++)
            {
                var (id, name) = onlineFriends[i];
                if (!GUILayout.Button("Invite   " + name, winBtn)) continue;
                if (SteamFriends.InviteUserToGame(id, connect))
                {
                    invitedIdentity = "steam:" + id.m_SteamID;
                    status = InviteSent;
                    Logger.LogInfo("Steam invitation sent. Awaiting connection.");
                    friends = false;
                    return;
                }
                status = "Steam couldn't send the invitation.";
            }
        }
        finally { GUILayout.EndScrollView(); }
    }
}
