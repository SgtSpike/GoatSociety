using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GoatSociety.Sim;

public enum NetEventKind : byte { Connected, Disconnected, Data }
public struct NetEvent { public NetEventKind Kind; public int Peer; public byte[] Data; }

/// <summary>Reliable, ordered message pipe. ENet implements it today; Steam sockets can implement it later without touching the session code.</summary>
public interface ITransport
{
    void Send(int peer, byte[] data);
    bool Poll(out NetEvent e);
    void Kick(int peer);
    void Close();
}

public sealed class LobbySlot
{
    public string Name = ""; public Tribe Tribe; public int Team; public bool Ai, Open, Ready, Connected = true;
    public Difficulty Difficulty = Difficulty.Normal;
    public int Peer = -1;                // host side only; 0 = the host player
    public ulong Token;                  // host side only; proves identity when rejoining
}

public sealed class LobbyState
{
    public string Title = "Goat Society"; public GameMode Mode; public int MapSize = 96; public Difficulty WaveDifficulty = Difficulty.Normal;
    public List<LobbySlot> Slots = new();
}

enum Msg : byte { Hello, Welcome, Reject, Lobby, SetSlot, Start, Turn, Command, Check, Chat, Pause, Notice }

/// <summary>Plays incoming turns at a steady pace, speeding up smoothly when it falls behind.</summary>
public sealed class TurnPlayer
{
    public Sim Sim; public History History;
    readonly Queue<(int tick, List<Command> cmds)> pending = new();
    double acc;
    public double Speed = 1;
    public Action<Sim> OnStep;
    public int Buffered => pending.Count;
    public float Alpha { get; private set; }                             // render interpolation between the last two ticks

    public TurnPlayer(History h)
    {
        History = new History { Config = h.Config }; Sim = new Sim(h.Config);
        int i = 0;
        for (int t = 1; t <= h.Tick; t++) pending.Enqueue((t, i < h.Turns.Count && h.Turns[i].tick == t ? h.Turns[i++].cmds : new List<Command>()));
    }
    public void Push(int tick, List<Command> cmds) => pending.Enqueue((tick, cmds));

    /// <summary>Advance by real time. <paramref name="budgetMs"/> caps how long catching up may take in one frame.</summary>
    public void Update(double dt, double budgetMs = 12)
    {
        const double step = 1.0 / Data.TPS;
        if (pending.Count > 200) budgetMs = 70;                          // loading or rejoining: catch up as fast as we can
        // Two turns of slack hides network jitter; more than that means we are behind.
        double rate = Speed * (pending.Count > 8 ? 1.6 : pending.Count > 4 ? 1.15 : pending.Count < 1 ? 0.9 : 1);
        acc += dt * rate;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (pending.Count > 0 && (acc >= step || pending.Count > 40))
        {
            StepOne();
            acc = Math.Max(0, acc - step);
            if (sw.Elapsed.TotalMilliseconds > budgetMs) break;
        }
        if (pending.Count == 0) acc = Math.Min(acc, step);
        acc = Math.Min(acc, step * 4);
        Alpha = (float)Math.Clamp(acc / step, 0, 1);
    }
    public void StepOne()
    {
        var (tick, cmds) = pending.Dequeue();
        Sim.Step(cmds); History.Add(tick, cmds); OnStep?.Invoke(Sim);
    }
}

/// <summary>What the game client talks to, whether it is hosting, joined to someone else, or playing alone.</summary>
public abstract class Session
{
    public LobbyState Lobby = new();
    public TurnPlayer Player;
    public int MySlot = -1;
    public bool Started => Player != null;
    public bool Paused; public string PausedBy = "";
    public string Error;                                                 // set when the session is dead
    public Action OnLobby, OnStart;
    public Action<string, string> OnChat;                                // sender ("" = system), text
    public abstract void Update(double dt);
    public abstract void Issue(Command c);
    public abstract void SetMySlot(Tribe tribe, int team, bool ready);
    public abstract void Chat(string text);
    public abstract void SetPaused(bool paused);
    public abstract void Close();

