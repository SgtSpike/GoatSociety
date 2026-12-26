using System;
using System.Collections.Generic;

namespace GoatSociety.Sim;

public sealed partial class Sim
{
    void UpdateBuilding(Building b)
    {
        if (!b.Done) return;
        var p = Players[b.Owner];
        if (b.Kind is BuildingKind.Tower or BuildingKind.HQ) UpdateTower(b, p);
        if (b.Queue.Count == 0) return;
        int item = b.Queue[0];
        if (item < 0)
        {
            var tech = (Tech)~item;
            if (++b.QueueProgress < Data.GetTech(tech).Ticks) return;
            b.QueueProgress = 0; b.Queue.RemoveAt(0);
            p.Techs |= 1 << (int)tech;
            Emit(EventKind.TechDone, b.X, b.Y, b.Owner, (int)tech);
            return;
        }
        var d = Data.Unit(p.Tribe, (Role)item);
        if (b.QueueProgress == 0)
        {
            if (p.Food + d.Food * d.Batch > p.FoodCap) return;      // waits for a farm rather than failing
            p.Food += d.Food * d.Batch;
        }
        if (++b.QueueProgress < TrainTicksOf(p, d)) return;
        b.QueueProgress = 0; b.Queue.RemoveAt(0);
        for (int i = 0; i < d.Batch; i++) Spawn(b, d);
    }

    void Spawn(Building b, UnitDef d)
    {
        int gx = b.HasRally ? b.RallyX : Map.Cx * One, gy = b.HasRally ? b.RallyY : Map.Cy * One;
        int team = TeamOf(b), bx = -1, by = -1; long bs = long.MaxValue;
        for (int r = 1; r <= 8 && bx < 0; r++)
            for (int y = b.TY - r; y < b.TY + b.Def.H + r; y++)
                for (int x = b.TX - r; x < b.TX + b.Def.W + r; x++)
                {
                    if (x > b.TX - r && x < b.TX + b.Def.W + r - 1 && y > b.TY - r && y < b.TY + b.Def.H + r - 1) continue;
                    if (!Path.Passable(x, y, Mover.None, team)) continue;
                    long s = FMath.Dist2(x * One + One / 2 - gx, y * One + One / 2 - gy);
                    if (s < bs) { bs = s; bx = x; by = y; }
                }
        if (bx < 0) { bx = b.TX; by = b.TY; }
        var u = AddUnit(d, bx * One + One / 2, by * One + One / 2, b.Owner);
        Emit(EventKind.UnitTrained, u.X, u.Y, b.Owner, d.Index, u.Id);
        if (!b.HasRally) return;
        if (d.Role == Role.Worker && b.RallyNode >= 0 && Map.Amount[b.RallyNode] > 0)
            SetOrder(u, new Order { Kind = OrderKind.Gather, Target = b.RallyNode, X2 = Map.T[b.RallyNode] == Terrain.Gold ? 1 : 0 });
        else SetOrder(u, new Order { Kind = d.Combat ? OrderKind.AttackMove : OrderKind.Move, X = b.RallyX, Y = b.RallyY, X2 = b.RallyX, Y2 = b.RallyY });
    }

    void UpdateTower(Building b, Player p)
    {
        if (b.Cd > 0) { b.Cd--; return; }
        if ((Tick + b.Id) % 3 != 0) return;
        int range = Data.TowerRange + (p.Has(Tech.Ballistics) ? One : 0) + (b.Kind == BuildingKind.HQ ? One : 0);
        Unit best = null; int bd = int.MaxValue;
        ForNear(b.X, b.Y, (range >> 10) + 1, u =>
        {
            if (!Hostile(b.Owner, u.Owner)) return;
            int d = FMath.Dist(u.X - b.X, u.Y - b.Y) - u.Def.Radius;
            if (d <= range && d < bd) { bd = d; best = u; }
        });
        if (best == null) return;
        b.Cd = Data.TowerCooldown;
        Shots.Add(new Projectile { X = b.X, Y = b.Y, PrevX = b.X, PrevY = b.Y, Target = best.Id, Tx = best.X, Ty = best.Y, Owner = b.Owner, Damage = Data.TowerAtk * (p.Has(Tech.Ballistics) ? 115 : 100) / 100, Speed = 15 * One / TPS, Attacker = b.Id, Total = Math.Max(1, bd) });
        Emit(EventKind.Shot, b.X, b.Y, b.Owner, -1, b.Id);
    }

