using System;
using System.Collections.Generic;

namespace GoatSociety.Sim;

public sealed class Slot
{
    public string Name = "Player";
    public Tribe Tribe;
    public int Team;
    public bool Ai;
    public Difficulty Difficulty = Difficulty.Normal;
}

public sealed class GameConfig
{
    public int Seed = 1, MapSize = 96;
    public GameMode Mode;
    public Difficulty WaveDifficulty = Difficulty.Normal;
    public List<Slot> Slots = new();
}

/// <summary>
/// The whole game, advanced one fixed tick at a time. Given the same config and commands it always produces
/// the same result, which is what multiplayer, replays, saves and balance testing are all built on.
/// </summary>
public sealed partial class Sim
{
    public const int One = Data.One, TPS = Data.TPS;
    public const int KothRadius = 6, KothWinTicks = 180 * TPS, KothOpenTick = 300 * TPS;

    public readonly GameConfig Config;
    public readonly Map Map;
    public readonly Pathing Path;
    public readonly Rng Rng;
    public readonly Player[] Players;                    // the last one is always the wild herd
    public readonly List<Unit> Units = new();
    public readonly List<Building> Buildings = new();
    public readonly List<Projectile> Shots = new();
    public readonly List<GameEvent> Events = new();
    public int Tick;
    public bool Over; public int WinnerTeam = -1;
    public const int HillGuardRadius = 14; public int KothHolder = -1; public bool KothContested;
    public int Wave, NextWaveTick;
    public readonly int WildIndex, TeamCount;
    public readonly byte[][] Vis;                        // per team: 0 unseen, 1 explored, 2 visible

    readonly List<Entity> ents = new() { null };         // index = id
    readonly int[] mud;                                  // bitmask of teams whose mud covers a tile

    public Sim(GameConfig cfg)
    {
        Config = cfg;
        int n = cfg.Slots.Count;
        Map = new Map(cfg.MapSize, n, cfg.Seed);
        Rng = new Rng((ulong)(uint)cfg.Seed ^ 0xBAAAUL);
        WildIndex = n;
        Players = new Player[n + 1];
        int maxTeam = 0;
        for (int i = 0; i < n; i++)
        {
            var s = cfg.Slots[i];
            int team = cfg.Mode == GameMode.Survival ? 0 : Math.Clamp(s.Team, 0, 7);
            maxTeam = Math.Max(maxTeam, team);
            Players[i] = new Player { Index = i, Team = team, Tribe = s.Tribe, Def = Data.Tribes[(int)s.Tribe], Name = s.Name, IsAi = s.Ai, Difficulty = s.Difficulty, Wood = Data.StartWood, Gold = Data.StartGold };
            if (s.Ai) Players[i].Ai = new Ai(this, Players[i]);
        }
        TeamCount = maxTeam + 2;
        Players[n] = new Player { Index = n, Team = maxTeam + 1, Wild = true, Name = "Wild Herd", Def = Data.Tribes[0], Wood = 0, Gold = 0 };
        Vis = new byte[TeamCount][];
        for (int t = 0; t < TeamCount; t++) Vis[t] = new byte[Map.W * Map.H];
        mud = new int[Map.W * Map.H];
        Path = new Pathing(this);
        InitGrid();

        for (int i = 0; i < n; i++)
        {
            var (sx, sy) = Map.Starts[i];
            var hq = AddBuilding(BuildingKind.HQ, sx - 2, sy - 2, i, true);
            int fx = sx * 2 <= Map.W ? 1 : -1, fy = sy * 2 <= Map.H ? 1 : -1;
            for (int k = 0; k < Data.StartWorkers; k++)
            {
                var u = AddUnit(Data.Unit(Players[i].Tribe, Role.Worker), sx * One + fx * (4 * One + One / 2), sy * One + fy * ((k - 2) * One + One / 2), i);
                SetOrder(u, new Order { Kind = OrderKind.Gather, Target = NearestResource(u.X, u.Y, k < 2 ? Terrain.Forest : Terrain.Gold, 20) });
            }
        }
        foreach (var c in Map.Camps)
            for (int k = 0; k < 3; k++)
                AddUnit(Data.Unit((Tribe)Rng.Range(0, 4), k == 2 ? Role.Ranged : Role.Melee), (c.X - 1 + k) * One + One / 2, c.Y * One + One / 2, WildIndex);
        NextWaveTick = (cfg.WaveDifficulty == Difficulty.Easy ? 210 : cfg.WaveDifficulty == Difficulty.Hard ? 120 : 165) * TPS;
        UpdateVision(); UpdateFood();
    }