    internal static void WriteLobby(BinaryWriter w, LobbyState l)
    {
        w.Write(l.Title); w.Write((byte)l.Mode); w.Write(l.MapSize); w.Write((byte)l.WaveDifficulty); w.Write((byte)l.Slots.Count);
        foreach (var s in l.Slots) { w.Write(s.Name); w.Write((byte)s.Tribe); w.Write((byte)s.Team); w.Write(s.Ai); w.Write(s.Open); w.Write(s.Ready); w.Write(s.Connected); w.Write((byte)s.Difficulty); }
    }
    internal static LobbyState ReadLobby(BinaryReader r)
    {
        var l = new LobbyState { Title = r.ReadString(), Mode = (GameMode)r.ReadByte(), MapSize = r.ReadInt32(), WaveDifficulty = (Difficulty)r.ReadByte() };
        int n = r.ReadByte();
        for (int i = 0; i < n; i++) l.Slots.Add(new LobbySlot { Name = r.ReadString(), Tribe = (Tribe)r.ReadByte(), Team = r.ReadByte(), Ai = r.ReadBoolean(), Open = r.ReadBoolean(), Ready = r.ReadBoolean(), Connected = r.ReadBoolean(), Difficulty = (Difficulty)r.ReadByte() });
        return l;
    }
    internal static string Clean(string s, int max) { s = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim(); return s.Length > max ? s[..max] : s; }
}

/// <summary>
/// Referee for a match. The host decides which tick each command lands on and sends every peer the same ordered turns,
/// so one slow connection never stalls the others. Also used, with no transport, for single player.
/// </summary>
public sealed class HostSession : Session
{
    sealed class Peer { public int Id, Slot = -1, Acked, SentThisSecond, BadChecks; public bool Playing; }
    readonly ITransport net;
    readonly Dictionary<int, Peer> peers = new();
    /// <summary>Offline: no network at all. Alone: nobody else is connected right now, so pausing bothers no one.</summary>
    public bool Offline => net == null;
    public bool Alone => peers.Count == 0;
    readonly Dictionary<int, double> dropTimers = new();                 // slot -> seconds since the player vanished
    readonly List<Command> queued = new();
    readonly SortedDictionary<int, uint> sums = new();
    readonly Random rnd = new();
    History log; int turn; double acc, second;
    public double Speed = 1;                                             // single player only
    public const double TakeoverSeconds = 20;
    public const int CheckEvery = 100;

    public HostSession(ITransport transport, string name, Tribe tribe)
    {
        net = transport; MySlot = 0;
        Lobby.Slots.Add(new LobbySlot { Name = Clean(name, 20), Tribe = tribe, Peer = 0, Ready = true });
    }

    // ---- lobby editing (host only)
    public void AddAi(Tribe t, int team, Difficulty d) { if (Lobby.Slots.Count < 6) { Lobby.Slots.Add(new LobbySlot { Name = AiName(t), Tribe = t, Team = team, Ai = true, Ready = true, Difficulty = d }); PushLobby(); } }
    public void AddOpen(int team) { if (Lobby.Slots.Count < 6) { Lobby.Slots.Add(new LobbySlot { Name = "Open", Team = team, Open = true }); PushLobby(); } }
    public void RemoveSlot(int i)
    {
        if (i <= 0 || i >= Lobby.Slots.Count || Started) return;
        int peer = Lobby.Slots[i].Peer;
        Lobby.Slots.RemoveAt(i);
        foreach (var p in peers.Values) if (p.Slot > i) p.Slot--;
        if (peer > 0 && peers.Remove(peer)) { net.Send(peer, Wire.Pack(w => { w.Write((byte)Msg.Reject); w.Write("The host removed you from the lobby."); })); net.Kick(peer); }
        PushLobby();
    }
    public void EditAi(int i, Tribe t, int team, Difficulty d) { var s = Lobby.Slots[i]; if (!s.Ai) { s.Team = team; } else { s.Tribe = t; s.Team = team; s.Difficulty = d; s.Name = AiName(t); } PushLobby(); }
    static string AiName(Tribe t) => t switch { Tribe.Goats => "Billy the Bot", Tribe.Cows => "Moochine", Tribe.Sheep => "Baa-tron", Tribe.Pigs => "Hamlet 2.0", _ => "Cluck Norris" };
    public void PushLobby() { Broadcast(Wire.Pack(w => { w.Write((byte)Msg.Lobby); WriteLobby(w, Lobby); })); OnLobby?.Invoke(); }

    public string WhyNotStart()
    {
        var live = Lobby.Slots.Where(s => !s.Open).ToList();
        if (live.Any(s => !s.Ready)) return "Waiting for everyone to be ready";
        if (Lobby.Mode != GameMode.Survival && live.Select(s => s.Team).Distinct().Count() < 2) return "Need at least two teams";
        return null;
    }

