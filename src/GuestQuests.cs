using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
            if (i == quests.Count) quests.Add(new Quests.Quest());
            var q = quests[i];
            q.kind = (Quests.Kind)Board.Count(r, maxQuestKind);
            q.major = r.ReadBoolean();
            q.progress = r.ReadInt32();
            q.target = r.ReadInt32();
            q.letter = r.ReadChar();
            q.word = r.ReadString();
            q.variant = r.ReadInt32();
            if (q.word.Length == 0) q.word = null;
            q.rewardStat = (Quests.MinorStat)Board.Count(r, 3);
            q.state = (Quests.State)Board.Count(r, 1);
        }
    }
}