    // ------------------------------------------------------------------ lookup
    public Entity Get(int id) => id > 0 && id < ents.Count && ents[id] is { Dead: false } e ? e : null;
    public Building BuildingById(int id) => id > 0 && id < ents.Count && ents[id] is Building { Dead: false } b ? b : null;
    public int TeamOf(Entity e) => Players[e.Owner].Team;
    public bool Hostile(int ownerA, int ownerB) => Players[ownerA].Team != Players[ownerB].Team;
    public bool Visible(int team, int x, int y) { int tx = x >> 10, ty = y >> 10; return Map.In(tx, ty) && Vis[team][Map.Idx(tx, ty)] == 2; }
    public void Emit(EventKind k, int x, int y, int owner, int a = 0, int b = 0, string text = null) => Events.Add(new GameEvent { Kind = k, X = x, Y = y, Owner = owner, A = a, B = b, Text = text });

    static int RadiusOf(Entity e) => e is Unit u ? u.Def.Radius : 0;

    /// <summary>Gap between two entities' edges; buildings are treated as rectangles.</summary>
    public static int Gap(Unit a, Entity e)
    {
        if (e is Building b)
        {
            int l = b.TX * One, t = b.TY * One, r = l + b.Def.W * One, d = t + b.Def.H * One;
            int cx = Math.Clamp(a.X, l, r), cy = Math.Clamp(a.Y, t, d);
            return FMath.Dist(a.X - cx, a.Y - cy) - a.Def.Radius;
        }
        return FMath.Dist(a.X - e.X, a.Y - e.Y) - a.Def.Radius - RadiusOf(e);
    }

    // ------------------------------------------------------------------ creation
    public Unit AddUnit(UnitDef d, int x, int y, int owner)
    {
        var u = new Unit { Def = d, Id = ents.Count, Owner = owner, X = x, Y = y, PrevX = x, PrevY = y, Hp = d.Hp, MaxHp = d.Hp, AnchorX = x, AnchorY = y };
        ents.Add(u); Units.Add(u);
        Players[owner].UnitsMade++;
        return u;
    }

    public Building AddBuilding(BuildingKind k, int tx, int ty, int owner, bool done)
    {
        var d = Data.Building(k);
        int hp = d.Hp * Players[owner].Def.BuildingHpPct / 100;
        var b = new Building { Kind = k, Def = d, Id = ents.Count, Owner = owner, TX = tx, TY = ty, X = tx * One + d.W * One / 2, Y = ty * One + d.H * One / 2, MaxHp = hp, Hp = done ? hp : hp / 10, Done = done, Progress = done ? d.BuildTicks : 0 };
        ents.Add(b); Buildings.Add(b);
        for (int y = 0; y < d.H; y++) for (int x = 0; x < d.W; x++) Map.Occ[Map.Idx(tx + x, ty + y)] = b.Id;
        PassabilityChanged();
        foreach (var u in Units) if (!u.Dead) Unstick(u);
        if (done) RebuildMud();
        return b;
    }

    void PassabilityChanged()
    {
        Path.Version++;
        Path.GatesExist = false;
        foreach (var b in Buildings) if (b.Kind == BuildingKind.Gate && !b.Dead) { Path.GatesExist = true; break; }
    }

    void RebuildMud()
    {
        Array.Clear(mud);
        foreach (var b in Buildings)
        {
            if (b.Dead || !b.Done || Players[b.Owner].Def.MudSlowPct == 0 || b.Kind is BuildingKind.Wall or BuildingKind.Gate) continue;
            for (int y = b.TY - 3; y < b.TY + b.Def.H + 3; y++) for (int x = b.TX - 3; x < b.TX + b.Def.W + 3; x++)
                if (Map.In(x, y)) mud[Map.Idx(x, y)] |= 1 << Players[b.Owner].Team;
        }
    }
    public bool HasMud(int x, int y) => mud[Map.Idx(x, y)] != 0;