    public void Start(int seed)
    {
        for (int i = Lobby.Slots.Count - 1; i > 0; i--)
            if (Lobby.Slots[i].Open) { Lobby.Slots.RemoveAt(i); foreach (var p in peers.Values) if (p.Slot > i) p.Slot--; }
        var cfg = new GameConfig { Seed = seed, MapSize = Lobby.MapSize, Mode = Lobby.Mode, WaveDifficulty = Lobby.WaveDifficulty };
        foreach (var s in Lobby.Slots) cfg.Slots.Add(new Slot { Name = s.Name, Tribe = s.Tribe, Team = s.Team, Ai = s.Ai, Difficulty = s.Difficulty });
        Begin(new History { Config = cfg });
        PushLobby();
        foreach (var p in peers.Values) if (p.Slot >= 0) SendStart(p);
        OnStart?.Invoke();
    }
    /// <summary>Resume a save, or watch a replay, by re-running its commands.</summary>
    public void StartFrom(History h)
    {
        Lobby.Mode = h.Config.Mode; Lobby.MapSize = h.Config.MapSize; Lobby.Slots.Clear();
        foreach (var s in h.Config.Slots) Lobby.Slots.Add(new LobbySlot { Name = s.Name, Tribe = s.Tribe, Team = s.Team, Ai = s.Ai, Ready = true, Difficulty = s.Difficulty });
        Begin(h); OnStart?.Invoke();
    }
    /// <summary>Hand a slot to the AI, for loaded multiplayer games where that player is not here.</summary>
    public void CoverSlot(int slot) => queued.Add(new Command { Kind = CmdKind.AiTakeover, Player = (byte)slot });
    void Begin(History h)
    {
        log = new History { Config = h.Config, Tick = h.Tick }; log.Turns.AddRange(h.Turns); turn = h.Tick;
        Player = new TurnPlayer(h) { OnStep = s => { if (s.Tick % CheckEvery == 0) { sums[s.Tick] = s.Checksum(); if (sums.Count > 200) sums.Remove(sums.Keys.First()); } } };
    }

    void SendStart(Peer p)
    {
        p.Playing = true; p.Acked = turn;
        var data = Wire.PackHistory(log);
        net.Send(p.Id, Wire.Pack(w => { w.Write((byte)Msg.Start); w.Write((byte)p.Slot); w.Write(data.Length); w.Write(data); }));
    }

    void Broadcast(byte[] d) { if (net != null) foreach (var p in peers.Values) if (p.Slot >= 0) net.Send(p.Id, d); }

