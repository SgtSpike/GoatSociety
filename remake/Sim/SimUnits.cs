using System;
using System.Collections.Generic;

namespace GoatSociety.Sim;

public sealed partial class Sim
{
    // ------------------------------------------------------------------ spatial grid (2x2 tile cells)
    int gw, gh; int[] head; int[] nodeUsers; readonly List<int> usedNodes = new();
    void InitGrid() { gw = Map.W / 2 + 1; gh = Map.H / 2 + 1; head = new int[gw * gh]; nodeUsers = new int[Map.W * Map.H]; }
    void RebuildGrid()
    {
        Array.Fill(head, -1);
        foreach (int n in usedNodes) nodeUsers[n] = 0;
        usedNodes.Clear();
        for (int i = Units.Count - 1; i >= 0; i--)
        {
            var u = Units[i]; int c = (u.Y >> 11) * gw + (u.X >> 11);
            u.GridNext = head[c]; head[c] = i;
            if (u.Order.Kind == OrderKind.Gather && u.Node >= 0) { nodeUsers[u.Node]++; usedNodes.Add(u.Node); }
        }
    }
    void ForNear(int x, int y, int tiles, Action<Unit> f)
    {
        int r = tiles / 2 + 1, cx = x >> 11, cy = y >> 11;
        for (int gy = Math.Max(0, cy - r); gy <= Math.Min(gh - 1, cy + r); gy++)
            for (int gx = Math.Max(0, cx - r); gx <= Math.Min(gw - 1, cx + r); gx++)
                for (int i = head[gy * gw + gx]; i >= 0; i = Units[i].GridNext) if (!Units[i].Dead) f(Units[i]);
    }

    // ------------------------------------------------------------------ orders
    public void SetOrder(Unit u, Order o)
    {
        u.Order = o; u.Target = 0; u.Returning = false; u.Stuck = 0; u.WpTick = -1000; u.Work = 0;
        if (o.Kind == OrderKind.Gather) u.Node = o.Target;
        if (o.Kind is OrderKind.None or OrderKind.Hold) { u.AnchorX = u.X; u.AnchorY = u.Y; }
    }
    void NextOrder(Unit u)
    {
        if (u.Queue.Count > 0) { var o = u.Queue[0]; u.Queue.RemoveAt(0); SetOrder(u, o); }
        else SetOrder(u, default);
    }

    // ------------------------------------------------------------------ per-unit update
    void UpdateUnit(Unit u)
    {
        u.Moving = false; u.Working = false;
        if (u.Cd > 0) u.Cd--;
        var p = Players[u.Owner];
        if (p.Def.RegenPer100 > 0 && (Tick + u.Id) % 20 == 0 && Tick - u.LastFight > 100 && Tick - u.LastHurt > 100 && u.Hp < u.MaxHp)
            u.Hp = Math.Min(u.MaxHp, u.Hp + u.MaxHp * p.Def.RegenPer100 / 10000 * (p.Has(Tech.Unique) ? 16 : 10) / 10);
        if (u.AbilityUntil > Tick && u.Def.Ability.Trample > 0 && Tick % 5 == 0)
            SplashDamage(u.X, u.Y, u.Def.Radius + 200, u.Def.Ability.Trample, null, u.Id, u.Owner, 0);

        switch (u.Order.Kind)
        {
            case OrderKind.None: case OrderKind.Hold: Idle(u); break;
            case OrderKind.Move:
                if (Travel(u, u.Order)) NextOrder(u);
                break;
            case OrderKind.AttackMove: case OrderKind.Patrol:
                if (Engage(u)) break;
                if (!u.Def.Combat && u.Def.Atk == 0 && FindTarget(u, 6 * One, false) != 0) break;   // healers hang back while the army fights
                if (Travel(u, u.Order))
                {
                    if (u.Order.Kind == OrderKind.Patrol)
                    {
                        var o = u.Order; (o.X, o.Y, o.X2, o.Y2) = (o.X2, o.Y2, o.X, o.Y); SetOrder(u, o);
                    }
                    else NextOrder(u);
                }
                break;
            case OrderKind.Attack:
                {
                    var t = Get(u.Order.Target);
                    if (t == null || u.Def.Atk == 0 || (t is Unit && !p.Wild && !Visible(p.Team, t.X, t.Y))) { NextOrder(u); break; }
                    Fight(u, t);
                    break;
                }
            case OrderKind.Gather: Gather(u); break;
            case OrderKind.Build: Construct(u); break;
        }
    }

