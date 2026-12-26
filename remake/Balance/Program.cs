using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GoatSociety.Sim;

// Headless tools: `test` checks the rules and networking, the rest measure balance.
//   dotnet run -c Release -- test | tribes [games] [mode] | mirror [games] [koth] | duel | survival [games] | trace A B [seed]
static class Program
{
    static readonly Tribe[] All = Enum.GetValues<Tribe>();

    static int Main(string[] a)
    {
        // Try hill bonuses without editing the rules: HILL=goats,cows,sheep,pigs,chickens
        if (Environment.GetEnvironmentVariable("HILL") is { Length: > 0 } hill) { var pct = hill.Split(','); for (int i = 0; i < 5; i++) Data.Tribes[i].HillGuardPct = int.Parse(pct[i]); }
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;   // keep the machine usable
        string cmd = a.Length > 0 ? a[0] : "help";
        int n = a.Length > 1 && int.TryParse(a[1], out int v) ? v : 20;
        switch (cmd)
        {
            case "test": return Tests.Run();
            case "tribes": Tribes(n, a.Length > 2 && a[2] == "koth" ? GameMode.KingOfTheHill : GameMode.Standard); return 0;
            case "mirror": Mirror(n, a.Length > 2 && a[2] == "koth" ? GameMode.KingOfTheHill : GameMode.Standard); return 0;
            case "duel": Duels(); return 0;
            case "survival": Survival(n); return 0;
            case "trace": Trace(Enum.Parse<Tribe>(a[1], true), Enum.Parse<Tribe>(a[2], true), a.Length > 3 ? int.Parse(a[3]) : 1, a.Length > 4 && a[4] == "koth" ? GameMode.KingOfTheHill : GameMode.Standard); return 0;
            default: Console.WriteLine("usage: test | tribes [games] [koth] | mirror [games] [koth] | duel | survival [games] | trace A B [seed] [koth]"); return 1;
        }
    }

    /// <summary>Set SEEDS=50000 (any number) to check a change on maps it was not tuned on.</summary>
    static readonly int SeedBase = int.TryParse(Environment.GetEnvironmentVariable("SEEDS"), out int n) ? n : 0;
    public static GameConfig Versus(Tribe x, Tribe y, int seed, GameMode mode, int size = 80) => new()
    {
        Seed = seed + SeedBase, MapSize = size, Mode = mode,
        Slots = { new Slot { Name = "A", Tribe = x, Team = 0, Ai = true }, new Slot { Name = "B", Tribe = y, Team = 1, Ai = true } }
    };

    static void Tribes(int games, GameMode mode)
    {
        var jobs = new List<(int x, int y, int seed, bool swap)>();
        for (int x = 0; x < 5; x++) for (int y = x + 1; y < 5; y++) for (int g = 0; g < games; g++) jobs.Add((x, y, 1000 + (x * 5 + y) * 200 + g / 2, g % 2 == 1));   // each pairing gets its own maps, played from both sides
        var win = new double[5, 5]; var cnt = new int[5, 5]; var mins = new ConcurrentBag<double>(); int draws = 0, slotA = 0, decided = 0; long ticks = 0;
        var gate = new object(); var sw = Stopwatch.StartNew();
        Parallel.ForEach(Partitioner.Create(jobs, EnumerablePartitionerOptions.NoBuffering), j =>
        {
            var s = new Sim(Versus((Tribe)(j.swap ? j.y : j.x), (Tribe)(j.swap ? j.x : j.y), j.seed, mode));
            while (!s.Over && s.Tick < 30 * 60 * 20) s.Step(null);
            lock (gate)
            {
                ticks += s.Tick; cnt[j.x, j.y]++; mins.Add(s.Tick / 1200.0);
                if (!s.Over) { draws++; win[j.x, j.y] += 0.5; return; }
                decided++; if (s.WinnerTeam == 0) slotA++;
                if ((s.WinnerTeam == 0) != j.swap) win[j.x, j.y]++;
            }
        });
        Console.WriteLine($"{mode}: {jobs.Count} games in {sw.Elapsed.TotalSeconds:0}s ({ticks / sw.Elapsed.TotalSeconds / 20:0}x realtime), median {mins.OrderBy(m => m).ElementAt(mins.Count / 2):0.0} min, longest {mins.Max():0.0}, draws {draws}, start position A wins {100.0 * slotA / Math.Max(1, decided):0}%");
        Console.WriteLine("row win% vs   " + string.Join(" ", All.Select(t => $"{t,9}")) + "   overall");
        for (int x = 0; x < 5; x++)
        {
            double tot = 0; var cells = new List<string>();
            for (int y = 0; y < 5; y++)
            {
                double r = x == y ? 0.5 : x < y ? win[x, y] / cnt[x, y] : 1 - win[y, x] / cnt[y, x];
                if (x != y) tot += r; cells.Add($"{r * 100,8:0}%");
            }
            Console.WriteLine($"{(Tribe)x,-13} {string.Join(" ", cells)} {tot / 4 * 100,8:0}%");
        }
    }