    void UpdateShots()
    {
        for (int i = 0; i < Shots.Count; i++)
        {
            var s = Shots[i];
            s.PrevX = s.X; s.PrevY = s.Y;
            var t = Get(s.Target);
            // Splash shots land where they were aimed, so fast units can dodge them. Everything else homes in.
            if (t != null && s.Splash == 0) { s.Tx = t.X; s.Ty = t.Y; }
            int dx = s.Tx - s.X, dy = s.Ty - s.Y, d = FMath.Dist(dx, dy);
            if (d > s.Speed) { s.X += (int)((long)dx * s.Speed / d); s.Y += (int)((long)dy * s.Speed / d); continue; }
            s.X = s.Tx; s.Y = s.Ty;
            if (s.Splash > 0)
            {
                Emit(EventKind.Explosion, s.X, s.Y, s.Owner, s.From.Index);
                bool direct = t != null && (t is Building || FMath.Dist(t.X - s.X, t.Y - s.Y) < s.Splash / 2 + 300);
                if (direct) Damage(t, s.Damage, s.From, s.Attacker, s.Owner);
                SplashDamage(s.X, s.Y, s.Splash, s.Damage, s.From, s.Attacker, s.Owner, direct ? t.Id : 0);
            }
            else if (t != null) { Emit(EventKind.Hit, s.X, s.Y, s.Owner, s.From?.Index ?? -1, t.Id); Damage(t, s.Damage, s.From, s.Attacker, s.Owner); }
            s.Speed = 0;
        }
        Shots.RemoveAll(s => s.Speed == 0);
    }

    // ------------------------------------------------------------------ rules shared by the UI, the AI and command handling
    public bool HasBuilding(int player, BuildingKind k)
    {
        foreach (var b in Buildings) if (b.Owner == player && b.Kind == k && b.Done && !b.Dead) return true;
        return false;
    }
    public string WhyNotBuild(Player p, BuildingKind k)
    {
        var d = Data.Building(k);
        if (k == BuildingKind.HQ) return "Cannot build that";
        if (d.Requires is { } r && !HasBuilding(p.Index, r)) return "Requires " + Data.Building(r).Name;
        if (p.Wood < d.Wood) return "Not enough wood";
        if (p.Gold < d.Gold) return "Not enough gold";
        return null;
    }
    public string WhyNotTrain(Player p, Building b, Role r)
    {
        if (!b.Done || Array.IndexOf(b.Def.Trains, r) < 0) return "Cannot train that here";
        if (r == Role.Heavy && !p.Has(Tech.UnlockHeavy)) return "Requires Heavy Training";
        if (r == Role.Siege && !p.Has(Tech.UnlockSiege)) return "Requires Siegecraft";
        var d = Data.Unit(p.Tribe, r);
        if (b.Queue.Count >= 8) return "Queue is full";
        if (p.Wood < d.Wood) return "Not enough wood";
        if (p.Gold < d.Gold) return "Not enough gold";
        return null;
    }
    public bool Researching(int player, Tech t)
    {
        foreach (var b in Buildings) if (b.Owner == player && b.Queue.Contains(~(int)t)) return true;
        return false;
    }
    public string WhyNotResearch(Player p, Building b, Tech t)
    {
        if (!b.Done || b.Kind != BuildingKind.Academy) return "Requires Academy";
        if (p.Has(t)) return "Already researched";
        if (Researching(p.Index, t)) return "Already in progress";
        var d = Data.GetTech(t);
        if (d.Requires is { } r && !p.Has(r)) return "Requires " + Data.GetTech(r).Name;
        if (p.Wood < d.Wood) return "Not enough wood";
        if (p.Gold < d.Gold) return "Not enough gold";
        return null;
    }
    public bool CanPlace(int player, BuildingKind k, int tx, int ty)
    {
        var d = Data.Building(k); int team = Players[player].Team;
        for (int y = ty; y < ty + d.H; y++)
            for (int x = tx; x < tx + d.W; x++)
            {
                if (x < 1 || y < 1 || x >= Map.W - 1 || y >= Map.H - 1) return false;
                int i = Map.Idx(x, y);
                if (Map.T[i] != Terrain.Grass || Map.Occ[i] != 0 || Vis[team][i] == 0) return false;
            }
        foreach (var u in Units)
            if (Hostile(u.Owner, player) && (u.X >> 10) >= tx && (u.X >> 10) < tx + d.W && (u.Y >> 10) >= ty && (u.Y >> 10) < ty + d.H) return false;
        return true;
    }

