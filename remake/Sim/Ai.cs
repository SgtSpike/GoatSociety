using System;
using System.Collections.Generic;

namespace GoatSociety.Sim;

/// <summary>
/// Computer opponent. It lives inside the simulation and plays by the same rules and costs as a human,
/// so every peer computes identical AI moves and nothing about it needs to be sent over the network.
/// </summary>
public sealed class Ai
{
    const int One = Data.One, TPS = Data.TPS;
    readonly Sim s; readonly Player p; readonly Rng rng;
    readonly List<Unit> workers = new(), army = new();
    readonly List<Building> mine = new();
    Building hq;
    bool attacking, charging; int attackStart, lastAttack, nextWave, waves, launchValue;
    int reserveWood, reserveGold;
    int rallyX, rallyY;
    static readonly Tech[] ResearchOrder = { Tech.UnlockHeavy, Tech.Weapons1, Tech.Gathering, Tech.Armor1, Tech.Unique, Tech.UnlockSiege, Tech.Ballistics, Tech.Weapons2, Tech.Armor2 };

    public Ai(Sim sim, Player player)
    {
        s = sim; p = player; rng = new Rng((ulong)(uint)sim.Config.Seed * 7919 + (ulong)player.Index * 104729 + 17);
        nextWave = player.Difficulty == Difficulty.Easy ? 1000 : 850;
    }

    int Period => p.Difficulty == Difficulty.Easy ? 30 : 10;
    void Do(CmdKind k, int x = 0, int y = 0, int target = 0, int param = 0, params int[] units) =>
        s.Apply(new Command { Kind = k, Player = (byte)p.Index, X = x, Y = y, Target = target, Param = param, Units = units });

    public void Update()
    {
        if ((s.Tick + p.Index * 3) % Period != 0) return;
        workers.Clear(); army.Clear(); mine.Clear(); hq = null;
        foreach (var u in s.Units) if (u.Owner == p.Index && !u.Dead) (u.Def.Role == Role.Worker ? workers : army).Add(u);
        foreach (var b in s.Buildings) if (b.Owner == p.Index && !b.Dead) { mine.Add(b); if (b.Kind == BuildingKind.HQ) hq = b; }
        if (hq == null) return;
        int dx = s.Map.Cx * One - hq.X, dy = s.Map.Cy * One - hq.Y, d = Math.Max(1, FMath.Dist(dx, dy));
        rallyX = hq.X + (int)((long)dx * 8 * One / d); rallyY = hq.Y + (int)((long)dy * 8 * One / d);
        reserveWood = reserveGold = 0;
        Economy();
        Construction();
        Research();
        Train();
        Fight();
    }

    // ------------------------------------------------------------------ economy
    int WorkerGoal
    {
        get
        {
            int g = p.Difficulty == Difficulty.Easy ? 13 : p.Difficulty == Difficulty.Hard ? 28 : 22;
            return p.Tribe == Tribe.Cows ? g * 3 / 4 : g;
        }
    }

    void Economy()
    {
        int wood = 0, gold = 0;
        foreach (var w in workers) if (w.Order.Kind == OrderKind.Gather) { if (w.Order.X2 == 1) gold++; else wood++; }
        // Aim for an even split early, then lean on gold as the army grows. Stockpiles tip the balance back.
        int woodPct = s.Tick < 150 * TPS ? 52 : 42;
        if (p.Wood > p.Gold + 350) woodPct -= 22; else if (p.Gold > p.Wood + 350) woodPct += 22;
        int total = Math.Max(1, wood + gold), moved = 0;
        foreach (var w in workers)
        {
            bool idle = w.Order.Kind == OrderKind.None;
            bool wantWood = wood * 100 < woodPct * total;
            if (!idle)
            {
                if (w.Order.Kind != OrderKind.Gather || w.Carrying || moved >= 1 || s.Tick % 100 >= Period) continue;
                if (w.Order.X2 == 1 && wood * 100 < (woodPct - 12) * total) { wantWood = true; gold--; }
                else if (w.Order.X2 == 0 && wood * 100 > (woodPct + 12) * total) { wantWood = false; wood--; }
                else continue;
                moved++;
            }
            int node = FindNode(w, wantWood ? Terrain.Forest : Terrain.Gold);
            if (node < 0) { wantWood = !wantWood; node = FindNode(w, wantWood ? Terrain.Forest : Terrain.Gold); }
            if (node < 0) continue;
            Do(CmdKind.Gather, target: node, units: w.Id);
            if (wantWood) wood++; else gold++;
        }
        if (workers.Count < WorkerGoal && hq.Queue.Count < (p.Wood > 300 ? 2 : 1)) Do(CmdKind.Train, target: hq.Id, param: (int)Role.Worker);
    }

