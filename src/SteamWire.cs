using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SharedKingdom;

internal static class SteamInvite
{
    public const string Prefix="+sharedkingdom7 ";
    public static string Format(ulong host,string key)=>Prefix+host+"."+key;

    public static bool Parse(string text,out ulong host,out string key)
    {
        host=0; key=null;
        if(string.IsNullOrEmpty(text)) return false;
        text=text.Replace('"',' ').Trim();
        int pos=text.IndexOf(Prefix,StringComparison.Ordinal);
        if(pos<0 || (pos>0 && text[pos-1]!=' ')) return false;
        string[] parts=text.Substring(pos+Prefix.Length).Split(' ')[0].Split('.');
        if(parts.Length!=2 || !ulong.TryParse(parts[0],out host) || host==0 ||
            host.ToString()!=parts[0] || !Guid.TryParseExact(parts[1],"N",out _)) return false;
        key=parts[1];
        return true;
    }
}

// Steam delivers reliable messages in order. Bound the reassembled frame as
// well as the inflated bytes. Guest commands have a much smaller allowance.
internal sealed class SteamWire
{
    public const int Chunk=240*1024;
    readonly int limit;
    readonly MemoryStream pending=new MemoryStream();
    public SteamWire(bool guest) { limit=guest ? 1024*1024 : 1024; }

    public static void Encode(string line,Action<byte[]> send)
    {
        var data=Encoding.ASCII.GetBytes(line);
        if(data.Length==0 || data.Length>1024*1024) throw new InvalidDataException("Invalid room frame length");
        int flag=0;
        if(data.Length>1024)
        {
            using var output=new MemoryStream();
            using(var zip=new DeflateStream(output,CompressionLevel.Fastest,true)) zip.Write(data,0,data.Length);
            if(output.Length<data.Length) { data=output.ToArray(); flag=2; }
        }
        for(int offset=0;offset<data.Length;offset+=Chunk)
        {
            int n=Math.Min(Chunk,data.Length-offset);
            var packet=new byte[n+1];
            packet[0]=(byte)(offset+n<data.Length ? 1 : flag);
            Buffer.BlockCopy(data,offset,packet,1,n);
            send(packet);
        }
    }

    public void Accept(byte[] packet,Action<string> handle)
    {
        if(packet.Length<2 || packet.Length>Chunk+1 || packet[0]>2 ||
            pending.Length+packet.Length-1>limit) throw new InvalidDataException("Invalid Steam packet");
        pending.Write(packet,1,packet.Length-1);
        if(packet[0]==1) return;
        byte[] data;
        if(packet[0]==0) data=pending.ToArray();
        else
        {
            pending.Position=0;
            using var input=new DeflateStream(pending,CompressionMode.Decompress,true);
            using var output=new MemoryStream();
            var buf=new byte[8192];
            int n;
            while((n=input.Read(buf,0,buf.Length))>0)
            {
                if(output.Length+n>limit) throw new InvalidDataException("Steam frame too large");
                output.Write(buf,0,n);
            }
            data=output.ToArray();
        }
        pending.SetLength(0);
        handle(Encoding.ASCII.GetString(data));
    }
}