    // ------------------------------------------------------------------ commands
    /// <summary>Validate and carry out one command. Anything illegal is ignored, so a bad client can only hurt itself.</summary>
    public void Apply(Command c)
    {
        if (c.Player >= WildIndex) return;
        var p = Players[c.Player];
        if (p.Defeated) return;
        int mw = Map.W * One - 1, mh = Map.H * One - 1;
        int x = Math.Clamp(c.X, 0, mw), y = Math.Clamp(c.Y, 0, mh);
        var units = new List<Unit>();
        foreach (int id in c.Units) if (Get(id) is Unit u && u.Owner == c.Player && !units.Contains(u)) units.Add(u);

        void Give(Unit u, Order o)
        {
            if (c.Queue && u.Order.Kind != OrderKind.None) { if (u.Queue.Count < 24) u.Queue.Add(o); }
            else { u.Queue.Clear(); SetOrder(u, o); }
        }

        switch (c.Kind)
        {
            case CmdKind.Move: case CmdKind.AttackMove:
                {
                    var kind = c.Kind == CmdKind.Move ? OrderKind.Move : OrderKind.AttackMove;
                    var spots = Formation(units, x, y, p.Team);
                    for (int i = 0; i < units.Count; i++) Give(units[i], new Order { Kind = kind, X = spots[i].x, Y = spots[i].y, X2 = x, Y2 = y });
                    break;
                }
            case CmdKind.Patrol:
                foreach (var u in units) Give(u, new Order { Kind = OrderKind.Patrol, X = x, Y = y, X2 = u.X, Y2 = u.Y });
                break;
            case CmdKind.Attack:
                if (Get(c.Target) is { } t && Hostile(t.Owner, c.Player))
                    foreach (var u in units)
                        if (u.Def.Atk > 0) Give(u, new Order { Kind = OrderKind.Attack, Target = t.Id });
                        else Give(u, new Order { Kind = OrderKind.AttackMove, X = t.X, Y = t.Y, X2 = t.X, Y2 = t.Y });
                break;
            case CmdKind.Gather:
                {
                    if (c.Target < 0 || c.Target >= Map.Amount.Length || Map.Amount[c.Target] <= 0) break;
                    var kind = Map.T[c.Target];
                    int cx = c.Target % Map.W, cy = c.Target / Map.W;
                    foreach (var u in units)
                    {
                        if (u.Def.Role != Role.Worker) { Give(u, new Order { Kind = OrderKind.Move, X = cx * One, Y = cy * One, X2 = cx * One, Y2 = cy * One }); continue; }
                        int node = Exposed(Map, cx, cy) && nodeUsers[c.Target] < 3 ? c.Target : NearestResource(cx * One, cy * One, kind, 10);
                        if (node < 0) continue;
                        nodeUsers[node]++; usedNodes.Add(node);
                        Give(u, new Order { Kind = OrderKind.Gather, Target = node, X2 = kind == Terrain.Gold ? 1 : 0 });
                    }
                    break;
                }
            case CmdKind.ReturnCargo:
                foreach (var u in units) if (u.Carrying) { int n = u.Node; Give(u, new Order { Kind = OrderKind.Gather, Target = n }); }
                break;
            case CmdKind.Assist:
                if (BuildingById(c.Target) is { } site && site.Owner == c.Player)
                    foreach (var u in units) if (u.Def.Role == Role.Worker) { int n = u.Node; Give(u, new Order { Kind = OrderKind.Build, Target = site.Id }); u.Node = n; }
                break;
            case CmdKind.Place:
                {
                    if (c.Param < 1 || c.Param >= Data.Buildings.Length) break;
                    var k = (BuildingKind)c.Param;
                    string why = WhyNotBuild(p, k) ?? (CanPlace(c.Player, k, c.X, c.Y) ? null : "Cannot build there");
                    if (why != null) { Emit(EventKind.Error, 0, 0, c.Player, text: why); break; }
                    p.Wood -= Data.Building(k).Wood; p.Gold -= Data.Building(k).Gold;
                    var b = AddBuilding(k, c.X, c.Y, c.Player, false);
                    Emit(EventKind.Placed, b.X, b.Y, c.Player, c.Param);
                    foreach (var u in units) if (u.Def.Role == Role.Worker) { int n = u.Node; Give(u, new Order { Kind = OrderKind.Build, Target = b.Id }); u.Node = n; }
                    break;
                }
            case CmdKind.Hold: foreach (var u in units) Give(u, new Order { Kind = OrderKind.Hold }); break;
            case CmdKind.Stop: foreach (var u in units) { u.Queue.Clear(); u.Node = -1; SetOrder(u, default); } break;
            case CmdKind.Train:
                if (BuildingById(c.Target) is { } tb && tb.Owner == c.Player && c.Param is >= 0 and < 6)
                {
                    string why = WhyNotTrain(p, tb, (Role)c.Param);
                    if (why != null) { Emit(EventKind.Error, 0, 0, c.Player, text: why); break; }
                    var d = Data.Unit(p.Tribe, (Role)c.Param);
                    p.Wood -= d.Wood; p.Gold -= d.Gold; tb.Queue.Add(c.Param);
                }
                break;
            case CmdKind.Research:
                if (BuildingById(c.Target) is { } rb && rb.Owner == c.Player && c.Param >= 0 && c.Param < Data.Techs.Length)
                {
                    string why = WhyNotResearch(p, rb, (Tech)c.Param);
                    if (why != null) { Emit(EventKind.Error, 0, 0, c.Player, text: why); break; }
                    p.Wood -= Data.Techs[c.Param].Wood; p.Gold -= Data.Techs[c.Param].Gold; rb.Queue.Add(~c.Param);
                }
                break;
            case CmdKind.CancelQueue:
                if (BuildingById(c.Target) is { } qb && qb.Owner == c.Player)
                {
                    if (!qb.Done) { p.Wood += qb.Def.Wood * 3 / 4; p.Gold += qb.Def.Gold * 3 / 4; Kill(qb); break; }
                    if (c.Param < 0 || c.Param >= qb.Queue.Count) break;
                    int item = qb.Queue[c.Param];
                    if (item < 0) { p.Wood += Data.Techs[~item].Wood; p.Gold += Data.Techs[~item].Gold; }
                    else { var d = Data.Unit(p.Tribe, (Role)item); p.Wood += d.Wood; p.Gold += d.Gold; }
                    qb.Queue.RemoveAt(c.Param);
                    if (c.Param == 0) qb.QueueProgress = 0;
                }
                break;
            case CmdKind.Rally:
                if (BuildingById(c.Target) is { } lb && lb.Owner == c.Player)
                {
                    lb.HasRally = true; lb.RallyX = x; lb.RallyY = y;
                    int i = Map.Idx(x >> 10, y >> 10);
                    lb.RallyNode = Map.Amount[i] > 0 ? i : -1;
                }
                break;
            case CmdKind.Ability:
                foreach (var u in units)
                    if (u.Def.Ability != null && Tick >= u.AbilityReady)
                    {
                        u.AbilityUntil = Tick + u.Def.Ability.DurationTicks; u.AbilityReady = Tick + u.Def.Ability.CooldownTicks;
                        Emit(EventKind.Ability, u.X, u.Y, u.Owner, u.Def.Index, u.Id);
                    }
                break;
            case CmdKind.Delete:
                foreach (var u in units) Kill(u);
                if (BuildingById(c.Target) is { } del && del.Owner == c.Player) Kill(del);
                break;
            case CmdKind.Resign: Defeat(p); break;
            case CmdKind.HumanReturn: p.IsAi = false; p.Ai = null; break;
            case CmdKind.AiTakeover: if (p.Ai == null) { p.IsAi = true; p.Ai = new Ai(this, p); } break;
        }
    }

