using System;
using System.Collections.Generic;

namespace GoatSociety.Sim;

public enum Terrain : byte { Grass, Water, Forest, Gold, Rock }

public sealed class Camp
{
    public int X, Y;                 // tile
    public int Owner = -1;           // player index, or -1
    public int Capturing = -1, Progress;
    public const int Radius = 5, CaptureTicks = 120;
}

/// <summary>Tile grid plus a generator that gives every start position an identical home base.</summary>
public sealed class Map
{
    public readonly int W, H;
    public readonly Terrain[] T;
    public readonly int[] Amount;    // resource left on forest and gold tiles
    public readonly int[] Occ;       // id of the building on this tile, or 0
    public readonly (int x, int y)[] Starts;
    public readonly List<Camp> Camps = new();
    public int Cx => W / 2;
    public int Cy => H / 2;

    static readonly (int, int)[][] StartPct =
    {
        new[] { (17, 17), (83, 83) },
        new[] { (17, 17), (83, 83) },
        new[] { (17, 24), (83, 24), (50, 85) },
        new[] { (17, 17), (83, 83), (83, 17), (17, 83) },
        new[] { (50, 14), (86, 40), (73, 85), (27, 85), (14, 40) },
        new[] { (17, 17), (83, 83), (83, 17), (17, 83), (50, 12), (50, 88) },
    };

    /// <summary>Smallest map with room for everyone's base.</summary>
    public static int MinSize(int players) => players > 4 ? 112 : 72;

    public Map(int size, int players, int seed)
    {
        size = Math.Max(size, MinSize(players));
        W = H = size;
        T = new Terrain[W * H]; Amount = new int[W * H]; Occ = new int[W * H];
        var pct = StartPct[Math.Clamp(players, 1, 6) - 1];
        Starts = new (int, int)[players];
        for (int i = 0; i < players; i++) Starts[i] = (Mirror(pct[i].Item1, W), Mirror(pct[i].Item2, H));
        for (int attempt = 0; ; attempt++)
        {
            Array.Clear(T); Array.Clear(Amount); Camps.Clear();
            Generate(new Rng((ulong)(uint)seed * 31 + (ulong)attempt), players);
            if (Connected() || attempt > 40) break;
        }
    }

    // Starts are tile corners, so the far side must be measured from the far edge to be an exact mirror image.
    static int Mirror(int pct, int size) => pct > 50 ? size - (100 - pct) * size / 100 : pct * size / 100;