    /// <summary>The same tribe on both sides, every game on a new map: any lean here is an unfair start position.</summary>
    static void Mirror(int games, GameMode mode)
    {
        int a = 0, b = 0, draws = 0;
        Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, games * 5).ToList(), EnumerablePartitionerOptions.NoBuffering), g =>
        {
            var s = new Sim(Versus((Tribe)(g % 5), (Tribe)(g % 5), 20000 + g, mode));
            while (!s.Over && s.Tick < 30 * 60 * 20) s.Step(null);
            if (!s.Over) Interlocked.Increment(ref draws); else if (s.WinnerTeam == 0) Interlocked.Increment(ref a); else Interlocked.Increment(ref b);
        });
        double p = 100.0 * a / Math.Max(1, a + b);
        Console.WriteLine($"{mode} mirror: start A wins {p:0.0}% of {a + b} (chance alone gives 50 +/- {100 / Math.Sqrt(Math.Max(1, a + b)):0.0}), draws {draws}");
    }

    /// <summary>Equal-cost fights in the open, to see whether the counter triangle holds.</summary>
    static void Duels()
    {
        var roles = new[] { Role.Melee, Role.Ranged, Role.Heavy };
        var units = All.SelectMany(t => roles.Select(r => Data.Unit(t, r))).ToArray();
        Console.WriteLine("Surviving value share when equal-cost groups fight (positive = row wins)");
        Console.WriteLine($"{"",-14}" + string.Join("", units.Select(u => $"{u.Name[..Math.Min(6, u.Name.Length)],7}")));
        var rows = units.AsParallel().AsOrdered().Select(x => $"{x.Name,-14}" + string.Join("", units.Select(y => $"{Duel(x, y),7:0}"))).ToArray();
        foreach (var r in rows) Console.WriteLine(r);
    }
    public static double Duel(UnitDef x, UnitDef y, int budget = 1400)
    {
        var cfg = Versus(x.Tribe, y.Tribe, 5, GameMode.Standard); cfg.Slots[0].Ai = cfg.Slots[1].Ai = false;
        var s = new Sim(cfg);
        int na = Math.Max(1, budget * x.Batch / x.Value), nb = Math.Max(1, budget * y.Batch / y.Value);
        int cx = s.Map.Cx * 1024, cy = s.Map.Cy * 1024;
        var A = new List<Unit>(); var B = new List<Unit>();
        for (int i = 0; i < na; i++) A.Add(s.AddUnit(x, cx - 5000 - i / 8 * 900, cy + (i % 8 - 4) * 900, 0));
        for (int i = 0; i < nb; i++) B.Add(s.AddUnit(y, cx + 5000 + i / 8 * 900, cy + (i % 8 - 4) * 900, 1));
        var ca = new Command { Kind = CmdKind.AttackMove, Player = 0, X = cx + 3000, Y = cy, Units = A.Select(u => u.Id).ToArray() };
        var cb = new Command { Kind = CmdKind.AttackMove, Player = 1, X = cx - 3000, Y = cy, Units = B.Select(u => u.Id).ToArray() };
        s.Step(new List<Command> { ca, cb });
        for (int i = 0; i < 1800 && A.Any(u => !u.Dead) && B.Any(u => !u.Dead); i++) s.Step(null);
        double Left(List<Unit> l) => l.Where(u => !u.Dead).Sum(u => (double)u.Hp / u.MaxHp) / l.Count * 100;
        return Left(A) - Left(B);
    }

    static void Survival(int games)
    {
        var res = new ConcurrentDictionary<(Difficulty, Tribe), ConcurrentBag<int>>();
        var jobs = (from df in Enum.GetValues<Difficulty>() from t in All from g in Enumerable.Range(0, games) select (df, t, g)).ToList();
        Parallel.ForEach(Partitioner.Create(jobs, EnumerablePartitionerOptions.NoBuffering), j =>
        {
            var s = new Sim(new GameConfig { Seed = 500 + j.g + SeedBase, MapSize = 80, Mode = GameMode.Survival, WaveDifficulty = j.df, Slots = { new Slot { Tribe = j.t, Ai = true } } });
            while (!s.Over && s.Tick < 40 * 60 * 20) s.Step(null);
            res.GetOrAdd((j.df, j.t), _ => new()).Add(s.Wave);
        });
        foreach (var df in Enum.GetValues<Difficulty>())
            Console.WriteLine($"{df,-7} median wave (min-max): " + string.Join("  ", All.Select(t => { var o = res[(df, t)].OrderBy(w => w).ToArray(); return $"{t} {o[o.Length / 2]} ({o[0]}-{o[^1]})"; })));
    }

    static void Trace(Tribe x, Tribe y, int seed, GameMode mode)
    {
        var s = new Sim(Versus(x, y, seed, mode)); var sw = Stopwatch.StartNew(); double worst = 0;
        while (!s.Over && s.Tick < 45 * 60 * 20)
        {
            double t0 = sw.Elapsed.TotalMilliseconds; s.Step(null); worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds - t0);
            if (s.Tick % 600 != 0) continue;
            Console.Write($"{s.Tick / 1200.0,5:0.0}m ");
            for (int i = 0; i < 2; i++)
            {
                var p = s.Players[i]; int w = s.Units.Count(u => u.Owner == i && u.Def.Role == Role.Worker);
                string comp = string.Join("/", new[] { Role.Melee, Role.Ranged, Role.Heavy, Role.Siege, Role.Special }.Select(r => s.Units.Count(u => u.Owner == i && u.Def.Role == r)));
                int idle = s.Units.Count(u => u.Owner == i && u.Def.Role == Role.Worker && u.Order.Kind == OrderKind.None);
                Console.Write($"| {p.Tribe,-8} {p.Wood,4}w {p.Gold,4}g {p.Food,3}/{p.FoodCap,-3} wk{w,2}(idle{idle}) {comp,-14} bld{s.Buildings.Count(b => b.Owner == i),2} tech{System.Numerics.BitOperations.PopCount((uint)p.Techs)} koth{p.KothTicks / 20,3} ");
            }
            Console.WriteLine();
        }
        Console.WriteLine($"over={s.Over} winner={(s.WinnerTeam < 0 ? "-" : s.Players[s.WinnerTeam].Tribe)} at {s.Tick / 1200.0:0.0}m; {sw.ElapsedMilliseconds}ms total, worst tick {worst:0.0}ms, fields {s.Path.FieldsBuilt}");
    }
}
