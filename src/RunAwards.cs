using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SharedKingdom;

// Cumulative events for one run. Kept outside the board because the final
// result can arrive with an empty board, or after a skipped combat snapshot.
internal sealed class RunAwards
{
    public int Run, Points, Kills, Endless, ScoredWaves, Nodes;
    public bool Cleared, Major;
    public string Level;
    public string[] Loadout=Array.Empty<string>();
    public readonly List<string> Words=new List<string>();
    public const int MaxWords=4096;

    public string Encode()
    {
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        w.Write(Run); w.Write(Level); w.Write(Cleared); w.Write(Major);
        w.Write(Points); w.Write(ScoredWaves); w.Write(Nodes); w.Write(Kills); w.Write(Endless);
        w.Write(Loadout.Length);
        foreach(string word in Loadout) w.Write(word);
        w.Write(Words.Count);
        foreach(string word in Words) w.Write(word);
        return Convert.ToBase64String(stream.ToArray());
    }

    static string Word(BinaryReader r)
    {
        string word=r.ReadString();
        if(word.Length<1 || word.Length>64 || word.Any(c=>c<'A' || c>'Z'))
            throw new InvalidDataException("Invalid progress word");
        return word;
    }

    public static RunAwards Decode(string text)
    {
        using var r=new BinaryReader(new MemoryStream(Convert.FromBase64String(text)));
        var a=new RunAwards { Run=Board.Count(r,int.MaxValue),Level=Word(r),
            Cleared=r.ReadBoolean(), Major=r.ReadBoolean(), Points=Board.Count(r,int.MaxValue),
            ScoredWaves=Board.Count(r,100000), Nodes=Board.Count(r,1024),
            Kills=Board.Count(r,int.MaxValue), Endless=Board.Count(r,100000) };
        a.Loadout=new string[Board.Count(r,64)];
        for(int i=0;i<a.Loadout.Length;i++) a.Loadout[i]=Word(r);
        for(int i=Board.Count(r,MaxWords);i>0;i--) a.Words.Add(Word(r));
        if(r.BaseStream.Position!=r.BaseStream.Length || a.Run==0 ||
            (!a.Cleared && (a.Major || a.Endless!=0 || a.Nodes!=0)) ||
            a.Points!=(int)((long)a.ScoredWaves*(2+a.Nodes)+1)/2)
            throw new InvalidDataException("Invalid run progress");
        return a;
    }
}

internal interface IProgressSink
{
    void Discover(string word);
    void Kills(int count);
    void Clear(RunAwards result);
    void Endless(int waves);
    void Score(RunAwards result,int delta);
}

// Scoped to the guest's actual board, never a lobby or another host. The same
// run may temporarily return to the lobby before continuing in endless mode.
internal sealed class AwardReceipt
{
    public readonly int Run;
    public readonly string Level;
    readonly int finalWave;
    int words,kills,points,endless;
    public bool Cleared { get; private set; }

    public AwardReceipt(int run,string level,int finalWave)
    {
        Run=run; Level=level; this.finalWave=finalWave;
    }

    public bool Apply(RunAwards a,IProgressSink sink)
    {
        if(a==null || Run!=a.Run || Level!=a.Level || finalWave<=0 ||
            (Cleared && !a.Cleared) || a.Points<points || a.Kills<kills || a.Endless<endless ||
            a.Words.Count<words || a.ScoredWaves>finalWave+a.Endless+1 ||
            (!a.Cleared && a.ScoredWaves>=finalWave) ||
            (a.Cleared && a.Points>0 && a.ScoredWaves<finalWave)) return false;
        bool changed=false;
        while(words<a.Words.Count) { sink.Discover(a.Words[words++]); changed=true; }
        if(a.Kills>kills)
        {
            int delta=a.Kills-kills;
            kills=a.Kills;
            sink.Kills(delta);
            changed=true;
        }
        if(a.Cleared && !Cleared)
        {
            Cleared=true;
            sink.Clear(a);
            changed=true;
        }
        if(a.Endless>endless)
        {
            endless=a.Endless;
            sink.Endless(endless);
            changed=true;
        }
        if(a.Points>points)
        {
            int delta=a.Points-points;
            points=a.Points;
            sink.Score(a,delta);
            changed=true;
        }
        return changed;
    }
}