    int FindNode(Unit w, Terrain t)
    {
        int n = s.NearestResource(hq.X, hq.Y, t, 15);
        if (n < 0) foreach (var b in mine) if (b.Done && b.Kind == (t == Terrain.Gold ? BuildingKind.Mine : BuildingKind.Mill) && (n = s.NearestResource(b.X, b.Y, t, 9)) >= 0) break;
        return n >= 0 ? n : s.NearestResource(hq.X, hq.Y, t, 45);
    }

    // ------------------------------------------------------------------ construction
    int Count(BuildingKind k) { int n = 0; foreach (var b in mine) if (b.Kind == k) n++; return n; }

    void Construction()
    {
        int unfinished = 0, pendingFood = 0;
        foreach (var b in mine)
        {
            if (b.Done) { if (b.Hp < b.MaxHp * 7 / 10 && s.Tick - b.LastHurt > 100 && Builder(b) is { } r) Do(CmdKind.Assist, target: b.Id, units: r.Id); continue; }
            unfinished++; pendingFood += b.Def.Food;
            bool staffed = false;
            foreach (var w in workers) if (w.Order.Kind == OrderKind.Build && w.Order.Target == b.Id) { staffed = true; break; }
            if (!staffed && Builder(b) is { } helper) Do(CmdKind.Assist, target: b.Id, units: helper.Id);
        }
        int barracks = Count(BuildingKind.Barracks), range = Count(BuildingKind.Range), academy = Count(BuildingKind.Academy), towers = Count(BuildingKind.Tower);
        int producers = barracks + range + academy, foodStep = Data.Unit(p.Tribe, Role.Melee).Food * Data.Unit(p.Tribe, Role.Melee).Batch + 1;
        if (p.FoodCap + pendingFood < Data.FoodMax && p.Food + 8 + producers * foodStep >= p.FoodCap + pendingFood) { TryBuild(BuildingKind.House, hq.X, hq.Y, 4, 14); if (p.Food + 6 >= p.FoodCap) return; }
        if (unfinished >= (p.Wood > 500 ? 3 : 2)) return;

        bool survival = s.Config.Mode == GameMode.Survival;
        if (Count(BuildingKind.Mill) == 0) { NearResource(BuildingKind.Mill, Terrain.Forest); return; }
        if (barracks == 0) { TryBuild(BuildingKind.Barracks, rallyX, rallyY, 0, 9); return; }
        if (Count(BuildingKind.Mine) == 0 && workers.Count >= 9) { NearResource(BuildingKind.Mine, Terrain.Gold); return; }
        if (range == 0 && workers.Count >= 10) { TryBuild(BuildingKind.Range, rallyX, rallyY, 0, 10); return; }
        if (survival && towers < 2 + s.Wave / 2 && towers < 10) { TryBuild(BuildingKind.Tower, rallyX, rallyY, 0, 9); if (towers < 2) return; }
        if (academy == 0 && army.Count >= 3) { TryBuild(BuildingKind.Academy, hq.X, hq.Y, 4, 13); return; }
        // Follow the resources: when the nearby tiles run dry, put a depot beside the next ones.
        if (s.Tick % 200 < Period)
        {
            int far = 0; Unit fw = null;
            foreach (var w in workers) if (w.Order.Kind == OrderKind.Gather && w.Node >= 0 && DropGap(w.Node, w.Order.X2 == 1) > 9 * One) { far++; fw = w; }
            if (far >= 3 && fw != null)
            {
                bool g = fw.Order.X2 == 1;
                TryBuild(g ? BuildingKind.Mine : BuildingKind.Mill, fw.Node % s.Map.W * One, fw.Node / s.Map.W * One, 1, 6);
                return;
            }
        }
        if (academy == 0) return;
        if (barracks < 2 && p.Wood > 260) { TryBuild(BuildingKind.Barracks, rallyX, rallyY, 0, 11); return; }
        if (towers < 1 && p.Wood > 250) { TryBuild(BuildingKind.Tower, rallyX, rallyY, 0, 8); return; }
        if (range < 2 && p.Wood > 320) { TryBuild(BuildingKind.Range, rallyX, rallyY, 0, 12); return; }
        // Unspent resources win nothing: turn a growing stockpile into more production.
        bool rich = p.Wood > 450 && p.Gold > 350 && p.Food < Data.FoodMax - 40;
        if (rich && barracks + range < 7) TryBuild(barracks <= range ? BuildingKind.Barracks : BuildingKind.Range, rallyX, rallyY, 0, 14);
        else if (towers < 3 && p.Wood > 550) TryBuild(BuildingKind.Tower, hq.X, hq.Y, 4, 9);
    }