    void Idle(Unit u)
    {
        if (!u.Def.Combat) return;
        bool hold = u.Order.Kind == OrderKind.Hold;
        int leash = Players[u.Owner].Wild ? 8 : 10;
        if (u.Returning)
        {
            if (Travel(u, new Order { X = u.AnchorX, Y = u.AnchorY, X2 = u.AnchorX, Y2 = u.AnchorY })) u.Returning = false;
            return;
        }
        var t = Get(u.Target);
        if (t == null || !Hostile(u.Owner, t.Owner))
        {
            bool had = u.Target != 0;
            u.Target = 0;
            if (had || (Tick + u.Id) % 6 == 0) u.Target = FindTarget(u, hold ? RangeOf(u) : u.Def.Sight * One, true);
            t = Get(u.Target);
            if (t == null) { if (!hold && FMath.Dist(u.X - u.AnchorX, u.Y - u.AnchorY) > 2 * One) u.Returning = true; return; }
        }
        if (hold && Gap(u, t) > RangeOf(u)) { u.Target = 0; return; }
        if (!hold && FMath.Dist(u.X - u.AnchorX, u.Y - u.AnchorY) > leash * One) { u.Target = 0; u.Returning = true; return; }
        Fight(u, t);
    }

    /// <summary>Fight anything worth fighting nearby. Returns false when there is nothing, so the unit can keep walking.</summary>
    bool Engage(Unit u)
    {
        if (!u.Def.Combat) return false;
        var t = Get(u.Target);
        // Re-evaluate now and then so units don't stay glued to a building while being shot.
        if (t == null || !Hostile(u.Owner, t.Owner) || (Tick + u.Id) % 24 == 0)
        {
            if (t == null && (Tick + u.Id) % 4 != 0 && u.Target == 0) return false;
            u.Target = FindTarget(u, u.Def.Sight * One, true);
            t = Get(u.Target);
            if (t == null) { u.Target = 0; return false; }
        }
        Fight(u, t);
        return true;
    }

    int FindTarget(Unit u, int radius, bool buildings)
    {
        int best = 0; long bs = long.MaxValue;
        int r = (radius >> 11) + 1, cx = u.X >> 11, cy = u.Y >> 11, range = RangeOf(u);
        for (int gy = Math.Max(0, cy - r); gy <= Math.Min(gh - 1, cy + r); gy++)
            for (int gx = Math.Max(0, cx - r); gx <= Math.Min(gw - 1, cx + r); gx++)
                for (int i = head[gy * gw + gx]; i >= 0; i = Units[i].GridNext)
                {
                    var o = Units[i];
                    if (o.Dead || !Hostile(u.Owner, o.Owner)) continue;
                    int d = FMath.Dist(o.X - u.X, o.Y - u.Y) - o.Def.Radius;
                    if (d > radius) continue;
                    // Closest first, nudged towards targets this unit is good against and away from harmless ones.
                    long score = d - u.Def.BonusPct[(int)o.Def.Class] * 12 + (o.Def.Role == Role.Worker ? 2 * One : 0) + (o.Id == u.Target ? -One : 0) + (d > range ? One : 0);
                    if (u.Def.Role == Role.Siege) score += 4 * One;
                    if (score < bs || (score == bs && o.Id < best)) { bs = score; best = o.Id; }
                }
        if (buildings && (best == 0 || u.Def.Role == Role.Siege || u.Def.Suicide))
            foreach (var b in Buildings)
            {
                // Walls are only worth hitting when they are in the way, which Breach() takes care of.
                if (b.Dead || !Hostile(u.Owner, b.Owner) || b.Kind is BuildingKind.Wall or BuildingKind.Gate) continue;
                int d = Gap(u, b);
                if (d > radius) continue;
                long score = d + (b.Kind == BuildingKind.Tower ? -One : 0);
                if (score < bs) { bs = score; best = b.Id; }
            }
        return best;
    }