    public bool In(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H;
    public int Idx(int x, int y) => y * W + x;

    void Generate(Rng r, int n)
    {
        for (int i = 0; i < W * H * 10 / 3400; i++) Blob(r, n, Terrain.Water, r.Range(2, 5), 16);
        for (int i = 0; i < W * H * 10 / 2600; i++) Blob(r, n, Terrain.Rock, r.Range(1, 4), 14);
        for (int i = 0; i < W * H * 10 / 1500; i++) Blob(r, n, Terrain.Forest, r.Range(2, 5), 14);
        for (int i = 0; i < Math.Max(2, W * H / 5000); i++) Blob(r, n, Terrain.Gold, 1, 22);
        Clear(Cx, Cy, 8);

        foreach (var (sx, sy) in Starts)
        {
            for (int y = -12; y < 12; y++) for (int x = -12; x < 12; x++) if ((2 * x + 1) * (2 * x + 1) + (2 * y + 1) * (2 * y + 1) <= 23 * 23) Put(sx + x, sy + y, Terrain.Grass, 0);
            // Same layout for everyone, flipped so "forward" always points at the map centre.
            int fx = sx * 2 <= W ? 1 : -1, fy = sy * 2 <= H ? 1 : -1;
            void Home(int ox, int oy, int w, int h, Terrain t, int amt)
            {
                for (int y = oy; y < oy + h; y++) for (int x = ox; x < ox + w; x++) Put(fx > 0 ? sx + x : sx - 1 - x, fy > 0 ? sy + y : sy - 1 - y, t, amt);
            }
            Home(7, -4, 3, 3, Terrain.Gold, 420);
            Home(-5, 8, 3, 2, Terrain.Gold, 420);
            Home(-11, -10, 4, 9, Terrain.Forest, 160);
            Home(-3, -11, 9, 3, Terrain.Forest, 160);
            int ex = sx + 15 * fx, ey = sy + 13 * fy; bool crowded = false;
            foreach (var (ox, oy) in Starts) if ((ox, oy) != (sx, sy) && Math.Abs(ox - ex) < 15 && Math.Abs(oy - ey) < 15) crowded = true;
            if (!crowded) Home(14, 12, 3, 3, Terrain.Gold, 480);
        }
        // One neutral camp in front of each base, two thirds of the way to the centre.
        for (int i = 0; i < n; i++)
        {
            int px = Cx - (Cx - Starts[i].x) * 45 / 100, py = Cy - (Cy - Starts[i].y) * 45 / 100;
            if (n == 2) (px, py) = i == 0 ? (Cx + W * 22 / 100, Cy - H * 22 / 100) : (Cx - W * 22 / 100, Cy + H * 22 / 100);
            Clear(px, py, 4);
            Camps.Add(new Camp { X = px, Y = py });
        }
        for (int i = 0; i < W * H; i++)
        {
            int x = i % W, y = i / W;
            if (x == 0 || y == 0 || x == W - 1 || y == H - 1) { T[i] = Terrain.Grass; Amount[i] = 0; }
        }
    }

    void Blob(Rng r, int n, Terrain t, int rad, int keepOut)
    {
        int cx = r.Range(4, W - 5), cy = r.Range(4, H - 5);
        foreach (var (sx, sy) in Starts) if (Math.Abs(cx - sx) < keepOut && Math.Abs(cy - sy) < keepOut) return;
        int amt = t == Terrain.Gold ? 420 : t == Terrain.Forest ? 150 : 0;
        for (int dy = -rad - 1; dy <= rad + 1; dy++)
            for (int dx = -rad - 1; dx <= rad + 1; dx++)
            {
                int jitter = r.Range(-rad, rad);
                if (dx * dx + dy * dy > rad * rad + jitter) continue;
                Put(cx + dx, cy + dy, t, amt);
                if (n % 2 == 0) Put(W - 1 - cx - dx, H - 1 - cy - dy, t, amt);
                if (n == 4) { Put(W - 1 - cy - dy, cx + dx, t, amt); Put(cy + dy, H - 1 - cx - dx, t, amt); }
            }
    }

    void Put(int x, int y, Terrain t, int amt) { if (In(x, y)) { T[Idx(x, y)] = t; Amount[Idx(x, y)] = amt; } }
    void Clear(int cx, int cy, int rad)
    {
        for (int y = -rad; y <= rad; y++) for (int x = -rad; x <= rad; x++) if (x * x + y * y <= rad * rad) Put(cx + x, cy + y, Terrain.Grass, 0);
    }

    bool Connected()
    {
        var seen = new bool[W * H]; var q = new Queue<int>();
        int s = Idx(Starts[0].x, Starts[0].y); q.Enqueue(s); seen[s] = true;
        while (q.Count > 0)
        {
            int c = q.Dequeue(), x = c % W, y = c / W;
            for (int d = 0; d < 4; d++)
            {
                int nx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), ny = y + (d == 2 ? 1 : d == 3 ? -1 : 0);
                if (!In(nx, ny)) continue;
                int k = Idx(nx, ny);
                if (!seen[k] && T[k] == Terrain.Grass) { seen[k] = true; q.Enqueue(k); }
            }
        }
        foreach (var (x, y) in Starts) if (!seen[Idx(x, y)]) return false;
        foreach (var c in Camps) if (!seen[Idx(c.X, c.Y)]) return false;
        return seen[Idx(Cx, Cy)];
    }
}
