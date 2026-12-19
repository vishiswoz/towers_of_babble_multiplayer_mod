using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using SticksAndStones.Game;
using SticksAndStones.Sim;

namespace SharedKingdom;

// Holds one guest's independent Relic, Ore/Crystal card, and Quest draft state
// and RNG streams on the host, and applies decoded drafts onto a guest's native UI.
internal sealed class GuestDraft
{
    static readonly FieldInfo relDraftOpen = GameBindings.Field(typeof(Relics), "<DraftOpen>k__BackingField");
    static readonly FieldInfo relOffer = GameBindings.Field(typeof(Relics), "Offer");
    static readonly FieldInfo relReroll = GameBindings.Field(typeof(Relics), "_rerolledThisDraft");
    static readonly FieldInfo relRng = GameBindings.Field(typeof(Relics), "_draftRng");

    static readonly AccessTools.FieldRef<GameController, bool> gcCardCrystal = AccessTools.FieldRefAccess<GameController, bool>("_cardCrystal");
    static readonly AccessTools.FieldRef<GameController, float> gcCardBudget = AccessTools.FieldRefAccess<GameController, float>("_cardBudget");
    static readonly FieldInfo gcCardRng = GameBindings.Field(typeof(GameController), "_cardRng");
    static readonly AccessTools.FieldRef<GameController, bool> gcQuestChoiceOpen = AccessTools.FieldRefAccess<GameController, bool>("_questChoiceOpen");
    static readonly AccessTools.FieldRef<GameController, Quests.Quest> gcQuestChoiceFor = AccessTools.FieldRefAccess<GameController, Quests.Quest>("_questChoiceFor");
    static readonly AccessTools.FieldRef<GameController, bool> gcQuestCardsOpen = AccessTools.FieldRefAccess<GameController, bool>("_questCardsOpen");
    static readonly AccessTools.FieldRef<GameController, Quests.Quest> gcQuestCardsFor = AccessTools.FieldRefAccess<GameController, Quests.Quest>("_questCardsFor");

    static readonly Func<GameController, char[]> gcCardLetter = GameBindings.MakeGetter<GameController, char[]>("_cardLetter");
    static readonly Func<GameController, int[]> gcCardTier = GameBindings.MakeGetter<GameController, int[]>("_cardTier");
    static readonly Func<GameController, bool[]> gcCardUpgrade = GameBindings.MakeGetter<GameController, bool[]>("_cardUpgrade");
    static readonly Func<GameController, float[]> gcCardOld = GameBindings.MakeGetter<GameController, float[]>("_cardOld");
    static readonly Func<GameController, object> gcCardDiscarded = GameBindings.MakeGetter<GameController, object>("_cardDiscarded");
    static readonly Func<GameController, Array> gcQcType = GameBindings.MakeGetter<GameController, Array>("_qcType");
    static readonly Func<GameController, bool[]> gcQcRerolled = GameBindings.MakeGetter<GameController, bool[]>("_qcRerolled");

    static readonly Type buffEnumType = GameBindings.Field(typeof(GameController), "_cardType").FieldType.GetElementType();
    static readonly MethodInfo discardedClear = GameBindings.Field(typeof(GameController), "_cardDiscarded").FieldType.GetMethod("Clear");
    static readonly MethodInfo discardedAdd = GameBindings.Field(typeof(GameController), "_cardDiscarded").FieldType.GetMethod("Add");

    public bool RelicOpen;
    bool relicRerolled;
    readonly RelicDef[] relicOffer = new RelicDef[3];
    System.Random relicRng;

    public bool CardOpen;
    bool cardCrystal;
    int cardCount;
    float cardBudget;
    readonly int[] cardType = new int[3];
    readonly float[] cardValue = new float[3];
    readonly char[] cardLetter = new char[3];
    readonly bool[] cardRerolled = new bool[3];
    readonly int[] cardTier = new int[3];
    readonly bool[] cardUpgrade = new bool[3];
    readonly float[] cardOld = new float[3];
    readonly List<object> cardDiscarded = new List<object>();
    System.Random cardRng;

    public bool QuestChoiceOpen, QuestCardsOpen;
    Quests.Quest questChoiceFor, questCardsFor;
    readonly int[] qcType = new int[3];
    readonly float[] qcValue = new float[3];
    readonly bool[] qcRerolled = new bool[3];

    internal static GuestDraft SavedHost { get; private set; }
    public int QueuedRelics;
    public int PurchaseRelicCredits;
    public RelicDef[] RelicOffer => relicOffer;
    public bool AnyOpen => RelicOpen || CardOpen || QuestChoiceOpen || QuestCardsOpen;
    public bool CardCrystal => cardCrystal;
    public int CardCount => cardCount;

    public GuestDraft(int seed, int id)
    {
        int s = unchecked(seed ^ (id * 1000003) ^ 0x44524146);
        relicRng = new System.Random(s);
        cardRng = new System.Random(unchecked(s ^ 0x27D4EB2D));
    }