    int DropGap(int node, bool gold)
    {
        int x = node % s.Map.W * One, y = node / s.Map.W * One, best = int.MaxValue;
        foreach (var b in mine) if (b.Kind == BuildingKind.HQ || b.Kind == (gold ? BuildingKind.Mine : BuildingKind.Mill)) best = Math.Min(best, FMath.Dist(b.X - x, b.Y - y));
        return best;
    }

    void NearResource(BuildingKind k, Terrain t)
    {
        int n = s.NearestResource(hq.X, hq.Y, t, 30);
        if (n < 0) { TryBuild(k, hq.X, hq.Y, 4, 10); return; }
        TryBuild(k, n % s.Map.W * One, n / s.Map.W * One, 1, 7);
    }

    Unit Builder(Building near) => Builder(near.X, near.Y);
    Unit Builder(int x, int y)
    {
        Unit best = null; long bd = long.MaxValue;
        foreach (var w in workers)
        {
            if (w.Order.Kind is OrderKind.Build || w.Carrying) continue;
            long d = FMath.Dist2(w.X - x, w.Y - y); if (d < bd) { bd = d; best = w; }
        }
        return best;
    }

    void TryBuild(BuildingKind k, int x, int y, int rMin, int rMax)
    {
        var d = Data.Building(k);
        if (s.WhyNotBuild(p, k) is { } why) { if (why[0] == 'N') { reserveWood += d.Wood; reserveGold += d.Gold; } return; }
        var w = Builder(x, y);
        if (w == null) return;
        int cx = (x >> 10) - d.W / 2, cy = (y >> 10) - d.H / 2;
        for (int r = rMin; r <= rMax; r++)
        {
            int start = rng.Range(0, 7), side = 2 * r + 1, ring = r == 0 ? 1 : 8 * r;
            for (int i = 0; i < ring; i++)
            {
                int k2 = (i + start * r) % ring, q = r == 0 ? 0 : k2 / (2 * r), o = r == 0 ? 0 : k2 % (2 * r);
                int tx = cx + (r == 0 ? 0 : q == 0 ? -r + o : q == 1 ? r : q == 2 ? r - o : -r), ty = cy + (r == 0 ? 0 : q == 0 ? -r : q == 1 ? -r + o : q == 2 ? r : r - o);
                if (!Roomy(tx, ty, d) || !s.CanPlace(p.Index, k, tx, ty)) continue;
                Do(CmdKind.Place, tx, ty, param: (int)k, units: w.Id);
                return;
            }
        }
    }
    /// <summary>Keep a lane around every building so the base never seals itself in.</summary>
    bool Roomy(int tx, int ty, BuildingDef d)
    {
        for (int y = ty - 1; y <= ty + d.H; y++) for (int x = tx - 1; x <= tx + d.W; x++)
                if (!s.Map.In(x, y) || s.Map.Occ[s.Map.Idx(x, y)] != 0) return false;
        return true;
    }