    void Fight(Unit u, Entity t)
    {
        int gap = Gap(u, t), range = RangeOf(u);
        if (gap > range) { Approach(u, t, true); return; }
        u.FaceX = t.X - u.X; u.FaceY = t.Y - u.Y; u.LastFight = Tick; u.Stuck = 0;
        if (u.Cd > 0) return;
        int dmg = AttackOf(u, t);
        u.Cd = u.Def.Cooldown;
        if (u.FrenzyUntil > Tick) u.Cd = u.Cd * 100 / 120;
        if (u.HasteUntil > Tick) u.Cd = u.Cd * 100 / 110;
        u.ChargedAt = u.LastAttack = Tick;
        // Attacking gives the attacker away, so victims can always see and answer what is hitting them.
        if (u.Def.Suicide)
        {
            Emit(EventKind.Explosion, u.X, u.Y, u.Owner, u.Def.Index);
            Damage(t, dmg, u.Def, u.Id, u.Owner);
            SplashDamage(u.X, u.Y, u.Def.Splash, dmg, u.Def, u.Id, u.Owner, t.Id);
            Kill(u);
        }
        else if (u.Def.ProjSpeed > 0)
        {
            Shots.Add(new Projectile { X = u.X, Y = u.Y, PrevX = u.X, PrevY = u.Y, Target = t.Id, Tx = t.X, Ty = t.Y, Owner = u.Owner, Damage = dmg, Splash = u.Def.Splash, Speed = u.Def.ProjSpeed, From = u.Def, Attacker = u.Id, Total = Math.Max(1, FMath.Dist(t.X - u.X, t.Y - u.Y)) });
            Emit(EventKind.Shot, u.X, u.Y, u.Owner, u.Def.Index, u.Id);
        }
        else
        {
            Emit(EventKind.Melee, (u.X + t.X) / 2, (u.Y + t.Y) / 2, u.Owner, u.Def.Index, t.Id);
            Damage(t, dmg, u.Def, u.Id, u.Owner);
        }
    }

    // ------------------------------------------------------------------ movement
    void Approach(Unit u, Entity t, bool breach)
    {
        if (t is Building b) { MoveInto(u, b.TX, b.TY, b.Def.W, b.Def.H, b.X, b.Y, breach); return; }
        if (Path.Clear(u.X, u.Y, t.X, t.Y, MoverOf(u), TeamOf(u))) { StepTo(u, t.X, t.Y); return; }
        int tx = t.X >> 10, ty = t.Y >> 10;
        bool far = FMath.Dist(t.X - u.X, t.Y - u.Y) > 6 * One;
        if (far) MoveInto(u, tx & ~3, ty & ~3, 4, 4, t.X, t.Y, breach); else MoveInto(u, tx, ty, 1, 1, t.X, t.Y, breach);
    }

    /// <summary>Follow the flow field to a tile rectangle, cutting corners wherever the way is clear.</summary>
    /// <returns>True once standing right next to (or in) the rectangle.</returns>
    bool MoveInto(Unit u, int gx, int gy, int w, int h, int px, int py, bool breach)
    {
        var mv = MoverOf(u); int team = TeamOf(u), tx = u.X >> 10, ty = u.Y >> 10;
        var dist = Path.Get(gx, gy, w, h, mv, team);
        int here = dist[Map.Idx(tx, ty)];
        if (here == 0)
        {
            int cx = Math.Clamp(u.X, gx * One, (gx + w) * One), cy = Math.Clamp(u.Y, gy * One, (gy + h) * One);
            StepTo(u, cx, cy);
            return true;
        }
        if (Tick - u.WpTick >= 6 || FMath.Dist2(u.WpX - u.X, u.WpY - u.Y) < 200 * 200)
        {
            int x = tx, y = ty, n = Path.NextTile(dist, x, y, mv, team);
            if (n < 0)
            {
                if (breach && u.Def.Combat) Breach(u, gx, gy, w, h);
                else u.Stuck += 2;
                return false;
            }
            u.WpTick = Tick; u.WpX = n % Map.W * One + One / 2; u.WpY = n / Map.W * One + One / 2;
            for (int i = 0; i < 7; i++)
            {
                x = n % Map.W; y = n / Map.W;
                int wx = x * One + One / 2, wy = y * One + One / 2;
                if (i > 0) { if (!Path.Clear(u.X, u.Y, wx, wy, mv, team)) break; u.WpX = wx; u.WpY = wy; }
                n = Path.NextTile(dist, x, y, mv, team);
                if (n < 0) break;
            }
        }
        StepTo(u, u.WpX, u.WpY);
        return false;
    }

