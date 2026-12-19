using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using SticksAndStones.Sim;

namespace SharedKingdom;

// Holds one guest's independent Major + Minor quest list, RNG streams, and
// progression state on the host, while rewards apply to the whole team.
internal sealed class GuestQuests
{
    static readonly FieldInfo qActive = GameBindings.Field(typeof(Quests), "_active");
    static readonly FieldInfo qRng = GameBindings.Field(typeof(Quests), "_rng");
    static readonly FieldInfo qMinorOrder = GameBindings.Field(typeof(Quests), "_minorOrder");
    static readonly FieldInfo qMinorCursor = GameBindings.Field(typeof(Quests), "_minorCursor");
    static readonly FieldInfo qClaimed = GameBindings.Field(typeof(Quests), "_claimed");
    static readonly FieldInfo qMajorCompleted = GameBindings.Field(typeof(Quests), "<MajorCompleted>k__BackingField");
    static readonly FieldInfo qRewardRng = GameBindings.Field(typeof(Quests), "_rewardRng");
    static readonly FieldInfo qCompleted = GameBindings.Field(typeof(Quests), "Completed");
    static readonly FieldInfo mwMembers = AccessTools.Field(typeof(MetaWords), "_membersThisPass");
    static readonly MethodInfo mwSetLongest = AccessTools.Property(typeof(MetaWords), "LongestWord")?.GetSetMethod(true);

    internal static bool Swapping;

    public readonly List<Quests.Quest> Active = new List<Quests.Quest>();
    System.Random rng, rewardRng;
    List<Quests.Kind> minorOrder = new List<Quests.Kind>();
    int minorCursor, claimed;
    public bool MajorCompleted;

    GuestQuests() { }

    public GuestQuests(int seed, int id)
    {
        int s = unchecked(seed ^ (id * 1000003) ^ 0x51554553);
        WithQuests(() => Quests.Init(s), suppressEvents: true);
    }

    void CaptureFromLive()
    {
        var liveActive = (List<Quests.Quest>)qActive.GetValue(null);
        Active.Clear();
        Active.AddRange(liveActive);
        rng = (System.Random)qRng.GetValue(null);
        minorOrder = (List<Quests.Kind>)qMinorOrder.GetValue(null);
        minorCursor = (int)qMinorCursor.GetValue(null);
        claimed = (int)qClaimed.GetValue(null);
        MajorCompleted = (bool)qMajorCompleted.GetValue(null);
        rewardRng = (System.Random)qRewardRng.GetValue(null);
    }

    void PushToLive()
    {
        var liveActive = (List<Quests.Quest>)qActive.GetValue(null);
        liveActive.Clear();
        liveActive.AddRange(Active);
        qRng.SetValue(null, rng);
        qMinorOrder.SetValue(null, minorOrder);
        qMinorCursor.SetValue(null, minorCursor);
        qClaimed.SetValue(null, claimed);
        qMajorCompleted.SetValue(null, MajorCompleted);
        qRewardRng.SetValue(null, rewardRng);
    }

    public void WithQuests(Action action, bool suppressEvents = false)
    {
        var hostSnapshot = new GuestQuests();
        hostSnapshot.CaptureFromLive();
        var savedCompleted = suppressEvents ? qCompleted.GetValue(null) : null;
        bool prevSwap = Swapping;
        Swapping = true;
        PushToLive();
        if (suppressEvents) qCompleted.SetValue(null, null);
        try
        {
            action();
            CaptureFromLive();
        }
        finally
        {
            if (suppressEvents) qCompleted.SetValue(null, savedCompleted);
            hostSnapshot.PushToLive();
            Swapping = prevSwap;
        }
    }

    public static int LongestMetaWordFor(int playerId, Dictionary<string, Building[]> membersByRun,
        Func<Building, int> ownerOf)
    {
        if (membersByRun == null) return 0;
        int longest = 0;
        foreach (var members in membersByRun.Values)
        {
            if (members == null || members.Length <= longest) continue;
            bool owned = true;
            foreach (var b in members)
            {
                if (b == null || ownerOf(b) == playerId) continue;
                owned = false;
                break;
            }
            if (owned) longest = members.Length;
        }
        return longest;
    }

    // Native quest checks read both globals synchronously. Preserve the shared list identity.
    public static void WithOwnerBoard(int playerId, Func<Building, int> ownerOf, Action action)
    {
        var all = Building.All;
        var saved = new List<Building>(all);
        int longest = MetaWords.LongestWord;
        try
        {
            all.RemoveAll(b => b == null || ownerOf(b) != playerId);
            var members = mwMembers?.GetValue(null) as Dictionary<string, Building[]>;
            mwSetLongest?.Invoke(null, new object[] { LongestMetaWordFor(playerId, members, ownerOf) });
            action();
        }
        finally
        {
            all.Clear();
            all.AddRange(saved);
            mwSetLongest?.Invoke(null, new object[] { longest });
        }
    }

    public byte[] Encode()
    {
        using var stream = new MemoryStream(256);
        using var w = new BinaryWriter(stream);
        w.Write(claimed);
        w.Write(MajorCompleted);
        w.Write(Active.Count);
        for (int i = 0; i < Active.Count; i++)
        {
            var q = Active[i];
            w.Write((int)q.kind);
            w.Write(q.major);
            w.Write(q.progress);
            w.Write(q.target);
            w.Write(q.letter);
            w.Write(q.word ?? "");
            w.Write(q.variant);
            w.Write((int)q.rewardStat);
            w.Write((int)q.state);
        }
        return stream.ToArray();
    }

    public static void Apply(byte[] data, int maxQuestKind)
    {
        if (data == null || data.Length == 0) return;
        using var r = new BinaryReader(new MemoryStream(data));
        qClaimed.SetValue(null, r.ReadInt32());
        qMajorCompleted.SetValue(null, r.ReadBoolean());
        var quests = (List<Quests.Quest>)qActive.GetValue(null);
        int count = Board.Count(r, 64);
        while (quests.Count > count) quests.RemoveAt(quests.Count - 1);
        for (int i = 0; i < count; i++)
        {
            var kind = (Quests.Kind)Board.Count(r, maxQuestKind);
            bool major = r.ReadBoolean();
            int progress = r.ReadInt32();
            int target = r.ReadInt32();
            char letter = r.ReadChar();
            string word = r.ReadString();
            int variant = r.ReadInt32();
            if (word.Length == 0) word = null;
            var rewardStat = (Quests.MinorStat)Board.Count(r, 3);
            var state = (Quests.State)Board.Count(r, 1);

            Quests.Quest q;
            if (i == quests.Count)
            {
                q = new Quests.Quest();
                quests.Add(q);
            }
            else
            {
                q = quests[i];
                if (q.kind != kind || q.major != major || q.target != target ||
                    q.letter != letter || q.word != word || q.variant != variant ||
                    q.rewardStat != rewardStat)
                {
                    q = new Quests.Quest();
                    quests[i] = q;
                }
            }

            q.kind = kind;
            q.major = major;
            q.progress = progress;
            q.target = target;
            q.letter = letter;
            q.word = word;
            q.variant = variant;
            q.rewardStat = rewardStat;
            q.state = state;
        }
    }
}
