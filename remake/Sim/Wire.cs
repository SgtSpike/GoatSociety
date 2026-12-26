using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace GoatSociety.Sim;

/// <summary>Every command of a game, by tick. Together with the config this is a complete replay, save file and rejoin packet.</summary>
public sealed class History
{
    public GameConfig Config;
    public int Tick;                                                     // how many turns have been issued
    public readonly List<(int tick, List<Command> cmds)> Turns = new();  // only turns that contain commands
    public void Add(int tick, List<Command> cmds) { Tick = tick; if (cmds.Count > 0) Turns.Add((tick, cmds)); }
}

/// <summary>Compact binary encoding for everything that is saved or sent.</summary>
public static class Wire
{
    public const int MaxUnits = 400;

    public static byte[] Pack(Action<BinaryWriter> f) { var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) f(w); return ms.ToArray(); }
    public static BinaryReader Read(byte[] d) => new(new MemoryStream(d, false));

    public static void WriteCommand(BinaryWriter w, Command c)
    {
        w.Write((byte)c.Kind); w.Write(c.Player); w.Write(c.Queue);
        w.Write7BitEncodedInt(c.X); w.Write7BitEncodedInt(c.Y); w.Write7BitEncodedInt(c.Target); w.Write7BitEncodedInt(c.Param);
        int n = Math.Min(c.Units.Length, MaxUnits);
        w.Write7BitEncodedInt(n);
        int prev = 0;
        for (int i = 0; i < n; i++) { w.Write7BitEncodedInt(c.Units[i] - prev); prev = c.Units[i]; }
    }
    public static Command ReadCommand(BinaryReader r)
    {
        var c = new Command { Kind = (CmdKind)r.ReadByte(), Player = r.ReadByte(), Queue = r.ReadBoolean(), X = r.Read7BitEncodedInt(), Y = r.Read7BitEncodedInt(), Target = r.Read7BitEncodedInt(), Param = r.Read7BitEncodedInt() };
        int n = r.Read7BitEncodedInt();
        if (n < 0 || n > MaxUnits) throw new InvalidDataException("bad unit count");
        c.Units = new int[n];
        int prev = 0;
        for (int i = 0; i < n; i++) c.Units[i] = prev += r.Read7BitEncodedInt();
        return c;
    }
    public static void WriteCommands(BinaryWriter w, List<Command> l) { w.Write7BitEncodedInt(l.Count); foreach (var c in l) WriteCommand(w, c); }
    public static List<Command> ReadCommands(BinaryReader r)
    {
        int n = r.Read7BitEncodedInt(); if (n < 0 || n > 5000) throw new InvalidDataException("bad command count");
        var l = new List<Command>(); for (int i = 0; i < n; i++) l.Add(ReadCommand(r)); return l;
    }

    public static void WriteConfig(BinaryWriter w, GameConfig c)
    {
        w.Write(c.Seed); w.Write(c.MapSize); w.Write((byte)c.Mode); w.Write((byte)c.WaveDifficulty); w.Write((byte)c.Slots.Count);
        foreach (var s in c.Slots) { w.Write(s.Name ?? ""); w.Write((byte)s.Tribe); w.Write((byte)s.Team); w.Write(s.Ai); w.Write((byte)s.Difficulty); }
    }
    public static GameConfig ReadConfig(BinaryReader r)
    {
        var c = new GameConfig { Seed = r.ReadInt32(), MapSize = r.ReadInt32(), Mode = (GameMode)r.ReadByte(), WaveDifficulty = (Difficulty)r.ReadByte() };
        int n = r.ReadByte();
        if (n is < 1 or > 6 || c.MapSize is < 48 or > 200) throw new InvalidDataException("bad config");
        for (int i = 0; i < n; i++) c.Slots.Add(new Slot { Name = r.ReadString(), Tribe = (Tribe)Math.Min(r.ReadByte(), (byte)4), Team = r.ReadByte(), Ai = r.ReadBoolean(), Difficulty = (Difficulty)r.ReadByte() });
        return c;
    }

    const uint Magic = 0x54414F47;                                       // "GOAT"
    public static byte[] PackHistory(History h)
    {
        var raw = Pack(w =>
        {
            WriteConfig(w, h.Config); w.Write(h.Tick); w.Write(h.Turns.Count);
            foreach (var (t, c) in h.Turns) { w.Write(t); WriteCommands(w, c); }
        });
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) { w.Write(Magic); w.Write(Data.Version); }
        using (var z = new DeflateStream(ms, CompressionLevel.Fastest, true)) z.Write(raw);
        return ms.ToArray();
    }
    public static History UnpackHistory(byte[] d)
    {
        var ms = new MemoryStream(d, false); var head = new BinaryReader(ms);
        if (head.ReadUInt32() != Magic) throw new InvalidDataException("Not a Goat Society file");
        int v = head.ReadInt32();
        if (v != Data.Version) throw new InvalidDataException($"Made with rules version {v}; this game uses version {Data.Version}");
        using var r = new BinaryReader(new DeflateStream(ms, CompressionMode.Decompress));
        var h = new History { Config = ReadConfig(r), Tick = r.ReadInt32() };
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++) { int t = r.ReadInt32(); h.Turns.Add((t, ReadCommands(r))); }
        return h;
    }
}