    /// <summary>The way is walled off: head for the weakest route and knock down whatever stands in it.</summary>
    void Breach(Unit u, int gx, int gy, int w, int h)
    {
        var mv = MoverOf(u) | Mover.Breach; int team = TeamOf(u), tx = u.X >> 10, ty = u.Y >> 10;
        var dist = Path.Get(gx, gy, w, h, mv, team);
        int n = Path.NextTile(dist, tx, ty, mv, team);
        if (n < 0) { u.Stuck += 2; return; }
        var b = BuildingById(Map.Occ[n]);
        if (b != null && Hostile(b.Owner, u.Owner)) { if (Gap(u, b) <= RangeOf(u)) Fight(u, b); else StepTo(u, Math.Clamp(u.X, b.TX * One, (b.TX + b.Def.W) * One), Math.Clamp(u.Y, b.TY * One, (b.TY + b.Def.H) * One)); return; }
        StepTo(u, n % Map.W * One + One / 2, n / Map.W * One + One / 2);
    }

    void StepTo(Unit u, int x, int y)
    {
        int dx = x - u.X, dy = y - u.Y, d = FMath.Dist(dx, dy);
        if (d < 8) return;
        int sp = Math.Min(SpeedOf(u), d);
        u.FaceX = dx; u.FaceY = dy; u.Moving = true;
        int ox = u.X, oy = u.Y;
        TryMove(u, u.X + (int)((long)dx * sp / d), u.Y + (int)((long)dy * sp / d));
        if (Math.Abs(u.X - ox) + Math.Abs(u.Y - oy) < sp / 3) u.Stuck++;
    }

    void TryMove(Unit u, int nx, int ny)
    {
        nx = Math.Clamp(nx, One / 4, Map.W * One - One / 4); ny = Math.Clamp(ny, One / 4, Map.H * One - One / 4);
        int tx = u.X >> 10, ty = u.Y >> 10, ntx = nx >> 10, nty = ny >> 10;
        if (tx == ntx && ty == nty) { u.X = nx; u.Y = ny; return; }
        var mv = MoverOf(u); int team = TeamOf(u);
        if (Path.Passable(ntx, nty, mv, team)) { u.X = nx; u.Y = ny; }
        else if (Path.Passable(ntx, ty, mv, team)) u.X = nx;
        else if (Path.Passable(tx, nty, mv, team)) u.Y = ny;
    }

    /// <summary>Walk to a point. Units in a group share one field to the group centre, then peel off to their own spots.</summary>
    bool Travel(Unit u, Order o)
    {
        int d = FMath.Dist(o.X - u.X, o.Y - u.Y);
        if (d < 260) return true;
        if (u.Stuck > (d < 3 * One ? 14 : 120)) { u.Stuck = 0; return true; }
        var mv = MoverOf(u); int team = TeamOf(u);
        if (d < 12 * One && Path.Clear(u.X, u.Y, o.X, o.Y, mv, team)) { StepTo(u, o.X, o.Y); return false; }
        bool patrol = o.Kind == OrderKind.Patrol || (o.X2 == 0 && o.Y2 == 0);
        int gx = (patrol ? o.X : o.X2) >> 10, gy = (patrol ? o.Y : o.Y2) >> 10;
        return MoveInto(u, gx, gy, 1, 1, o.X, o.Y, o.Kind == OrderKind.AttackMove) && d < 6 * One;
    }