    static void CopyEnumArrayToInts(Array src, int[] dst)
    {
        int n = Math.Min(src.Length, dst.Length);
        for (int i = 0; i < n; i++) dst[i] = Convert.ToInt32(src.GetValue(i));
    }

    static void CopyIntsToEnumArray(int[] src, Array dst)
    {
        int n = Math.Min(src.Length, dst.Length);
        for (int i = 0; i < n; i++) dst.SetValue(Enum.ToObject(buffEnumType, src[i]), i);
    }

    static void SaveDiscarded(object setObj, List<object> dst)
    {
        dst.Clear();
        if (setObj is IEnumerable seq)
            foreach (var item in seq) dst.Add(item);
    }

    static void LoadDiscarded(List<object> src, object setObj)
    {
        discardedClear.Invoke(setObj, null);
        for (int i = 0; i < src.Count; i++)
            discardedAdd.Invoke(setObj, new[] { src[i] });
    }

    void CaptureFromLive(GameController game)
    {
        RelicOpen = (bool)relDraftOpen.GetValue(null);
        relicRerolled = (bool)relReroll.GetValue(null);
        relicRng = (System.Random)relRng.GetValue(null);
        var liveOffer = (RelicDef[])relOffer.GetValue(null);
        Array.Copy(liveOffer, relicOffer, Math.Min(liveOffer.Length, relicOffer.Length));

        CardOpen = GameBindings.GcCardOpen(game);
        cardCrystal = gcCardCrystal(game);
        cardCount = GameBindings.GcCardCount(game);
        cardBudget = gcCardBudget(game);
        cardRng = (System.Random)gcCardRng.GetValue(null);
        CopyEnumArrayToInts(GameBindings.GcCardType(game), cardType);
        Array.Copy(GameBindings.GcCardValue(game), cardValue, 3);
        Array.Copy(gcCardLetter(game), cardLetter, 3);
        Array.Copy(GameBindings.GcCardRerolled(game), cardRerolled, 3);
        Array.Copy(gcCardTier(game), cardTier, 3);
        Array.Copy(gcCardUpgrade(game), cardUpgrade, 3);
        Array.Copy(gcCardOld(game), cardOld, 3);
        SaveDiscarded(gcCardDiscarded(game), cardDiscarded);

        QuestChoiceOpen = gcQuestChoiceOpen(game);
        questChoiceFor = gcQuestChoiceFor(game);
        QuestCardsOpen = gcQuestCardsOpen(game);
        questCardsFor = gcQuestCardsFor(game);
        CopyEnumArrayToInts(gcQcType(game), qcType);
        Array.Copy(GameBindings.GcQcValue(game), qcValue, 3);
        Array.Copy(gcQcRerolled(game), qcRerolled, 3);
    }

    void PushToLive(GameController game)
    {
        relDraftOpen.SetValue(null, RelicOpen);
        relReroll.SetValue(null, relicRerolled);
        relRng.SetValue(null, relicRng);
        var liveOffer = (RelicDef[])relOffer.GetValue(null);
        Array.Copy(relicOffer, liveOffer, Math.Min(relicOffer.Length, liveOffer.Length));

        GameBindings.GcCardOpen(game) = CardOpen;
        gcCardCrystal(game) = cardCrystal;
        GameBindings.GcCardCount(game) = cardCount;
        gcCardBudget(game) = cardBudget;
        gcCardRng.SetValue(null, cardRng);
        CopyIntsToEnumArray(cardType, GameBindings.GcCardType(game));
        Array.Copy(cardValue, GameBindings.GcCardValue(game), 3);
        Array.Copy(cardLetter, gcCardLetter(game), 3);
        Array.Copy(cardRerolled, GameBindings.GcCardRerolled(game), 3);
        Array.Copy(cardTier, gcCardTier(game), 3);
        Array.Copy(cardUpgrade, gcCardUpgrade(game), 3);
        Array.Copy(cardOld, gcCardOld(game), 3);
        LoadDiscarded(cardDiscarded, gcCardDiscarded(game));

        gcQuestChoiceOpen(game) = QuestChoiceOpen;
        gcQuestChoiceFor(game) = questChoiceFor;
        gcQuestCardsOpen(game) = QuestCardsOpen;
        gcQuestCardsFor(game) = questCardsFor;
        CopyIntsToEnumArray(qcType, gcQcType(game));
        Array.Copy(qcValue, GameBindings.GcQcValue(game), 3);
        Array.Copy(qcRerolled, gcQcRerolled(game), 3);
    }

    public void WithDraft(GameController game, Action action)
    {
        var hostSnapshot = new GuestDraft(0, 0);
        hostSnapshot.CaptureFromLive(game);
        var prevHost = SavedHost;
        SavedHost = prevHost ?? hostSnapshot;
        PushToLive(game);
        try
        {
            action();
            CaptureFromLive(game);
        }
        finally
        {
            SavedHost = prevHost;
            hostSnapshot.PushToLive(game);
        }
    }