    public override void Update(double dt)
    {
        while (net != null && net.Poll(out var e))
        {
            if (e.Kind == NetEventKind.Connected) peers[e.Peer] = new Peer { Id = e.Peer };
            else if (e.Kind == NetEventKind.Disconnected) Dropped(e.Peer);
            else if (peers.TryGetValue(e.Peer, out var p))
            {
                try { Handle(p, Wire.Read(e.Data)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException or OverflowException) { Dropped(p.Id); net.Kick(p.Id); }
            }
        }
        second += dt; if (second > 1) { second = 0; foreach (var p in peers.Values) p.SentThisSecond = 0; }
        if (!Started) return;
        if (!Paused)
        {
            foreach (int slot in dropTimers.Keys.ToList())
                if ((dropTimers[slot] += dt) > TakeoverSeconds) { dropTimers.Remove(slot); queued.Add(new Command { Kind = CmdKind.AiTakeover, Player = (byte)slot }); System_($"An AI is now leading {Lobby.Slots[slot].Name}'s herd."); }
            // Ease off if someone's machine is falling behind, instead of leaving them ever further back.
            int worst = 0; foreach (var p in peers.Values) if (p.Playing) worst = Math.Max(worst, turn - p.Acked);
            double pace = Speed * (worst > 200 ? 0.5 : worst > 120 ? 0.8 : 1);
            acc += Math.Min(dt, 0.25) * pace;
            while (acc >= 1.0 / Data.TPS)
            {
                acc -= 1.0 / Data.TPS;
                if (Player.Buffered > 60) continue;                       // still replaying a loaded game
                IssueTurn();
            }
        }
        Player.Speed = Speed;
        Player.Update(dt, 14);
    }

    void IssueTurn()
    {
        turn++;
        var cmds = new List<Command>(queued); queued.Clear();
        log.Add(turn, cmds); Player.Push(turn, cmds);
        if (net == null || peers.Count == 0) return;
        int t = turn; var d = Wire.Pack(w => { w.Write((byte)Msg.Turn); w.Write7BitEncodedInt(t); Wire.WriteCommands(w, cmds); });
        foreach (var p in peers.Values) if (p.Playing) net.Send(p.Id, d);
    }

    void Handle(Peer p, BinaryReader r)
    {
        var m = (Msg)r.ReadByte();
        if (p.Slot < 0 && m != Msg.Hello) return;
        switch (m)
        {
            case Msg.Hello:
                {
                    if (p.Slot >= 0) return;
                    int version = r.ReadInt32(); string name = Clean(r.ReadString(), 20); ulong token = r.ReadUInt64(); var tribe = (Tribe)Math.Min(r.ReadByte(), (byte)4);
                    if (name == "") name = "Goatherd";
                    if (version != Data.Version) { Reject(p, "Your game version does not match the host's."); return; }
                    int back = token == 0 ? -1 : Lobby.Slots.FindIndex(s => s.Token == token);
                    if (back >= 0)
                    {
                        foreach (var old in peers.Values.Where(q => q.Slot == back).ToList()) { peers.Remove(old.Id); net.Kick(old.Id); }
                        p.Slot = back;
                        if (Started && !dropTimers.Remove(back)) queued.Add(new Command { Kind = CmdKind.HumanReturn, Player = (byte)back });
                    }
                    else
                    {
                        if (Started) { Reject(p, "That game has already started."); return; }
                        int i = Lobby.Slots.FindIndex(s => s.Open);
                        if (i < 0) { Reject(p, "That lobby is full."); return; }
                        p.Slot = i; var s = Lobby.Slots[i];
                        s.Open = false; s.Ready = false; s.Name = name; s.Tribe = tribe; s.Token = (ulong)rnd.NextInt64(1, long.MaxValue);
                    }
                    var slot = Lobby.Slots[p.Slot]; slot.Peer = p.Id; slot.Connected = true;
                    net.Send(p.Id, Wire.Pack(w => { w.Write((byte)Msg.Welcome); w.Write((byte)p.Slot); w.Write(slot.Token); }));
                    PushLobby();
                    System_(back >= 0 ? $"{slot.Name} is back." : $"{slot.Name} joined.");
                    if (Started) SendStart(p);
                    break;
                }
            case Msg.SetSlot:
                {
                    var s = Lobby.Slots[p.Slot]; var t = (Tribe)Math.Min(r.ReadByte(), (byte)4); int team = Math.Min((int)r.ReadByte(), 5); bool ready = r.ReadBoolean();
                    if (Started) return;
                    s.Tribe = t; s.Team = team; s.Ready = ready; PushLobby();
                    break;
                }
            case Msg.Command:
                {
                    var c = Wire.ReadCommand(r);
                    if (!Started || ++p.SentThisSecond > 200 || c.Kind is CmdKind.AiTakeover or CmdKind.HumanReturn) return;
                    c.Player = (byte)p.Slot;                              // identity comes from the connection, never the packet
                    queued.Add(c);
                    break;
                }
            case Msg.Check:
                {
                    int tick = r.Read7BitEncodedInt(); uint sum = r.ReadUInt32();
                    p.Acked = Math.Max(p.Acked, Math.Min(tick, turn));
                    if (!sums.TryGetValue(tick, out uint mine) || mine == sum) { if (sums.ContainsKey(tick)) p.BadChecks = 0; return; }
                    if (++p.BadChecks > 2) { System_($"{Lobby.Slots[p.Slot].Name} could not stay in sync and was disconnected."); int id = p.Id; Dropped(id); net.Kick(id); return; }
                    System_($"{Lobby.Slots[p.Slot].Name} went out of sync; resending the game.");
                    SendStart(p);
                    break;
                }
            case Msg.Chat: { string t = Clean(r.ReadString(), 200); if (t != "" && ++p.SentThisSecond < 30) Relay(Lobby.Slots[p.Slot].Name, t); break; }
            case Msg.Pause: ApplyPause(r.ReadBoolean(), Lobby.Slots[p.Slot].Name); break;
        }
    }

    void Reject(Peer p, string why) { net.Send(p.Id, Wire.Pack(w => { w.Write((byte)Msg.Reject); w.Write(why); })); }
    void Dropped(int id)
    {
        if (!peers.Remove(id, out var p) || p.Slot < 0) return;
        var s = Lobby.Slots[p.Slot]; s.Peer = -1;
        if (Started) { s.Connected = false; dropTimers[p.Slot] = 0; System_($"{s.Name} lost connection. An AI takes over in {TakeoverSeconds:0} seconds."); if (Paused && PausedBy == s.Name) ApplyPause(false, s.Name); }
        else { System_($"{s.Name} left."); s.Name = "Open"; s.Open = true; s.Ready = false; s.Token = 0; }
        PushLobby();
    }
    void Relay(string who, string text) { Broadcast(Wire.Pack(w => { w.Write((byte)Msg.Chat); w.Write(who); w.Write(text); })); OnChat?.Invoke(who, text); }
    void System_(string text) => Relay("", text);
    void ApplyPause(bool on, string who) { if (!Started || Paused == on) return; Paused = on; PausedBy = who; Broadcast(Wire.Pack(w => { w.Write((byte)Msg.Pause); w.Write(on); w.Write(who); })); if (net != null) System_(on ? $"{who} paused the game." : $"{who} resumed the game."); }

    public override void Issue(Command c) { if (!Started) return; c.Player = (byte)MySlot; queued.Add(c); }
    public override void SetMySlot(Tribe tribe, int team, bool ready) { var s = Lobby.Slots[MySlot]; s.Tribe = tribe; s.Team = team; PushLobby(); }
    public override void Chat(string text) { text = Clean(text, 200); if (text != "") Relay(Lobby.Slots[MySlot].Name, text); }
    public override void SetPaused(bool p) => ApplyPause(p, Lobby.Slots[MySlot].Name);
    public override void Close() => net?.Close();
}

/// <summary>A player joined to someone else's host.</summary>
public sealed class ClientSession : Session
{
    readonly ITransport net; readonly string name; readonly Tribe tribe;
    public ulong Token;                                                  // keep this to rejoin after a disconnect
    public bool Welcomed;
    double silence;