    /// <summary>Spread a group around a point: melee in front, ranged and support behind.</summary>
    List<(int x, int y)> Formation(List<Unit> units, int x, int y, int team)
    {
        var res = new List<(int, int)>(units.Count);
        if (units.Count <= 1) { foreach (var _ in units) res.Add((x, y)); return res; }
        long mx = 0, my = 0; int rad = 0;
        foreach (var u in units) { mx += u.X; my += u.Y; rad = Math.Max(rad, u.Def.Radius); }
        int fx = x - (int)(mx / units.Count), fy = y - (int)(my / units.Count), fl = Math.Max(1, FMath.Dist(fx, fy));
        int gap = rad * 2 + 120, cols = Math.Max(2, FMath.Sqrt(units.Count * 2));
        var order = new int[units.Count];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        int Rank(int i) => units[i].Def.Role switch { Role.Heavy => 0, Role.Melee => 1, Role.Ranged => 3, Role.Special => units[i].Def.Suicide ? 0 : 4, Role.Siege => 5, _ => 6 };
        Array.Sort(order, (a, b) => Rank(a) != Rank(b) ? Rank(a) - Rank(b) : units[a].Id - units[b].Id);
        var spot = new (int, int)[units.Count];
        int rows = (units.Count + cols - 1) / cols;
        for (int n = 0; n < order.Length; n++)
        {
            int row = n / cols, inRow = Math.Min(cols, order.Length - row * cols), col = n % cols;
            int side = (2 * col - inRow + 1) * gap / 2, back = (2 * row - rows + 1) * gap / 2;
            int px = x - (int)((long)fx * back / fl) - (int)((long)fy * side / fl), py = y - (int)((long)fy * back / fl) + (int)((long)fx * side / fl);
            px = Math.Clamp(px, One, Map.W * One - One); py = Math.Clamp(py, One, Map.H * One - One);
            spot[order[n]] = Path.Passable(px >> 10, py >> 10, MoverOf(units[order[n]]), team) ? (px, py) : (x, y);
        }
        res.AddRange(spot);
        return res;
    }
}