    public Mover MoverOf(Unit u)
    {
        var t = Data.Tribes[(int)u.Def.Tribe];
        return (t.ClimbsRock ? Mover.ClimbsRock : 0) | (t.HopsWalls ? Mover.HopsWalls : 0);
    }

    void Unstick(Unit u)
    {
        var mv = MoverOf(u); int team = TeamOf(u);
        if (Path.Passable(u.X >> 10, u.Y >> 10, mv, team)) return;
        if (Path.NearestOpen(u.X >> 10, u.Y >> 10, mv, team) is { } p) { u.X = p.x * One + One / 2; u.Y = p.y * One + One / 2; u.WpTick = -1000; }
    }

    // ------------------------------------------------------------------ derived stats
    public int AttackOf(Unit u, Entity target)
    {
        var p = Players[u.Owner];
        int pct = 100 + u.Rank * 8 + (p.Has(Tech.Weapons1) ? 15 : 0) + (p.Has(Tech.Weapons2) ? 15 : 0);
        if (u.Def.Role == Role.Ranged && p.Has(Tech.Ballistics)) pct += 15;
        pct += FlockBonus(u);
        if (u.AbilityUntil > Tick) pct += u.Def.Ability.AttackPct;
        if (u.Def.ChargePct > 0 && Tick - u.ChargedAt > 3 * TPS) pct += u.Def.ChargePct;
        return u.Def.Atk * pct / 100;
    }
    int FlockBonus(Unit u)
    {
        var p = Players[u.Owner];
        if (p.Def.FlockPct == 0) return 0;
        return p.Def.FlockPct * (p.Has(Tech.Unique) ? 3 : 2) / 2 * Math.Min(u.Flock, 6) / 6;
    }
    public int ArmorOf(Entity e)
    {
        if (e is not Unit u) return 4;
        var p = Players[u.Owner];
        return u.Def.Armor + u.Rank + (p.Has(Tech.Armor1) ? 2 : 0) + (p.Has(Tech.Armor2) ? 3 : 0) + FlockBonus(u) / 6 + (u.AbilityUntil > Tick ? u.Def.Ability.Armor : 0);
    }
    public int SpeedOf(Unit u)
    {
        var p = Players[u.Owner];
        int pct = 100;
        if (u.AbilityUntil > Tick) pct += u.Def.Ability.SpeedPct;
        if (u.HasteUntil > Tick) pct += 18;
        if (p.Def.ClimbsRock && p.Has(Tech.Unique)) pct += 12;
        if (u.SlowUntil > Tick) pct -= 25;
        int m = mud[Map.Idx(u.X >> 10, u.Y >> 10)];
        if (m != 0 && (m & ~(1 << p.Team)) != 0) pct -= 30;
        return u.Def.Speed * Math.Max(pct, 35) / 100;
    }
    public int RangeOf(Unit u) => u.Def.Range + (u.Def.Role == Role.Ranged && Players[u.Owner].Has(Tech.Ballistics) ? One * 3 / 4 : 0);
    public int TrainTicksOf(Player p, UnitDef d) => d.TrainTicks * (p.Tribe == Tribe.Chickens && p.Has(Tech.Unique) ? 75 : 100) / 100;

    /// <summary>All damage goes through here. Armour gives diminishing returns, so it never makes a unit immune.</summary>
    void Damage(Entity t, int amount, UnitDef from, int attackerId, int owner)
    {
        if (t.Dead) return;
        var cls = t is Unit tu ? tu.Def.Class : ArmorClass.Building;
        if (from != null) amount = amount * (100 + from.BonusPct[(int)cls]) / 100;
        int armor = ArmorOf(t);
        amount = Math.Max(1, amount * 20 / (20 + armor));
        if (Config.Mode == GameMode.KingOfTheHill && t is Unit && Players[t.Owner].Def.HillGuardPct is > 0 and var guard && FMath.Dist2(t.X - Map.Cx * One, t.Y - Map.Cy * One) < (long)HillGuardRadius * HillGuardRadius * One * One)
            amount = Math.Max(1, amount * (100 - guard) / 100);
        t.Hp -= amount;
        if (t is Unit u)
        {
            u.LastHurt = Tick;
            if (from != null && from.SlowPct > 0) u.SlowUntil = Tick + 2 * TPS;
            // Being shot at wakes idle fighters even if the shooter is beyond their usual reach.
            if (u.Def.Combat && u.Target == 0 && u.Order.Kind is OrderKind.None && Get(attackerId) is Unit au && Hostile(au.Owner, u.Owner)) u.Target = attackerId;
        }
        else if (t is Building b)
        {
            if (Tick - b.LastHurt > 10 * TPS) Emit(EventKind.UnderAttack, b.X, b.Y, b.Owner);
            b.LastHurt = Tick;
        }
        if (t.Hp > 0) return;
        t.Hp = 0;
        Kill(t);
        if (owner >= 0 && Hostile(owner, t.Owner))
        {
            var op = Players[owner];
            if (t is Building) op.Razed++; else op.Kills++;
            if (Get(attackerId) is Unit a && a.Rank < 3 && ++a.Kills >= (a.Rank + 1) * (a.Rank + 2) / 2 * 3)
            {
                a.Rank++; int gain = a.Def.Hp * 8 / 100; a.MaxHp += gain; a.Hp += gain;
            }
        }
    }