    void Separate()
    {
        RebuildGrid();
        foreach (var u in Units) { u.PushX = 0; u.PushY = 0; }
        for (int i = 0; i < Units.Count; i++)
        {
            var a = Units[i]; if (a.Dead) continue;
            bool aw = a.Order.Kind is OrderKind.Gather or OrderKind.Build;
            int cx = a.X >> 11, cy = a.Y >> 11;
            for (int gy = Math.Max(0, cy - 1); gy <= Math.Min(gh - 1, cy + 1); gy++)
                for (int gx = Math.Max(0, cx - 1); gx <= Math.Min(gw - 1, cx + 1); gx++)
                    for (int j = head[gy * gw + gx]; j >= 0; j = Units[j].GridNext)
                    {
                        if (j <= i) continue;
                        var b = Units[j]; if (b.Dead) continue;
                        int min = a.Def.Radius + b.Def.Radius, dx = b.X - a.X, dy = b.Y - a.Y;
                        if (dx >= min || dx <= -min || dy >= min || dy <= -min) continue;
                        // Busy workers slip past each other, or mining lines would jam solid.
                        if (aw && b.Order.Kind is OrderKind.Gather or OrderKind.Build && a.Owner == b.Owner) continue;
                        int d = FMath.Dist(dx, dy);
                        if (d >= min) continue;
                        if (d == 0) { dx = (a.Id * 7 % 5) - 2; dy = (b.Id * 3 % 5) - 2; if (dx == 0 && dy == 0) dx = 1; d = FMath.Dist(dx, dy); if (d == 0) d = 1; }
                        int over = Math.Min(min - d, 260) / 2 + 1;
                        int wa = Weight(a), wb = Weight(b);
                        // A slight sideways component lets head-on units slide round each other.
                        int sx = dx - dy / 4, sy = dy + dx / 4;
                        a.PushX -= (int)((long)sx * over * wb / d / (wa + wb)); a.PushY -= (int)((long)sy * over * wb / d / (wa + wb));
                        b.PushX += (int)((long)sx * over * wa / d / (wa + wb)); b.PushY += (int)((long)sy * over * wa / d / (wa + wb));
                    }
        }
        foreach (var u in Units)
        {
            if (u.Dead) continue;
            if (u.PushX != 0 || u.PushY != 0) TryMove(u, u.X + Math.Clamp(u.PushX, -200, 200), u.Y + Math.Clamp(u.PushY, -200, 200));
            if (u.Moving && FMath.Dist2(u.X - u.PrevX, u.Y - u.PrevY) < 12 * 12) u.Stuck++;
            else if (u.Moving && u.Stuck > 0 && Tick % 2 == 0) u.Stuck--;
        }
    }
    int Weight(Unit u) => (Tick - u.LastAttack < 30 ? 6 : u.Moving ? 2 : 3) * u.Def.Radius;

    // ------------------------------------------------------------------ economy
    public static bool Exposed(Map m, int x, int y)
    {
        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                if (m.In(x + dx, y + dy) && m.T[m.Idx(x + dx, y + dy)] == Terrain.Grass && m.Occ[m.Idx(x + dx, y + dy)] == 0) return true;
        return false;
    }

    /// <summary>Closest reachable-looking tile of a resource, spreading workers between tiles. -1 if none.</summary>
    public int NearestResource(int x, int y, Terrain kind, int maxTiles)
    {
        int cx = x >> 10, cy = y >> 10, best = -1; long bs = long.MaxValue;
        for (int ty = Math.Max(0, cy - maxTiles); ty <= Math.Min(Map.H - 1, cy + maxTiles); ty++)
            for (int tx = Math.Max(0, cx - maxTiles); tx <= Math.Min(Map.W - 1, cx + maxTiles); tx++)
            {
                int i = Map.Idx(tx, ty);
                if (Map.T[i] != kind || Map.Amount[i] <= 0) continue;
                long d = (tx - cx) * (tx - cx) + (ty - cy) * (ty - cy) + Math.Max(0, nodeUsers[i] - 1) * 12;
                if (d >= bs || d > maxTiles * maxTiles || !Exposed(Map, tx, ty)) continue;
                bs = d; best = i;
            }
        return best;
    }