    public ClientSession(ITransport transport, string playerName, Tribe wanted, ulong token = 0) { net = transport; name = playerName; tribe = wanted; Token = token; }

    public override void Update(double dt)
    {
        silence += dt;
        while (net.Poll(out var e))
        {
            silence = 0;
            if (e.Kind == NetEventKind.Connected) Send(w => { w.Write((byte)Msg.Hello); w.Write(Data.Version); w.Write(name); w.Write(Token); w.Write((byte)tribe); });
            else if (e.Kind == NetEventKind.Disconnected) Error ??= Welcomed ? "Lost connection to the host." : "Could not reach that host.";
            else
                try { Handle(Wire.Read(e.Data)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException) { Error ??= "The host sent something unreadable: " + ex.Message; }
        }
        if (!Welcomed && silence > 8) Error ??= "No answer from that host.";
        if (!Paused || (Player?.Buffered ?? 0) > 0) Player?.Update(dt);
    }

    void Handle(BinaryReader r)
    {
        switch ((Msg)r.ReadByte())
        {
            case Msg.Welcome: MySlot = r.ReadByte(); Token = r.ReadUInt64(); Welcomed = true; break;
            case Msg.Reject: Error ??= r.ReadString(); break;
            case Msg.Lobby: Lobby = ReadLobby(r); OnLobby?.Invoke(); break;
            case Msg.Start:
                {
                    MySlot = r.ReadByte(); int n = r.ReadInt32(); var h = Wire.UnpackHistory(r.ReadBytes(n));
                    Player = new TurnPlayer(h) { OnStep = s => { if (s.Tick % HostSession.CheckEvery == 0) { uint sum = s.Checksum(); int t = s.Tick; Send(w => { w.Write((byte)Msg.Check); w.Write7BitEncodedInt(t); w.Write(sum); }); } } };
                    OnStart?.Invoke();
                    break;
                }
            case Msg.Turn: { int t = r.Read7BitEncodedInt(); var c = Wire.ReadCommands(r); Player?.Push(t, c); break; }
            case Msg.Chat: { string who = r.ReadString(), text = r.ReadString(); OnChat?.Invoke(who, text); break; }
            case Msg.Pause: Paused = r.ReadBoolean(); PausedBy = r.ReadString(); break;
        }
    }
    void Send(Action<BinaryWriter> f) => net.Send(0, Wire.Pack(f));
    public override void Issue(Command c) { if (Started) Send(w => { w.Write((byte)Msg.Command); Wire.WriteCommand(w, c); }); }
    public override void SetMySlot(Tribe t, int team, bool ready) => Send(w => { w.Write((byte)Msg.SetSlot); w.Write((byte)t); w.Write((byte)team); w.Write(ready); });
    public override void Chat(string text) => Send(w => { w.Write((byte)Msg.Chat); w.Write(text); });
    public override void SetPaused(bool p) => Send(w => { w.Write((byte)Msg.Pause); w.Write(p); });
    public override void Close() => net.Close();
}