    void Kill(Entity e)
    {
        if (e.Dead) return;
        e.Dead = true;
        if (e is Unit u) { Players[u.Owner].UnitsLost++; Emit(EventKind.UnitDied, u.X, u.Y, u.Owner, u.Def.Index, u.Id); return; }
        var b = (Building)e;
        for (int y = 0; y < b.Def.H; y++) for (int x = 0; x < b.Def.W; x++) Map.Occ[Map.Idx(b.TX + x, b.TY + y)] = 0;
        PassabilityChanged(); RebuildMud();
        Emit(EventKind.BuildingDied, b.X, b.Y, b.Owner, (int)b.Kind, b.Id);
    }

    void SplashDamage(int x, int y, int radius, int amount, UnitDef from, int attackerId, int owner, int mainTarget)
    {
        int reach = (radius >> 10) + 2;
        ForNear(x, y, reach, o =>
        {
            if (o.Id == mainTarget || !Hostile(owner, o.Owner)) return;
            int d = FMath.Dist(o.X - x, o.Y - y) - o.Def.Radius;
            if (d <= radius) Damage(o, amount * (d <= radius / 2 ? 70 : 45) / 100, from, attackerId, owner);
        });
        if (from is { Suicide: true })
            foreach (var b in Buildings)
                if (!b.Dead && b.Id != mainTarget && Hostile(owner, b.Owner) && Math.Abs(b.X - x) < radius + b.Def.W * One / 2 && Math.Abs(b.Y - y) < radius + b.Def.H * One / 2)
                    Damage(b, amount / 2, from, attackerId, owner);
    }

    // ------------------------------------------------------------------ main loop
    public void Step(List<Command> commands)
    {
        Events.Clear();
        if (Over) return;
        if (commands != null) foreach (var c in commands) Apply(c);
        Tick++;
        foreach (var u in Units) { u.PrevX = u.X; u.PrevY = u.Y; }
        RebuildGrid();
        foreach (var p in Players) if (p.Ai != null && !p.Defeated) p.Ai.Update();
        if (clearedTiles && Tick % 100 == 0) { clearedTiles = false; Path.Version++; }
        if (Tick % 10 == 0) UpdateAuras();
        for (int i = 0; i < Units.Count; i++) if (!Units[i].Dead) UpdateUnit(Units[i]);
        Separate();
        for (int i = 0; i < Buildings.Count; i++) if (!Buildings[i].Dead) UpdateBuilding(Buildings[i]);
        UpdateShots();
        Units.RemoveAll(u => u.Dead);
        Buildings.RemoveAll(b => b.Dead);
        UpdateFood();
        if (Tick % 5 == 0) UpdateVision();
        UpdateCamps();
        if (Config.Mode == GameMode.KingOfTheHill) UpdateKoth();
        if (Config.Mode == GameMode.Survival) UpdateSurvival();
        CheckOver();
    }

    void UpdateFood()
    {
        foreach (var p in Players) { p.Food = 0; p.FoodCap = 0; }
        foreach (var u in Units) Players[u.Owner].Food += u.Def.Food;
        foreach (var b in Buildings)
        {
            var p = Players[b.Owner];
            if (b.Done) p.FoodCap += b.Def.Food;
            // Only the unit in progress reserves food, so queues can be planned ahead of the next farm.
            if (b.Queue.Count > 0 && b.Queue[0] >= 0 && b.QueueProgress > 0) { var d = Data.Unit(p.Tribe, (Role)b.Queue[0]); p.Food += d.Food * d.Batch; }
        }
        foreach (var p in Players) p.FoodCap = Math.Min(p.FoodCap, Data.FoodMax);
    }