    Building NearestDrop(Unit u, bool wood)
    {
        Building best = null; int bd = int.MaxValue;
        foreach (var b in Buildings)
        {
            if (b.Dead || !b.Done || b.Owner != u.Owner || !(b.Kind == BuildingKind.HQ || b.Kind == (wood ? BuildingKind.Mill : BuildingKind.Mine))) continue;
            int d = Gap(u, b); if (d < bd) { bd = d; best = b; }
        }
        return best;
    }

    void Gather(Unit u)
    {
        var p = Players[u.Owner];
        if (u.Carrying)
        {
            var drop = BuildingById(u.Target);
            if (drop == null || drop.Owner != u.Owner || !drop.Done) { drop = NearestDrop(u, u.CarryWood > 0); u.Target = drop?.Id ?? 0; }
            if (drop == null) return;
            if (Gap(u, drop) > 380) { Approach(u, drop, false); if (u.Stuck > 60) { u.Stuck = 0; u.WpTick = -1000; } return; }
            p.Wood += u.CarryWood; p.Gold += u.CarryGold; p.WoodGathered += u.CarryWood; p.GoldGathered += u.CarryGold;
            Emit(EventKind.Deposit, u.X, u.Y, u.Owner, u.CarryWood, u.CarryGold);
            u.CarryWood = u.CarryGold = 0; u.Target = 0; u.WpTick = -1000;
            if (u.Queue.Count > 0 || u.Node < 0) { NextOrder(u); return; }
        }
        if (u.Node < 0) { NextOrder(u); return; }
        if (Map.Amount[u.Node] <= 0)
        {
            var kind = u.Order.X2 == 1 ? Terrain.Gold : Terrain.Forest;
            int nx = u.Node % Map.W * One, ny = u.Node / Map.W * One;
            int alt = NearestResource(nx, ny, kind, 14);
            if (alt < 0) alt = NearestResource(u.X, u.Y, kind, 30);
            if (alt < 0) { u.Node = -1; NextOrder(u); return; }
            u.Node = alt; u.Work = 0; u.WpTick = -1000;
        }
        int x = u.Node % Map.W, y = u.Node / Map.W;
        bool gold = Map.T[u.Node] == Terrain.Gold;
        u.Order.X2 = gold ? 1 : 0;                       // remember what we were after once the tile runs dry
        int cx = Math.Clamp(u.X, x * One, x * One + One), cy = Math.Clamp(u.Y, y * One, y * One + One);
        if (FMath.Dist(u.X - cx, u.Y - cy) - u.Def.Radius > 380)
        {
            MoveInto(u, x, y, 1, 1, cx, cy, false);
            if (u.Stuck > 60) { u.Stuck = 0; u.WpTick = -1000; int alt = NearestResource(u.X, u.Y, gold ? Terrain.Gold : Terrain.Forest, 20); if (alt >= 0) u.Node = alt; }
            return;
        }
        u.FaceX = x * One + One / 2 - u.X; u.FaceY = y * One + One / 2 - u.Y; u.Working = true; u.Stuck = 0;
        if (++u.Work % 16 == 8) Emit(gold ? EventKind.Mine : EventKind.Chop, cx, cy, u.Owner);
        if (u.Work < Data.GatherTicks) return;
        u.Work = 0;
        // Percentages work in tenths of a unit and round randomly-but-repeatably, so small bonuses still count.
        int pct = (gold ? p.Def.GoldPct : p.Def.WoodPct) + (p.Has(Tech.Gathering) ? 25 : 0) + (gold && p.Tribe == Tribe.Pigs && p.Has(Tech.Unique) ? 15 : 0);
        int want10 = (gold ? Data.GoldTrip : Data.WoodTrip) * pct / 10;
        int trip = want10 / 10 + (want10 % 10 > (Tick + u.Id) % 10 ? 1 : 0);
        int got = Math.Min(trip, Map.Amount[u.Node]);
        Map.Amount[u.Node] -= got;
        if (gold) u.CarryGold = got; else u.CarryWood = got;
        u.WpTick = -1000;
        if (Map.Amount[u.Node] <= 0) { Map.T[u.Node] = Terrain.Grass; TerrainVersion++; clearedTiles = true; }
    }
    public int TerrainVersion;
    bool clearedTiles;                                   // a felled tree only opens ground, so routes can catch up lazily

