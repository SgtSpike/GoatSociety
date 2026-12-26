using System;
using System.Collections.Generic;

namespace GoatSociety.Sim;

[Flags] public enum Mover : byte { None = 0, ClimbsRock = 1, HopsWalls = 2, Breach = 4 }

/// <summary>
/// Shared flow fields. A whole army heading to one place costs one search, however many units it has.
/// Fields go stale when the map changes and are refreshed a few per tick; that order is itself deterministic.
/// </summary>
public sealed class Pathing
{
    public const ushort Unreachable = ushort.MaxValue;
    sealed class Field { public ushort[] Dist; public int Version; public int LastUse; public int BuiltTick; }

    readonly Sim s; readonly Map m;
    readonly Dictionary<long, Field> cache = new();
    readonly List<long> keys = new();
    readonly Stack<ushort[]> pool = new();
    readonly List<int>[] buckets = new List<int>[64];
    int budget, budgetTick = -1;
    public int Version = 1;          // bumped whenever passability changes
    public bool GatesExist;
    public int FieldsBuilt;

    static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 }, DY = { 0, 0, 1, -1, 1, -1, 1, -1 };

    public Pathing(Sim sim) { s = sim; m = sim.Map; for (int i = 0; i < 64; i++) buckets[i] = new List<int>(); }

    /// <summary>0 = blocked, 1 = open, 2 = enemy building that a breaching unit would have to chew through.</summary>
    int Pass(int idx, Mover mv, int team)
    {
        var t = m.T[idx];
        if (t != Terrain.Grass && !(t == Terrain.Rock && (mv & Mover.ClimbsRock) != 0)) return 0;
        int occ = m.Occ[idx];
        if (occ == 0) return 1;
        var b = s.BuildingById(occ);
        if (b == null) return 1;
        var k = b.Kind;
        if (k == BuildingKind.Gate && b.Done && s.Players[b.Owner].Team == team) return 1;
        if ((k == BuildingKind.Wall || k == BuildingKind.Gate) && (mv & Mover.HopsWalls) != 0) return 1;
        if ((mv & Mover.Breach) != 0 && s.Players[b.Owner].Team != team) return 2;
        return 0;
    }

    public bool Passable(int x, int y, Mover mv, int team) => m.In(x, y) && Pass(m.Idx(x, y), mv, team) == 1;

    /// <summary>Distance field towards a tile rectangle. A blocked goal is approached from the nearest open tiles around it.</summary>
    public ushort[] Get(int gx, int gy, int gw, int gh, Mover mv, int team)
    {
        int teamKey = GatesExist || (mv & Mover.Breach) != 0 ? team + 1 : 0;
        long key = (long)gx | (long)gy << 9 | (long)gw << 18 | (long)gh << 22 | (long)(byte)mv << 26 | (long)teamKey << 30;
        if (budgetTick != s.Tick) { budgetTick = s.Tick; budget = 6; }
        if (cache.TryGetValue(key, out var f))
        {
            f.LastUse = s.Tick;
            if (f.Version == Version || budget <= 0) return f.Dist;
            budget--;
        }
        else
        {
            if (cache.Count >= 220) Evict();
            f = new Field { Dist = pool.Count > 0 ? pool.Pop() : new ushort[m.W * m.H], LastUse = s.Tick };
            cache[key] = f; keys.Add(key);
        }
        Build(f.Dist, gx, gy, gw, gh, mv, team);
        f.Version = Version; f.BuiltTick = s.Tick;
        return f.Dist;
    }

    void Evict()
    {
        // Drop the least recently used half. Ties break on insertion order, so every machine evicts the same fields.
        var ages = new List<int>(keys.Count);
        foreach (var k in keys) ages.Add(cache[k].LastUse);
        ages.Sort();
        int cut = ages[ages.Count / 2];
        int w = 0, dropped = 0, limit = keys.Count / 2;
        for (int i = 0; i < keys.Count; i++)
        {
            var f = cache[keys[i]];
            if (f.LastUse <= cut && dropped < limit) { pool.Push(f.Dist); cache.Remove(keys[i]); dropped++; }
            else keys[w++] = keys[i];
        }
        keys.RemoveRange(w, keys.Count - w);
    }

    void Build(ushort[] dist, int gx, int gy, int gw, int gh, Mover mv, int team)
    {
        FieldsBuilt++;
        Array.Fill(dist, Unreachable);
        int W = m.W, H = m.H, count = 0;
        void Seed(int x, int y)
        {
            if (!m.In(x, y)) return;
            int i = m.Idx(x, y);
            if (dist[i] == 0 || Pass(i, mv, team) != 1) return;
            dist[i] = 0; buckets[0].Add(i); count++;
        }
        for (int y = 0; y < gh; y++) for (int x = 0; x < gw; x++) Seed(gx + x, gy + y);
        for (int r = 1; r <= 10 && count == 0; r++)
        {
            for (int x = gx - r; x < gx + gw + r; x++) { Seed(x, gy - r); Seed(x, gy + gh - 1 + r); }
            for (int y = gy - r + 1; y < gy + gh + r - 1; y++) { Seed(gx - r, y); Seed(gx + gw - 1 + r, y); }
        }
        for (int cur = 0; count > 0; cur++)
        {
            var b = buckets[cur & 63];
            for (int bi = 0; bi < b.Count; bi++)
            {
                int c = b[bi]; count--;
                if (dist[c] != cur) continue;
                int cx = c % W, cy = c / W;
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + DX[d], ny = cy + DY[d];
                    if ((uint)nx >= (uint)W || (uint)ny >= (uint)H) continue;
                    int n = ny * W + nx;
                    if (dist[n] <= cur + 5) continue;
                    int p = Pass(n, mv, team);
                    if (p == 0) continue;
                    if (d >= 4 && (Pass(cy * W + nx, mv, team) != 1 || Pass(ny * W + cx, mv, team) != 1)) continue;
                    int nd = cur + (d < 4 ? 5 : 7) + (p == 2 ? 45 : 0);
                    if (nd >= dist[n] || nd >= Unreachable) continue;
                    dist[n] = (ushort)nd; buckets[nd & 63].Add(n); count++;
                }
            }
            b.Clear();
        }
    }

    /// <summary>Best neighbouring tile to step to, or -1 when already at the goal or cut off.</summary>
    public int NextTile(ushort[] dist, int x, int y, Mover mv, int team)
    {
        int best = -1, bd = dist[m.Idx(x, y)];
        for (int d = 0; d < 8; d++)
        {
            int nx = x + DX[d], ny = y + DY[d];
            if (!m.In(nx, ny)) continue;
            int n = m.Idx(nx, ny);
            if (dist[n] >= bd) continue;
            if (d >= 4 && (Pass(m.Idx(nx, y), mv, team) != 1 || Pass(m.Idx(x, ny), mv, team) != 1)) continue;
            bd = dist[n]; best = n;
        }
        return best;
    }

    /// <summary>True if a unit can walk the straight line between two points.</summary>
    public bool Clear(int x0, int y0, int x1, int y1, Mover mv, int team)
    {
        const int One = Data.One;
        int dx = x1 - x0, dy = y1 - y0, len = FMath.Dist(dx, dy);
        if (len == 0) return true;
        int ox = -dy * 300 / len, oy = dx * 300 / len;
        if (len > 30 * One) return false;
        int steps = len / (One / 2) + 1;
        for (int i = 1; i <= steps; i++)
        {
            int px = x0 + (int)((long)dx * i / steps), py = y0 + (int)((long)dy * i / steps);
            if (!Passable((px + ox) >> 10, (py + oy) >> 10, mv, team) || !Passable((px - ox) >> 10, (py - oy) >> 10, mv, team)) return false;
        }
        return true;
    }

    public (int x, int y)? NearestOpen(int x, int y, Mover mv, int team, int maxR = 12)
    {
        for (int r = 0; r <= maxR; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && Passable(x + dx, y + dy, mv, team)) return (x + dx, y + dy);
        return null;
    }
}