    // ------------------------------------------------------------------ research and training
    void Research()
    {
        Building ac = null;
        foreach (var b in mine) if (b.Kind == BuildingKind.Academy && b.Done) ac = b;
        if (ac == null || ac.Queue.Count > 0 || ArmyValue(army) < 250) return;
        foreach (var t in ResearchOrder)
        {
            if (p.Has(t) || s.Researching(p.Index, t)) continue;
            var why = s.WhyNotResearch(p, ac, t);
            if (why == null) Do(CmdKind.Research, target: ac.Id, param: (int)t);
            else if (why[0] == 'N' && p.Difficulty != Difficulty.Easy) { reserveWood += Data.GetTech(t).Wood / 2; reserveGold += Data.GetTech(t).Gold / 2; }
            return;
        }
    }

    static int Weight(Role r) => r switch { Role.Melee => 10, Role.Ranged => 10, Role.Heavy => 11, Role.Siege => 3, Role.Special => 2, _ => 0 };

    void Train()
    {
        if (!attacking && p.Food >= Data.FoodMax - 12) return;
        Span<int> have = stackalloc int[6];
        foreach (var u in army) have[(int)u.Def.Role] += u.Def.Value / u.Def.Batch;
        // Lean towards whatever beats the enemy's current mix: heavy > ranged > melee > heavy.
        Span<int> weight = stackalloc int[6]; for (int i = 0; i < 6; i++) weight[i] = Weight((Role)i) * 10;
        if (p.Difficulty != Difficulty.Easy)
        {
            int fm = 0, fr = 0, fh = 0;
            foreach (var u in s.Units)
            {
                if (!s.Hostile(u.Owner, p.Index)) continue;
                int v = u.Def.Value / u.Def.Batch;
                if (u.Def.Role == Role.Melee) fm += v; else if (u.Def.Role == Role.Ranged) fr += v; else if (u.Def.Role == Role.Heavy) fh += v;
            }
            int all = fm + fr + fh + 300;
            weight[(int)Role.Melee] += 140 * fh / all; weight[(int)Role.Ranged] += 140 * fm / all; weight[(int)Role.Heavy] += 180 * fr / all;
        }
        foreach (var b in mine) foreach (int q in b.Queue) if (q > 0) have[q] += Data.Unit(p.Tribe, (Role)q).Value;
        foreach (var b in mine)
        {
            if (!b.Done || b.Def.Trains.Length == 0 || b.Kind == BuildingKind.HQ || b.Queue.Count >= (p.Wood > 500 && p.Gold > 500 ? 3 : 2)) continue;
            Role pick = Role.Worker; int bs = int.MaxValue;
            foreach (var r in b.Def.Trains)
            {
                var why = s.WhyNotTrain(p, b, r);
                if (why != null && why[0] != 'N') continue;
                if (r == Role.Special && (army.Count < 6 || b.Queue.Count > 0)) continue;
                int score = have[(int)r] * 1000 / weight[(int)r] + rng.Range(0, 200);
                if (score < bs) { bs = score; pick = r; }
            }
            if (pick == Role.Worker) continue;
            var d = Data.Unit(p.Tribe, pick);
            if (p.Wood - d.Wood < reserveWood || p.Gold - d.Gold < reserveGold) continue;
            Do(CmdKind.Train, target: b.Id, param: (int)pick);
            have[(int)pick] += d.Value;
            if (!b.HasRally) Do(CmdKind.Rally, rallyX, rallyY, b.Id);
        }
    }