    void Construct(Unit u)
    {
        var b = BuildingById(u.Order.Target);
        if (b == null || b.Owner != u.Owner || (b.Done && b.Hp >= b.MaxHp)) { AfterBuild(u, b); return; }
        if (Gap(u, b) > 400)
        {
            Approach(u, b, false);
            if (u.Stuck > 100) AfterBuild(u, null);
            return;
        }
        u.Working = true; u.Stuck = 0; u.FaceX = b.X - u.X; u.FaceY = b.Y - u.Y;
        if (++u.Work % 14 == 7) Emit(EventKind.Chop, u.X + Math.Clamp(b.X - u.X, -500, 500), u.Y + Math.Clamp(b.Y - u.Y, -500, 500), u.Owner, 1);
        if (b.Done)
        {
            if (u.Work % 10 != 0) return;
            var p = Players[u.Owner];
            if (p.Wood < 1) { AfterBuild(u, null); return; }
            p.Wood--; b.Hp = Math.Min(b.MaxHp, b.Hp + 120);
            return;
        }
        b.Progress++;
        b.Hp = Math.Min(b.MaxHp, b.Hp + b.MaxHp * 9 / 10 / Math.Max(1, b.Def.BuildTicks) + 1);
        if (b.Progress < b.Def.BuildTicks) return;
        b.Done = true;
        PassabilityChanged(); RebuildMud();
        Emit(EventKind.BuildingDone, b.X, b.Y, b.Owner, (int)b.Kind, b.Id);
        AfterBuild(u, b);
    }

    void AfterBuild(Unit u, Building built)
    {
        if (u.Queue.Count > 0) { NextOrder(u); return; }
        Building next = null; int bd = 12 * One;
        foreach (var b in Buildings)
            if (!b.Dead && !b.Done && b.Owner == u.Owner) { int d = Gap(u, b); if (d < bd) { bd = d; next = b; } }
        if (next != null) { SetOrder(u, new Order { Kind = OrderKind.Build, Target = next.Id }); return; }
        int node = u.Node;
        if (built is { Kind: BuildingKind.Mill }) node = NearestResource(built.X, built.Y, Terrain.Forest, 12);
        if (built is { Kind: BuildingKind.Mine }) node = NearestResource(built.X, built.Y, Terrain.Gold, 12);
        if (node >= 0) SetOrder(u, new Order { Kind = OrderKind.Gather, Target = node, X2 = Map.T[node] == Terrain.Gold ? 1 : 0 });
        else SetOrder(u, default);
    }

    // ------------------------------------------------------------------ auras and flocking
    void UpdateAuras()
    {
        for (int i = 0; i < Units.Count; i++)
        {
            var u = Units[i];
            if (Players[u.Owner].Def.FlockPct > 0 && u.Def.Role != Role.Worker)
            {
                int n = 0;
                ForNear(u.X, u.Y, 3, o => { if (o.Owner == u.Owner && o != u && o.Def.Role != Role.Worker && FMath.Dist2(o.X - u.X, o.Y - u.Y) < 2560L * 2560) n++; });
                u.Flock = n;
            }
            if (u.Def.Aura == Aura.None) continue;
            int range = u.Def.Range, healed = 0;
            int power = u.Def.AuraPower * (u.Def.Tribe == Tribe.Cows && Players[u.Owner].Has(Tech.Unique) ? 16 : 10) / 10 / 2;
            ForNear(u.X, u.Y, (range >> 10) + 1, o =>
            {
                if (Hostile(o.Owner, u.Owner) || FMath.Dist2(o.X - u.X, o.Y - u.Y) > (long)range * range) return;
                switch (u.Def.Aura)
                {
                    case Aura.Haste: o.HasteUntil = Tick + 15; break;
                    case Aura.Frenzy: o.FrenzyUntil = Tick + 15; break;
                    case Aura.Heal:
                        if (o == u || o.Hp >= o.MaxHp || healed >= 4) break;
                        healed++; o.Hp = Math.Min(o.MaxHp, o.Hp + power);
                        if (Tick % 20 == 0) Emit(EventKind.Heal, o.X, o.Y, o.Owner);
                        break;
                }
            });
            if (healed > 0) u.LastAttack = Tick;
        }
    }
}