    void UpdateVision()
    {
        foreach (var v in Vis) for (int i = 0; i < v.Length; i++) if (v[i] == 2) v[i] = 1;
        foreach (var u in Units) if (!Players[u.Owner].Wild) Reveal(Vis[TeamOf(u)], u.X >> 10, u.Y >> 10, u.Def.Sight);
        foreach (var b in Buildings) Reveal(Vis[TeamOf(b)], b.X >> 10, b.Y >> 10, b.Done ? b.Def.Sight : 2);
    }
    void Reveal(byte[] v, int cx, int cy, int r)
    {
        int r2 = r * r + r;
        for (int y = Math.Max(0, cy - r); y <= Math.Min(Map.H - 1, cy + r); y++)
            for (int x = Math.Max(0, cx - r); x <= Math.Min(Map.W - 1, cx + r); x++)
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r2) v[y * Map.W + x] = 2;
    }

    // ------------------------------------------------------------------ modes
    void UpdateCamps()
    {
        if (Tick % 10 != 0) return;
        foreach (var c in Map.Camps)
        {
            int holder = -1; bool contested = false;
            foreach (var u in Units)
            {
                if (!u.Def.Combat || FMath.Dist2(u.X - (c.X * One + One / 2), u.Y - (c.Y * One + One / 2)) > (long)(Camp.Radius * One) * (Camp.Radius * One)) continue;
                if (holder < 0) holder = u.Owner; else if (Hostile(holder, u.Owner)) contested = true;
            }
            if (contested || holder < 0 || Players[holder].Wild || (c.Owner >= 0 && !Hostile(holder, c.Owner))) { c.Progress = 0; c.Capturing = -1; continue; }
            if (c.Capturing != holder) { c.Capturing = holder; c.Progress = 0; }
            c.Progress += 10;
            if (c.Progress >= Camp.CaptureTicks) { c.Owner = holder; c.Progress = 0; c.Capturing = -1; Emit(EventKind.CampTaken, c.X * One, c.Y * One, holder); }
        }
        if (Tick % (6 * TPS) == 0) foreach (var c in Map.Camps) if (c.Owner >= 0 && !Players[c.Owner].Defeated) { Players[c.Owner].Gold += 4; Players[c.Owner].Wood += 3; }
    }

    void UpdateKoth()
    {
        if (Tick % 5 != 0) return;
        KothHolder = -1; KothContested = false;
        long r2 = (long)(KothRadius * One) * (KothRadius * One);
        int cx = Map.Cx * One, cy = Map.Cy * One;
        foreach (var u in Units)
        {
            if (!u.Def.Combat || Players[u.Owner].Wild || FMath.Dist2(u.X - cx, u.Y - cy) > r2) continue;
            int t = TeamOf(u);
            if (KothHolder < 0) KothHolder = t; else if (KothHolder != t) { KothContested = true; }
        }
        if (KothHolder < 0 || KothContested || Tick < KothOpenTick) return;   // a late opening keeps it from being a footrace
        foreach (var p in Players) if (!p.Wild && p.Team == KothHolder) { p.KothTicks += 5; if (p.KothTicks >= KothWinTicks) { Over = true; WinnerTeam = KothHolder; } }
    }

    void UpdateSurvival()
    {
        if (Tick < NextWaveTick) return;
        Wave++;
        var df = Config.WaveDifficulty;
        int gap = (df == Difficulty.Easy ? 75 : df == Difficulty.Hard ? 50 : 60) * TPS;
        NextWaveTick = Tick + gap;
        int humans = 0; foreach (var p in Players) if (!p.Wild && !p.Defeated) humans++;
        // Each wave has a budget that grows a little faster than linearly, scaled by how many players are defending.
        int budget = (df == Difficulty.Easy ? 170 : df == Difficulty.Hard ? 330 : 240) + Wave * (df == Difficulty.Easy ? 65 : df == Difficulty.Hard ? 135 : 95) + Wave * Wave * (df == Difficulty.Easy ? 4 : df == Difficulty.Hard ? 11 : 7);
        budget = budget * (60 + 40 * humans) / 100;
        var tribe = (Tribe)Rng.Range(0, 4);
        int side = Rng.Range(0, 3), spawned = 0;
        bool boss = Wave % 5 == 0;
        while (budget > 0 && spawned < 140)
        {
            int roll = Rng.Range(0, 99);
            var role = Wave >= 6 && roll < 12 ? Role.Siege : Wave >= 4 && roll < 38 ? Role.Heavy : roll < 65 ? Role.Melee : Role.Ranged;
            var d = Data.Unit(tribe, role);
            budget -= d.Value / d.Batch;
            if (spawned % 12 == 11 && Wave > 3) side = (side + 1) % 4;
            int along = Rng.Range(Map.W * 3 / 10, Map.W * 7 / 10), depth = Rng.Range(1, 3);
            int tx = side == 0 ? along : side == 1 ? along : side == 2 ? depth : Map.W - 1 - depth, ty = side == 0 ? depth : side == 1 ? Map.H - 1 - depth : along;
            if (Path.NearestOpen(tx, ty, Mover.None, TeamCount - 1) is not { } spot) continue;
            var u = AddUnit(d, spot.x * One + One / 2, spot.y * One + One / 2, WildIndex);
            if (boss && spawned == 0) { u.Rank = 3; u.MaxHp = u.Hp = d.Hp * 5; budget -= d.Value * 2; }
            spawned++;
            if (NearestHq(u.X, u.Y) is { } hq) SetOrder(u, new Order { Kind = OrderKind.AttackMove, X = hq.X, Y = hq.Y });
        }
        Emit(EventKind.Wave, 0, 0, WildIndex, Wave, (int)tribe);
    }

    Building NearestHq(int x, int y)
    {
        Building best = null; long bd = long.MaxValue;
        foreach (var b in Buildings) if (b.Kind == BuildingKind.HQ && !b.Dead) { long d = FMath.Dist2(b.X - x, b.Y - y); if (d < bd) { bd = d; best = b; } }
        return best;
    }

    void CheckOver()
    {
        if (Tick % 5 != 0 || Over) return;
        foreach (var p in Players)
        {
            if (p.Wild || p.Defeated) continue;
            bool hq = false;
            foreach (var b in Buildings) if (b.Owner == p.Index && b.Kind == BuildingKind.HQ) { hq = true; break; }
            if (!hq) Defeat(p);
        }
        int alive = -1; bool many = false;
        foreach (var p in Players) if (!p.Wild && !p.Defeated) { if (alive < 0) alive = p.Team; else if (alive != p.Team) many = true; }
        if (Config.Mode == GameMode.Survival) { if (alive < 0) { Over = true; WinnerTeam = -1; } return; }
        bool contestedGame = false;
        for (int i = 1; i < WildIndex; i++) if (Players[i].Team != Players[0].Team) contestedGame = true;
        if (!many && contestedGame) { Over = true; WinnerTeam = alive; }
    }

    void Defeat(Player p)
    {
        p.Defeated = true;
        Emit(EventKind.Defeat, 0, 0, p.Index);
        foreach (var u in Units) if (u.Owner == p.Index) Kill(u);
        for (int i = 0; i < Buildings.Count; i++) if (Buildings[i].Owner == p.Index) Kill(Buildings[i]);
        foreach (var c in Map.Camps) if (c.Owner == p.Index) c.Owner = -1;
    }

    /// <summary>Fingerprint of the game state. Peers compare these to catch a desync within seconds.</summary>
    public uint Checksum()
    {
        uint h = 2166136261;
        void Mix(int v) { h = (h ^ (uint)v) * 16777619; }
        Mix(Tick); Mix((int)Rng.State); Mix((int)(Rng.State >> 32));
        foreach (var p in Players) { Mix(p.Wood); Mix(p.Gold); Mix(p.Techs); Mix(p.KothTicks); }
        foreach (var u in Units) { Mix(u.Id); Mix(u.X); Mix(u.Y); Mix(u.Hp); Mix((int)u.Order.Kind); Mix(u.Target); Mix(u.Cd); }
        foreach (var b in Buildings) { Mix(b.Id); Mix(b.Hp); Mix(b.Progress); Mix(b.QueueProgress); }
        Mix(Shots.Count);
        return h;
    }
}