    static int QuestIndex(Quests.Quest q)
    {
        if (q == null) return -1;
        for (int i = 0; i < Quests.All.Count; i++)
            if (ReferenceEquals(Quests.All[i], q)) return i;
        return -1;
    }

    public byte[] Encode()
    {
        if (!AnyOpen) return Array.Empty<byte>();
        using var stream = new MemoryStream(128);
        using var w = new BinaryWriter(stream);
        byte mask = (byte)((RelicOpen ? 1 : 0) | (CardOpen ? 2 : 0) | (QuestChoiceOpen ? 4 : 0) | (QuestCardsOpen ? 8 : 0));
        w.Write(mask);
        if (RelicOpen)
        {
            w.Write(relicRerolled);
            for (int i = 0; i < 3; i++) w.Write(relicOffer[i]?.id ?? "");
        }
        if (CardOpen)
        {
            w.Write(cardCrystal);
            w.Write(cardCount);
            w.Write(cardBudget);
            for (int i = 0; i < 3; i++)
            {
                w.Write(cardType[i]);
                w.Write(cardValue[i]);
                w.Write(cardLetter[i]);
                w.Write(cardRerolled[i]);
                w.Write(cardTier[i]);
                w.Write(cardUpgrade[i]);
                w.Write(cardOld[i]);
            }
        }
        if (QuestChoiceOpen) w.Write(QuestIndex(questChoiceFor));
        if (QuestCardsOpen)
        {
            w.Write(QuestIndex(questCardsFor));
            for (int i = 0; i < 3; i++)
            {
                w.Write(qcType[i]);
                w.Write(qcValue[i]);
                w.Write(qcRerolled[i]);
            }
        }
        return stream.ToArray();
    }

    public static void Apply(GameController game, byte[] data, Func<string, RelicDef> findRelic)
    {
        if (data == null || data.Length == 0)
        {
            relDraftOpen.SetValue(null, false);
            GameBindings.GcCardOpen(game) = false;
            gcQuestChoiceOpen(game) = false;
            gcQuestCardsOpen(game) = false;
            return;
        }
        using var r = new BinaryReader(new MemoryStream(data));
        byte mask = r.ReadByte();

        bool relOpen = (mask & 1) != 0;
        relDraftOpen.SetValue(null, relOpen);
        if (relOpen)
        {
            relReroll.SetValue(null, r.ReadBoolean());
            var liveOffer = (RelicDef[])relOffer.GetValue(null);
            for (int i = 0; i < 3; i++)
            {
                string id = r.ReadString();
                liveOffer[i] = id.Length == 0 ? null : findRelic(id);
            }
        }

        bool cOpen = (mask & 2) != 0;
        GameBindings.GcCardOpen(game) = cOpen;
        if (cOpen)
        {
            gcCardCrystal(game) = r.ReadBoolean();
            GameBindings.GcCardCount(game) = Board.Count(r, 3);
            gcCardBudget(game) = Board.Number(r);
            var types = GameBindings.GcCardType(game);
            var vals = GameBindings.GcCardValue(game);
            var lets = gcCardLetter(game);
            var rers = GameBindings.GcCardRerolled(game);
            var tiers = gcCardTier(game);
            var upgs = gcCardUpgrade(game);
            var olds = gcCardOld(game);
            for (int i = 0; i < 3; i++)
            {
                types.SetValue(Enum.ToObject(buffEnumType, r.ReadInt32()), i);
                vals[i] = Board.Number(r);
                lets[i] = r.ReadChar();
                rers[i] = r.ReadBoolean();
                tiers[i] = r.ReadInt32();
                upgs[i] = r.ReadBoolean();
                olds[i] = Board.Number(r);
            }
        }

        bool qChoice = (mask & 4) != 0;
        gcQuestChoiceOpen(game) = qChoice;
        if (qChoice)
        {
            int idx = r.ReadInt32();
            gcQuestChoiceFor(game) = idx >= 0 && idx < Quests.All.Count ? Quests.All[idx] : null;
        }

        bool qCards = (mask & 8) != 0;
        gcQuestCardsOpen(game) = qCards;
        if (qCards)
        {
            int idx = r.ReadInt32();
            gcQuestCardsFor(game) = idx >= 0 && idx < Quests.All.Count ? Quests.All[idx] : null;
            var types = gcQcType(game);
            var vals = GameBindings.GcQcValue(game);
            var rers = gcQcRerolled(game);
            for (int i = 0; i < 3; i++)
            {
                types.SetValue(Enum.ToObject(buffEnumType, r.ReadInt32()), i);
                vals[i] = Board.Number(r);
                rers[i] = r.ReadBoolean();
            }
        }
    }
}
