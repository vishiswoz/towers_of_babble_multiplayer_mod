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

    public string Encode(string[] personal=null)
    {
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        w.Write(Run); w.Write(Level); w.Write(Cleared); w.Write(Major);
        w.Write(Points); w.Write(ScoredWaves); w.Write(Nodes); w.Write(Kills); w.Write(Endless);
        var chosen=personal ?? Loadout;
        w.Write(chosen.Length);
        foreach(string word in chosen) w.Write(word);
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
            a.Points>(long)a.ScoredWaves*(2+a.Nodes+20)+100)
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

    public int Points=>points;

    // Never send this to other players. A fresh Steam invitation can return
    // to an existing run after the guest process has restarted.
    public string Checkpoint(string session,int difficulty)=>string.Join("|",session,Run,Level,
        finalWave,difficulty,words,kills,points,endless,Cleared?1:0);

    public static AwardReceipt Restore(string text,string session,int run,string level,out int difficulty)
    {
        difficulty=0;
        if(string.IsNullOrEmpty(text)) return null;
        var p=text.Split('|');
        if(p.Length!=10 || p[0]!=session || p[1]!=run.ToString() || p[2]!=level) return null;
        var v=new int[7];
        for(int i=0;i<v.Length;i++)
            if(!int.TryParse(p[i+3],out v[i]) || v[i]<0) return null;
        if(v[0]==0 || v[1]>7 || v[2]>RunAwards.MaxWords || v[6]>1) return null;
        difficulty=v[1];
        return new AwardReceipt(run,level,v[0]) {words=v[2],kills=v[3],points=v[4],endless=v[5],Cleared=v[6]==1};
    }

    public bool Apply(RunAwards a,IProgressSink sink)
    {
        if(a==null || Run!=a.Run || Level!=a.Level || finalWave<=0 ||
            (Cleared && !a.Cleared) || a.Points<points || a.Kills<kills || a.Endless<endless ||
            a.Words.Count<words || a.ScoredWaves>finalWave+a.Endless+1 ||
            (!a.Cleared && a.ScoredWaves>=finalWave) ||
            (a.Cleared && a.Points>0 && a.ScoredWaves<finalWave)) return false;
        bool changed=false;
        while(words<a.Words.Count)
        {
            sink.Discover(a.Words[words]);
            words++;
            changed=true;
        }
        if(a.Kills>kills)
        {
            int delta=a.Kills-kills;
            sink.Kills(delta);
            kills=a.Kills;
            changed=true;
        }
        if(a.Cleared && !Cleared)
        {
            sink.Clear(a);
            Cleared=true;
            changed=true;
        }
        if(a.Endless>endless)
        {
            sink.Endless(a.Endless);
            endless=a.Endless;
            changed=true;
        }
        if(a.Points>points)
        {
            int delta=a.Points-points;
            sink.Score(a,delta);
            points=a.Points;
            changed=true;
        }
        return changed;
    }
}
