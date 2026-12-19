using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SharedKingdom;

internal static class SteamInvite
{
    public const string Prefix = "+sharedkingdom10 ";
    public static string Format(ulong host, string key) => Prefix + host + "." + key;

    public static bool Parse(string text, out ulong host, out string key)
    {
        host = 0; key = null;
        if (string.IsNullOrEmpty(text)) return false;
        text = text.Replace('"', ' ').Trim();
        int pos = text.IndexOf(Prefix, StringComparison.Ordinal);
        if (pos < 0 || (pos > 0 && text[pos - 1] != ' ')) return false;
        string[] parts = text.Substring(pos + Prefix.Length).Split(' ')[0].Split('.');
        if (parts.Length != 2 || !ulong.TryParse(parts[0], out host) || host == 0 ||
            host.ToString() != parts[0] || !Guid.TryParseExact(parts[1], "N", out _)) return false;
        key = parts[1];
        return true;
    }
}

// Shared framing helpers for both Steam and LAN transports.
// Steam delivers reliable messages in order. Bound the reassembled frame as
// well as the inflated bytes. Guest commands have a much smaller allowance.
internal sealed class SteamWire
{
    public const int Chunk = 240 * 1024;
    public const int MaxRaw = 4 * 1024 * 1024;
    readonly int limit;
    readonly MemoryStream pending = new MemoryStream();
    readonly byte[] scratch = new byte[8192];

    public SteamWire(bool guest) { limit = guest ? MaxRaw : 1024; }

    public static byte[] CompressFrame(byte[] raw, out byte flag)
    {
        flag = 0;
        if (raw.Length <= 1024) return raw;
        using var output = new MemoryStream();
        using (var zip = new DeflateStream(output, CompressionLevel.Fastest, true))
            zip.Write(raw, 0, raw.Length);
        if (output.Length < raw.Length)
        {
            flag = 2;
            return output.ToArray();
        }
        return raw;
    }

    public static byte[] DecompressFrame(byte[] payload, int offset, int count, int limit, byte[] scratch = null)
    {
        scratch ??= new byte[8192];
        using var source = new MemoryStream(payload, offset, count, false);
        using var input = new DeflateStream(source, CompressionMode.Decompress, true);
        using var output = new MemoryStream();
        int n;
        while ((n = input.Read(scratch, 0, scratch.Length)) > 0)
        {
            if (output.Length + n > limit) throw new InvalidDataException("Frame too large");
            output.Write(scratch, 0, n);
        }
        return output.ToArray();
    }

    public static void Encode(string line, Action<byte[]> send)
    {
        var raw = Encoding.ASCII.GetBytes(line);
        if (raw.Length == 0 || raw.Length > MaxRaw) throw new InvalidDataException("Invalid room frame length");
        var data = CompressFrame(raw, out byte flag);
        for (int offset = 0; offset < data.Length; offset += Chunk)
        {
            int n = Math.Min(Chunk, data.Length - offset);
            var packet = new byte[n + 1];
            packet[0] = (byte)(offset + n < data.Length ? 1 : flag);
            Buffer.BlockCopy(data, offset, packet, 1, n);
            send(packet);
        }
    }

    public void Accept(byte[] packet, Action<string> handle) => Accept(packet, 0, packet.Length, handle);

    public void Accept(byte[] packet, int offset, int length, Action<string> handle)
    {
        if (length < 2 || length > Chunk + 1 || packet[offset] > 2 ||
            pending.Length + length - 1 > limit) throw new InvalidDataException("Invalid Steam packet");
        pending.Write(packet, offset + 1, length - 1);
        byte flag = packet[offset];
        if (flag == 1) return;
        byte[] data;
        if (flag == 0) data = pending.ToArray();
        else
        {
            pending.Position = 0;
            using var input = new DeflateStream(pending, CompressionMode.Decompress, true);
            using var output = new MemoryStream();
            int n;
            while ((n = input.Read(scratch, 0, scratch.Length)) > 0)
            {
                if (output.Length + n > limit) throw new InvalidDataException("Steam frame too large");
                output.Write(scratch, 0, n);
            }
            data = output.ToArray();
        }
        pending.SetLength(0);
        handle(Encoding.ASCII.GetString(data));
    }
}
