using System.Collections.Generic;
using System.Linq;
using Godot;
using GoatSociety.Sim;
using Facts = Godot.Collections.Dictionary;

namespace Herd;

/// <summary>
/// Tells the bug reporter (addons/bug_reporter, F2) what was going on. Each report from a match carries
/// game.sav, the full command history: open it with  play.bat --load=C:\path\to\game.sav --slot=0
/// (the slot is in the report) to stand at the exact moment it was sent.
/// </summary>
public static class BugReports
{
    static Node reporter;
    public static Node Reporter => reporter;
    public static bool IsOpen => reporter != null && (bool)reporter.Get("is_open");

    public static void Connect(Main m)
    {
        reporter = m.GetNodeOrNull("/root/BugReporter"); if (reporter == null) return;
        reporter.Connect("opening", Callable.From(() =>
        {
            reporter.Set("player_name", Settings.Name);
            // Freezing would stall everyone else in a network game or lobby, so only offline play stops.
            reporter.Set("pause_game", m.Current is null or HostSession { Offline: true });
        }));
        reporter.Set("describe_with", Callable.From(() => Describe(m)));
        reporter.Set("attach_with", Callable.From(() => Attach(m)));
    }

    static Facts Describe(Main m)
    {
        var f = new Facts { ["Rules version"] = Data.Version, ["Graphics"] = new[] { "Low", "Medium", "High" }[Mathf.Clamp(Settings.Quality, 0, 2)] };
        var s = m.Current; f["Playing"] = s switch { null => "in the menus", HostSession { Offline: true } => "alone", HostSession => "online, as host", _ => "online, joined someone's game" };
        if (m.Game is not { } g || !GodotObject.IsInstanceValid(g))
        {
            if (s != null) f["Lobby"] = $"{s.Lobby.Mode}, map size {s.Lobby.MapSize}, {s.Lobby.Slots.Count} players";
            return f;
        }
        var sim = g.World.S; var c = sim.Config; int me = s.MySlot;
        f["Mode"] = c.Mode + (c.Mode == GameMode.Survival ? $", {c.WaveDifficulty} waves, wave {sim.Wave}" : ""); f["Seed and map size"] = $"{c.Seed}, {c.MapSize}";
        f["Game time"] = $"{Ui.Clock(sim.Tick)} (tick {sim.Tick})" + (sim.Over ? ", finished" : s.Paused ? ", paused" : "") + (g.World.Me < 0 ? ", watching after defeat" : "");
        f["Reporter's slot"] = me; f["State checksum"] = sim.Checksum().ToString("x8");
        foreach (var p in sim.Players.Where(p => !p.Wild))
            f[$"Player {p.Index}"] = $"{p.Def.Name}, team {p.Team + 1}, {(p.Ai != null ? $"{c.Slots[p.Index].Difficulty} AI" : "person")}{(p.Defeated ? ", defeated" : "")}, {p.Wood} wood, {p.Gold} gold, {p.Food}/{p.FoodCap} food, {sim.Units.Count(u => u.Owner == p.Index)} units, {sim.Buildings.Count(b => b.Owner == p.Index)} buildings";
        var focus = g.World.Cam.Focus; f["Looking at tile"] = $"{focus.X:0}, {focus.Z:0}";
        var picked = g.World.Selected.Select(sim.Get).Where(e => e != null).ToList();
        if (picked.Count > 0) f["Selected"] = string.Join(", ", picked.GroupBy(e => e is Unit u ? u.Def.Name : ((Building)e).Def.Name).Select(x => $"{x.Count()} {x.Key} (first is #{x.First().Id}{(x.First() is Unit v ? ", " + v.Order.Kind : "")})"));
        if (g.Controls.Aim != Aim.None) f["Aiming"] = g.Controls.Aim + (g.Controls.Aim == Aim.Place ? " " + g.Controls.Placing : "");
        return f;
    }

    static Facts Attach(Main m) => m.Game is { } g && GodotObject.IsInstanceValid(g) ? new Facts { ["game.sav"] = Wire.PackHistory(g.Session.Player.History) } : new Facts();
}