    // ------------------------------------------------------------------ war
    static int ArmyValue(List<Unit> l) { int v = 0; foreach (var u in l) v += u.Def.Value / u.Def.Batch * (40 + 60 * u.Hp / u.MaxHp) / 100; return v; }
    int EnemyValue(int x, int y, int radius)
    {
        int v = 0;
        foreach (var u in s.Units) if (u.Def.Combat && s.Hostile(u.Owner, p.Index) && FMath.Dist2(u.X - x, u.Y - y) < (long)radius * radius) v += u.Def.Value / u.Def.Batch * (40 + 60 * u.Hp / u.MaxHp) / 100;
        return v;
    }

    void Send(List<Unit> who, int x, int y, bool force)
    {
        var ids = new List<int>();
        foreach (var u in who)
        {
            if (!force && u.Order.Kind == OrderKind.AttackMove && FMath.Dist2(u.Order.X2 - x, u.Order.Y2 - y) < 9L * One * One) continue;
            if (FMath.Dist2(u.X - x, u.Y - y) < 25L * One * One && u.Order.Kind == OrderKind.None) continue;
            ids.Add(u.Id);
        }
        if (ids.Count > 0) Do(CmdKind.AttackMove, x, y, units: ids.ToArray());
    }

    void Fight()
    {
        if (army.Count == 0) { attacking = false; return; }
        if (p.Difficulty != Difficulty.Easy)
            foreach (var u in army) if (u.Def.Ability != null && s.Tick >= u.AbilityReady && s.Tick - u.LastFight < 20) Do(CmdKind.Ability, units: u.Id);

        // Defence comes first: anything hostile near a building pulls everyone who is not already far away on an attack.
        Unit threat = null; long td = long.MaxValue;
        foreach (var u in s.Units)
        {
            if (!u.Def.Combat || !s.Hostile(u.Owner, p.Index)) continue;
            long d = FMath.Dist2(u.X - hq.X, u.Y - hq.Y);
            if (d >= td || d > 26L * 26 * One * One) continue;
            foreach (var b in mine) if (FMath.Dist2(u.X - b.X, u.Y - b.Y) < 11L * 11 * One * One) { td = d; threat = u; break; }
        }
        int value = ArmyValue(army);
        if (threat != null)
        {
            var home = army.FindAll(u => !attacking || FMath.Dist2(u.X - hq.X, u.Y - hq.Y) < 30L * 30 * One * One);
            Send(home, threat.X, threat.Y, false);
            if (!attacking) return;
        }
        if (s.Config.Mode == GameMode.Survival) { if (threat == null) Send(army, rallyX, rallyY, false); return; }
        if (s.Config.Mode == GameMode.KingOfTheHill) { Hill(value); return; }

        if (attacking)
        {
            if (value < launchValue * 35 / 100 && p.Food < Data.FoodMax * 3 / 4) { attacking = false; lastAttack = s.Tick; nextWave = Math.Min(nextWave * 135 / 100, 2600); Send(army, rallyX, rallyY, true); return; }
            if (Target() is { } goal) Reinforce(goal.X, goal.Y);
            return;
        }
        int foe = 0;
        if (Target() is { } tgt)
        {
            foreach (var u in s.Units) if (u.Def.Combat && u.Owner == tgt.Owner) foe += u.Def.Value / u.Def.Batch;
            bool strong = value >= nextWave && value * 100 >= foe * (p.Difficulty == Difficulty.Easy ? 130 : 105);
            bool bored = s.Tick - lastAttack > 240 * TPS && value >= nextWave * 6 / 10;
            if (strong || bored || p.Food >= Data.FoodMax - 16) { attacking = true; attackStart = s.Tick; launchValue = value; waves++; Send(army, tgt.X, tgt.Y, true); return; }
        }
        if (value > 430 && Camp() is { } c) { Send(army, c.X * One + 512, c.Y * One + 512, false); return; }
        Send(army, rallyX, rallyY, false);
    }

