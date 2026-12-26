using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using GoatSociety.Sim;

/// <summary>In-memory network with delay and jitter. Ordered and reliable, like the ENet channel it stands in for.</summary>
sealed class FakeNet
{
    public double Now; readonly Random r = new(42);
    public sealed class End : ITransport
    {
        public FakeNet Net; public Dictionary<int, (End end, int asPeer)> Links = new(); public double Delay, Jitter;
        readonly Queue<(double at, NetEvent e)> inbox = new(); double last;
        internal void Put(NetEvent e, double delay) { last = Math.Max(last, Net.Now + delay); inbox.Enqueue((last, e)); }
        public void Send(int peer, byte[] d) { if (Links.TryGetValue(peer, out var l)) l.end.Put(new NetEvent { Kind = NetEventKind.Data, Peer = l.asPeer, Data = d }, Delay + l.end.Delay + Net.r.NextDouble() * (Jitter + l.end.Jitter)); }
        public bool Poll(out NetEvent e) { if (inbox.Count > 0 && inbox.Peek().at <= Net.Now) { e = inbox.Dequeue().e; return true; } e = default; return false; }
        public void Kick(int peer) { if (Links.Remove(peer, out var l)) { l.end.Links.Remove(l.asPeer); l.end.Put(new NetEvent { Kind = NetEventKind.Disconnected, Peer = l.asPeer }, 0); } }
        public void Close() { foreach (int p in Links.Keys.ToList()) Kick(p); }
    }
    int nextPeer = 1;
    public End Host() => new() { Net = this };
    public End Join(End host, double delay, double jitter)
    {
        int id = nextPeer++; var c = new End { Net = this, Delay = delay, Jitter = jitter };
        c.Links[0] = (host, id); host.Links[id] = (c, 0);
        host.Put(new NetEvent { Kind = NetEventKind.Connected, Peer = id }, delay); c.Put(new NetEvent { Kind = NetEventKind.Connected, Peer = 0 }, delay);
        return c;
    }
}

static class Tests
{
    const int One = 1024;
    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

    static Sim Blank(Tribe a, Tribe b, GameMode m = GameMode.Standard, int seed = 5)
    {
        var c = Program.Versus(a, b, seed, m); c.Slots[0].Ai = c.Slots[1].Ai = false; return new Sim(c);
    }
    static void Run(Sim s, int ticks) { for (int i = 0; i < ticks && !s.Over; i++) s.Step(null); }
    static Command Cmd(CmdKind k, int player, int x = 0, int y = 0, int target = 0, int param = 0, params int[] units) => new() { Kind = k, Player = (byte)player, X = x, Y = y, Target = target, Param = param, Units = units };
    static void ClearArea(Sim s, int x, int y, int r) { for (int yy = y - r; yy <= y + r; yy++) for (int xx = x - r; xx <= x + r; xx++) { s.Map.T[s.Map.Idx(xx, yy)] = Terrain.Grass; s.Map.Amount[s.Map.Idx(xx, yy)] = 0; } s.Path.Version++; }