    /// <summary>Fresh units gather at home and leave together, rather than trickling into the enemy one by one.</summary>
    void Reinforce(int x, int y)
    {
        var fresh = army.FindAll(u => FMath.Dist2(u.X - hq.X, u.Y - hq.Y) < 14L * 14 * One * One);
        var gone = army.FindAll(u => FMath.Dist2(u.X - hq.X, u.Y - hq.Y) >= 14L * 14 * One * One);
        Send(gone, x, y, false);
        bool go = ArmyValue(fresh) >= 380 || fresh.Exists(u => u.Order.Kind == OrderKind.AttackMove && FMath.Dist2(u.Order.X2 - x, u.Order.Y2 - y) < 9L * One * One);
        Send(fresh, go ? x : rallyX, go ? y : rallyY, false);
    }

    Camp Camp()
    {
        Camp best = null; long bd = 40L * 40 * One * One;
        foreach (var c in s.Map.Camps)
        {
            if (c.Owner >= 0 && !s.Hostile(c.Owner, p.Index)) continue;
            long d = FMath.Dist2(c.X * One - hq.X, c.Y * One - hq.Y);
            if (d < bd) { bd = d; best = c; }
        }
        return best;
    }

    Building Target()
    {
        long ax = 0, ay = 0; foreach (var u in army) { ax += u.X; ay += u.Y; }
        int x = (int)(ax / army.Count), y = (int)(ay / army.Count);
        Building best = null; long bs = long.MaxValue;
        foreach (var b in s.Buildings)
        {
            if (b.Dead || !s.Hostile(b.Owner, p.Index) || b.Kind != BuildingKind.HQ) continue;
            long d = FMath.Dist2(b.X - x, b.Y - y); if (d < bs) { bs = d; best = b; }
        }
        return best;
    }

    void Hill(int value)
    {
        // The exact centre is a tile corner: aim for the tile on our own side of it, so neither start position marches further.
        int x = s.Map.Cx * One + Math.Sign(hq.X - s.Map.Cx * One) * 512, y = s.Map.Cy * One + Math.Sign(hq.Y - s.Map.Cy * One) * 512;
        int foe = EnemyValue(x, y, 12 * One), need = Math.Min(480 + waves * 80, 1100);
        long dx = hq.X - x, dy = hq.Y - y, len = Math.Max(1, FMath.Sqrt(dx * dx + dy * dy));
        int gx = x + (int)(dx * 16 * One / len), gy = y + (int)(dy * 16 * One / len);            // gather here, just short of the hill
        if (attacking)
        {
            if (!charging)
            {
                Send(army, gx, gy, false);
                int near = ArmyValue(army.FindAll(u => FMath.Dist2(u.X - x, u.Y - y) < 21L * 21 * One * One));
                if (near * 100 < value * 80 && s.Tick - attackStart < 45 * TPS) return;
                charging = true; launchValue = Math.Max(near, 1);
            }
            var there = army.FindAll(u => FMath.Dist2(u.X - x, u.Y - y) < 22L * 22 * One * One);
            int force = ArmyValue(there);
            if (force * 100 < launchValue * 30 && foe > force) { attacking = charging = false; lastAttack = s.Tick; waves++; Send(army, rallyX, rallyY, true); return; }
            if (force > launchValue) launchValue = force;
            Send(there, x, y, false); Reinforce(x, y);
            return;
        }
        if (s.Tick < Sim.KothOpenTick - 25 * TPS) { if (value > 430 && Camp() is { } c) Send(army, c.X * One + 512, c.Y * One + 512, false); else Send(army, rallyX, rallyY, false); return; }
        bool full = p.Food >= Data.FoodMax - 20;
        if (value >= need && (value * 100 >= foe * 90 || full || s.Tick - lastAttack > 50 * TPS)) { attacking = true; charging = foe == 0; attackStart = s.Tick; launchValue = value; Send(army, charging ? x : gx, charging ? y : gy, true); }
        else Send(army, rallyX, rallyY, false);
    }
}