    public static int Run()
    {
        var tests = new (string name, Action body)[]
        {
            ("same config gives identical games", Determinism), ("commands and saves survive encoding", Encoding), ("saved game resumes identically", SaveLoad),
            ("maps are fair and connected", Maps), ("AI pays for what it builds", AiPays), ("ballistics only helps ranged units", Ballistics),
            ("goats cross rock, others go round", Rock), ("chickens hop walls, others break through", Walls), ("gates open for allies only", Gates),
            ("workers gather and return", Economy), ("illegal commands are ignored", Illegal), ("king of the hill can be won", Koth),
            ("survival waves come and escalate", SurvivalWaves), ("alliances share victory", Alliances), ("six players run fast enough", Performance),
            ("three peers stay in sync on bad links", Lockstep), ("client cannot command another player", Spoof), ("dropped player can rejoin", Rejoin),
            ("AI covers for a missing player", Takeover), ("desync is caught and repaired", Desync), ("garbage packets do not crash the host", Garbage),
        };
        int failed = 0; var gate = new object(); var sw = Stopwatch.StartNew();
        Parallel.ForEach(tests, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, t =>
        {
            string res; try { t.body(); res = "ok  "; } catch (Exception e) { res = "FAIL"; lock (gate) failed++; t.name += $"  -> {e.Message} {(e is not Exception { StackTrace: var st } ? "" : st.Split('\n').FirstOrDefault(l => l.Contains("Tests.") && !l.Contains("Check("))?.Trim())}"; }
            lock (gate) Console.WriteLine($"{res} {t.name}");
        });
        Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed in {sw.Elapsed.TotalSeconds:0.0}s");
        return failed == 0 ? 0 : 1;
    }

    static void Determinism()
    {
        foreach (var mode in Enum.GetValues<GameMode>())
        {
            var a = new Sim(Program.Versus(Tribe.Pigs, Tribe.Sheep, 77, mode)); var b = new Sim(Program.Versus(Tribe.Pigs, Tribe.Sheep, 77, mode));
            for (int i = 0; i < 6000; i++) { a.Step(null); b.Step(null); if (i % 200 == 0) Check(a.Checksum() == b.Checksum(), $"{mode} diverged at {i}"); }
        }
    }
    static void Encoding()
    {
        var c = Cmd(CmdKind.Attack, 3, -5, 123456, 99, 7, 10, 4, 900); c.Queue = true;
        var d = Wire.ReadCommand(Wire.Read(Wire.Pack(w => Wire.WriteCommand(w, c))));
        Check(d.Kind == c.Kind && d.Player == 3 && d.Queue && d.X == -5 && d.Y == 123456 && d.Target == 99 && d.Param == 7 && d.Units.SequenceEqual(c.Units), "round trip");
    }
    static List<Command> RandomPlay(Random r, Sim s, int player)
    {
        var l = new List<Command>(); if (r.Next(12) != 0) return l;
        var mine = s.Units.Where(u => u.Owner == player).Select(u => u.Id).ToArray(); var hq = s.Buildings.FirstOrDefault(b => b.Owner == player && b.Kind == BuildingKind.HQ);
        if (mine.Length == 0 || hq == null) return l;
        int x = r.Next(s.Map.W * One), y = r.Next(s.Map.H * One);
        switch (r.Next(5))
        {
            case 0: l.Add(Cmd(CmdKind.Train, player, target: hq.Id, param: 0)); break;
            case 1: l.Add(Cmd(CmdKind.AttackMove, player, x, y, units: mine.Where(_ => r.Next(3) == 0).ToArray())); break;
            case 2: l.Add(Cmd(CmdKind.Gather, player, target: s.NearestResource(hq.X, hq.Y, r.Next(2) == 0 ? Terrain.Gold : Terrain.Forest, 20), units: mine)); break;
            case 3: l.Add(Cmd(CmdKind.Place, player, hq.TX + r.Next(-8, 8), hq.TY + r.Next(-8, 8), param: r.Next(1, 10), units: new[] { mine[0] })); break;
            case 4: l.Add(Cmd(CmdKind.Patrol, player, x, y, units: new[] { mine[^1] })); break;
        }
        return l;
    }
    static void SaveLoad()
    {
        var cfg = Program.Versus(Tribe.Goats, Tribe.Cows, 9, GameMode.Standard); cfg.Slots[0].Ai = false;
        var s = new Sim(cfg); var h = new History { Config = cfg }; var r = new Random(1);
        for (int i = 1; i <= 5000; i++) { var c = RandomPlay(r, s, 0); s.Step(c); h.Add(i, c); }
        var bytes = Wire.PackHistory(h);
        var p = new TurnPlayer(Wire.UnpackHistory(bytes)); while (p.Buffered > 0) p.StepOne();
        Check(p.Sim.Checksum() == s.Checksum(), "loaded game differs");
        Check(bytes.Length < 60000, $"save is {bytes.Length} bytes");
    }
    static void Maps()
    {
        foreach (int size in new[] { 80, 112, 144 })
            for (int n = 2; n <= 6; n++)
                for (int seed = 0; seed < 12; seed++)
                {
                    if (size < Map.MinSize(n)) continue;
                    var m = new Map(size, n, seed);
                    var gold = m.Starts.Select(st => { int g = 0; for (int y = -11; y <= 11; y++) for (int x = -11; x <= 11; x++) if (m.In(st.x + x, st.y + y) && m.T[m.Idx(st.x + x, st.y + y)] == Terrain.Gold) g += m.Amount[m.Idx(st.x + x, st.y + y)]; return g; }).ToArray();
                    Check(gold.Min() >= 6000, $"size {size} players {n} seed {seed}: a base has only {gold.Min()} gold"); Check(gold.Max() - gold.Min() <= 1300, $"size {size} players {n} seed {seed}: base gold {string.Join(",", gold)}");
                    Check(m.Camps.Count == n, "camps");
                }
    }
    static void AiPays()
    {
        var s = new Sim(Program.Versus(Tribe.Goats, Tribe.Goats, 3, GameMode.Standard)); Run(s, 3000);
        foreach (var p in s.Players.Where(p => !p.Wild))
        {
            Check(p.Wood >= 0 && p.Gold >= 0, "overspent");
            int spent = s.Buildings.Where(b => b.Owner == p.Index).Sum(b => b.Def.Wood) + s.Units.Where(u => u.Owner == p.Index).Skip(Data.StartWorkers).Sum(u => u.Def.Wood / u.Def.Batch);
            Check(spent + p.Wood <= p.WoodGathered + Data.StartWood + 200, $"spent {spent} wood with {p.WoodGathered} gathered");
        }
    }
    static void Ballistics()
    {
        var s = Blank(Tribe.Goats, Tribe.Cows); var m = s.AddUnit(Data.Unit(Tribe.Goats, Role.Melee), 40 * One, 40 * One, 0); var b = s.AddUnit(Data.Unit(Tribe.Goats, Role.Ranged), 41 * One, 40 * One, 0);
        int ma = s.AttackOf(m, null), ba = s.AttackOf(b, null); s.Players[0].Techs |= 1 << (int)Tech.Ballistics;
        Check(s.AttackOf(m, null) == ma, "melee was buffed"); Check(s.AttackOf(b, null) > ba, "ranged was not buffed");
    }
    static int Cross(Tribe t, Action<Sim> build)
    {
        var s = Blank(t, Tribe.Cows); s.Units.Clear(); ClearArea(s, 40, 40, 18); build(s);
        var u = s.AddUnit(Data.Unit(t, Role.Worker), 34 * One, 40 * One, 0);
        s.Step(new() { Cmd(CmdKind.Move, 0, 46 * One, 40 * One, units: u.Id) });
        for (int i = 0; i < 1200; i++) { if (u.X > 45 * One) return i; s.Step(null); }
        return -1;
    }
    static void Rock()
    {
        void Wall(Sim s) { for (int y = 30; y <= 50; y++) s.Map.T[s.Map.Idx(40, y)] = Terrain.Rock; s.Path.Version++; }
        int g = Cross(Tribe.Goats, Wall), c = Cross(Tribe.Sheep, Wall);
        Check(g > 0 && c > 0 && g * 2 < c * 14 / 10, $"goat {g} sheep {c}");
    }
    static void Walls()
    {
        void Ring(Sim s) { for (int y = 23; y <= 57; y++) for (int x = 23; x <= 57; x++) if (Math.Max(Math.Abs(x - 40), Math.Abs(y - 40)) == 17) s.Map.T[s.Map.Idx(x, y)] = Terrain.Water; for (int y = 24; y <= 56; y++) s.AddBuilding(BuildingKind.Wall, 40, y, 1, true); }
        Check(Cross(Tribe.Chickens, Ring) > 0, "chicken was stopped by a wall"); Check(Cross(Tribe.Sheep, Ring) < 0, "sheep walked through a wall");
        var s = Blank(Tribe.Cows, Tribe.Goats); s.Units.Clear(); ClearArea(s, 40, 40, 18); Ring(s);
        var bull = s.AddUnit(Data.Unit(Tribe.Cows, Role.Heavy), 34 * One, 40 * One, 0); bull.Def.ToString();
        s.Step(new() { Cmd(CmdKind.AttackMove, 0, 46 * One, 40 * One, units: bull.Id) });
        for (int i = 0; i < 4000 && bull.X < 45 * One; i++) s.Step(null);
        Check(bull.X >= 45 * One, "heavy could not breach a wall");
    }
    static void Gates()
    {
        int Go(int owner) => Cross(Tribe.Sheep, s => { for (int y = 23; y <= 57; y++) for (int x = 23; x <= 57; x++) if (Math.Max(Math.Abs(x - 40), Math.Abs(y - 40)) == 17 || (x == 40 && y != 40)) s.Map.T[s.Map.Idx(x, y)] = Terrain.Water; s.AddBuilding(BuildingKind.Gate, 40, 40, owner, true); });
        Check(Go(0) > 0, "own gate is shut"); Check(Go(1) < 0, "enemy gate is open");
    }
    static void Economy()
    {
        foreach (var t in Enum.GetValues<Tribe>())
        {
            var s = Blank(t, Tribe.Goats); Run(s, 1200); var p = s.Players[0];
            Check(p.WoodGathered >= 60 && p.GoldGathered >= 60, $"{t} gathered {p.WoodGathered} wood {p.GoldGathered} gold in a minute");
        }
    }
    static void Illegal()
    {
        var s = Blank(Tribe.Goats, Tribe.Cows); var foe = s.Units.First(u => u.Owner == 1); int hq = s.Buildings.First(b => b.Owner == 1).Id; int wood = s.Players[0].Wood;
        s.Step(new() { Cmd(CmdKind.Delete, 0, target: hq, units: foe.Id), Cmd(CmdKind.Train, 0, target: hq), Cmd(CmdKind.Place, 0, 5000, -3, param: 1), Cmd(CmdKind.Place, 0, 40, 40, param: 77), Cmd(CmdKind.Gather, 0, target: -9, units: foe.Id), Cmd(CmdKind.Research, 0, target: hq, param: 500), Cmd(CmdKind.Move, 0, int.MaxValue, int.MinValue, units: s.Units[0].Id), Cmd(CmdKind.Stop, 200), Cmd((CmdKind)99, 0) });
        Run(s, 40); Check(!foe.Dead && s.BuildingById(hq) != null, "touched an enemy"); Check(s.Players[0].Wood >= wood, "spent wood on nothing");
    }
    static void Koth()
    {
        var s = Blank(Tribe.Goats, Tribe.Cows, GameMode.KingOfTheHill); var g = s.AddUnit(Data.Unit(Tribe.Goats, Role.Melee), s.Map.Cx * One, s.Map.Cy * One, 0);
        Run(s, Sim.KothOpenTick - 20); Check(s.Players[0].KothTicks == 0, "scored before the hill opened");
        Run(s, 1020); int held = s.Players[0].KothTicks; Check(held > 900, "no progress while holding");
        var c = s.AddUnit(Data.Unit(Tribe.Cows, Role.Special), s.Map.Cx * One + 3000, s.Map.Cy * One, 1); Run(s, 100); Check(s.Players[0].KothTicks > held, "a healer blocked the hill"); c.Dead = true;
        Run(s, Sim.KothWinTicks); Check(s.Over && s.WinnerTeam == 0, "hill holder did not win");
    }
    static void SurvivalWaves()
    {
        var s = new Sim(new GameConfig { Seed = 4, MapSize = 80, Mode = GameMode.Survival, Slots = { new Slot { Tribe = Tribe.Cows } } });
        Run(s, 60 * 60 * 20); Check(s.Over && s.Wave >= 1, "an undefended base should fall"); Check(s.WinnerTeam == -1, "nobody wins survival");
    }
    static void Alliances()
    {
        var c = new GameConfig { Seed = 2, MapSize = 112, Slots = { new Slot { Team = 0 }, new Slot { Team = 1 }, new Slot { Team = 1 }, new Slot { Team = 0 } } }; var s = new Sim(c);
        s.Step(new() { Cmd(CmdKind.Resign, 1) }); Run(s, 20); Check(!s.Over, "ended with an ally alive"); s.Step(new() { Cmd(CmdKind.Resign, 2) }); Run(s, 20); Check(s.Over && s.WinnerTeam == 0, "allies did not win together");
    }
    static void Performance()
    {
        var c = new GameConfig { Seed = 8, MapSize = 144 }; for (int i = 0; i < 6; i++) c.Slots.Add(new Slot { Tribe = (Tribe)(i % 5), Team = i, Ai = true });
        // Worst case: six full armies meeting in the middle of the biggest map.
        var s = new Sim(c); var sw = new Stopwatch(); int most = 0; const int n = 1500; Run(s, 1500);
        for (int i = 0; i < 6; i++) for (int k = 0; k < 90; k++) { var u = s.AddUnit(Data.Unit((Tribe)(i % 5), (Role)(1 + k % 3)), s.Map.Starts[i].x * One + (k % 10 - 5) * 900, s.Map.Starts[i].y * One + (k / 10 - 4) * 900, i); s.SetOrder(u, new Order { Kind = OrderKind.AttackMove, X = s.Map.Cx * One, Y = s.Map.Cy * One, X2 = s.Map.Cx * One, Y2 = s.Map.Cy * One }); }
        sw.Start(); for (int i = 0; i < n && !s.Over; i++) { s.Step(null); most = Math.Max(most, s.Units.Count); } sw.Stop();
        double ms = sw.Elapsed.TotalMilliseconds / n; Check(ms < 10, $"{ms:0.0} ms per tick"); Console.WriteLine($"     6 AIs, 144 map: {ms:0.00} ms per tick, peak {most} units");
    }

    // ------------------------------------------------------------------ networking
    sealed class Match
    {
        public FakeNet Net = new(); public FakeNet.End Wire; public HostSession Host; public List<ClientSession> Clients = new(); public List<string> Chat = new(); readonly Random r = new(3);
        public Match(int clients, double delay = 0.06, double jitter = 0.09)
        {
            Wire = Net.Host(); Host = new HostSession(Wire, "Host", Tribe.Goats) { OnChat = (a, b) => Chat.Add(b) }; Host.Lobby.MapSize = 80;
            for (int i = 0; i < clients; i++) Host.AddOpen(i + 1);
            for (int i = 0; i < clients; i++) Clients.Add(new ClientSession(Net.Join(Wire, delay * (i + 1), jitter), "C" + i, (Tribe)(i + 1)));
            Pump(2, false); foreach (var (c, i) in Clients.Select((c, i) => (c, i))) { Check(c.Error == null && c.Welcomed, "client could not join: " + c.Error); c.SetMySlot((Tribe)(i + 1), i + 1, true); }
            Pump(1, false); Check(Host.WhyNotStart() == null, Host.WhyNotStart()); Host.Start(11); Pump(2, false); Check(Clients.All(c => c.Started), "client did not start");
        }
        public void Pump(double seconds, bool play)
        {
            for (double t = 0; t < seconds; t += 1 / 60.0)
            {
                Net.Now += 1 / 60.0; Host.Update(1 / 60.0); foreach (var c in Clients) c.Update(1 / 60.0);
                if (!play) continue;
                foreach (var c in RandomPlay(r, Host.Player.Sim, 0)) Host.Issue(c);
                foreach (var cl in Clients) if (cl.Started) foreach (var c in RandomPlay(r, cl.Player.Sim, cl.MySlot)) cl.Issue(c);
            }
        }
        public void AssertSync()
        {
            Pump(3, false); int target = Host.Player.Sim.Tick; uint want = Host.Player.Sim.Checksum();
            foreach (var c in Clients.Where(c => c.Error == null))
            {
                Check(target - c.Player.Sim.Tick < 25, $"client is {target - c.Player.Sim.Tick} ticks behind");
                var again = new TurnPlayer(GoatSociety.Sim.Wire.UnpackHistory(GoatSociety.Sim.Wire.PackHistory(c.Player.History))); while (again.Buffered > 0) again.StepOne();
                Check(again.Sim.Checksum() == c.Player.Sim.Checksum(), "client history does not reproduce its state");
                var h = Host.Player.History; var cut = new History { Config = h.Config }; foreach (var (t, l) in h.Turns) if (t <= c.Player.Sim.Tick) cut.Turns.Add((t, l)); cut.Tick = c.Player.Sim.Tick;
                var host = new TurnPlayer(cut); while (host.Buffered > 0) host.StepOne();
                Check(host.Sim.Checksum() == c.Player.Sim.Checksum(), "client state differs from the host");
            }
        }
    }
    static void Lockstep() { var m = new Match(2); m.Pump(120, true); m.AssertSync(); Check(!m.Chat.Any(c => c.Contains("sync")), "desync reported"); }
    static void Spoof()
    {
        var m = new Match(1); int hq = m.Host.Player.Sim.Buildings.First(b => b.Owner == 0).Id;
        m.Clients[0].Issue(new Command { Kind = CmdKind.Resign, Player = 0, Target = hq }); m.Pump(2, false);
        Check(!m.Host.Player.Sim.Players[0].Defeated, "client resigned for the host"); Check(m.Host.Player.Sim.Players[1].Defeated, "command was not applied to its sender");
    }
    static void Rejoin()
    {
        var m = new Match(2); m.Pump(20, true); var old = m.Clients[1]; old.Close(); m.Clients.RemoveAt(1); m.Pump(10, true);
        var back = new ClientSession(m.Net.Join(m.Wire, 0.05, 0.05), "C1", Tribe.Cows, old.Token); m.Clients.Add(back); m.Pump(15, true);
        Check(back.Started && back.MySlot == 2, "did not get the old slot back"); Check(!m.Host.Player.Sim.Players[2].IsAi, "still AI"); m.AssertSync();
        var stranger = new ClientSession(m.Net.Join(m.Wire, 0.05, 0), "X", Tribe.Cows); m.Clients.Add(stranger); m.Pump(2, false); Check(stranger.Error != null, "a stranger joined a running game");
    }
    static void Takeover()
    {
        var m = new Match(1); m.Pump(5, false); m.Clients[0].Close(); var token = m.Clients[0].Token; m.Clients.Clear(); m.Pump(25, false);
        Check(m.Host.Player.Sim.Players[1].IsAi, "AI did not take over"); m.Clients.Add(new ClientSession(m.Net.Join(m.Wire, 0.05, 0), "C0", Tribe.Cows, token)); m.Pump(5, false);
        Check(!m.Host.Player.Sim.Players[1].IsAi, "player did not get control back"); m.AssertSync();
    }
    static void Desync()
    {
        var m = new Match(1); m.Pump(5, true); m.Clients[0].Player.Sim.Players[1].Gold += 1; m.Pump(15, true);
        Check(m.Chat.Any(c => c.Contains("out of sync")), "desync went unnoticed"); m.AssertSync();
    }
    static void Garbage()
    {
        var m = new Match(1); var r = new Random(6); var bad = m.Net.Join(m.Wire, 0.01, 0);
        for (int i = 0; i < 300; i++) { var d = new byte[r.Next(0, 60)]; r.NextBytes(d); bad.Send(0, d); if (i % 40 == 0) { m.Pump(0.2, false); if (bad.Links.Count == 0) bad = m.Net.Join(m.Wire, 0.01, 0); } }
        m.Pump(5, true); m.AssertSync();
    }
}
