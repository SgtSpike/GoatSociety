using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>Entry point: swaps between the menus (with a live AI battle behind them) and a match.</summary>
public partial class Main : Node
{
    public static string SaveDir => ProjectSettings.GlobalizePath("user://saves");
    public GameScreen Game => game; Menus menus; GameScreen game; World demo; TurnPlayer demoPlayer; readonly Dictionary<string, string> args = new();
    public override void _Ready()
    {
        foreach (var a in OS.GetCmdlineUserArgs()) { var p = a.TrimStart('-').Split('=', 2); args[p[0]] = p.Length > 1 ? p[1] : ""; }
        Settings.Load(); if (args.TryGetValue("name", out var nm)) Settings.Name = nm; Settings.Apply(GetViewport()); Assets.Init(); AddChild(new Audio()); AddChild(new Icons()); BugReports.Connect(this);
        if (args.Count > 0 && AutoRun.Wanted(args)) { AddChild(new AutoRun { M = this, Args = args }); return; }
        ShowMenus();
        // Open a save or the game.sav from a bug report: --load=path [--slot=0]
        if (args.TryGetValue("load", out var save) && Load(save, args.TryGetValue("slot", out var sl) && int.TryParse(sl, out int slot) ? slot : -1) is { } bad) menus.Notice(bad, menus.Title);
    }
    /// <summary>The lobby or match we are in, if any.</summary>
    public Session Current;
    public Menus ShowMenus(string notice = null)
    {
        if (game != null) { game.QueueFree(); game = null; }
        Current = null;
        if (demo == null)
        {
            var c = new GameConfig { Seed = (int)(GD.Randi() % 9999) + 1, MapSize = 80, Mode = GameMode.KingOfTheHill }; var t = Enumerable.Range(0, 5).OrderBy(_ => GD.Randi()).ToArray(); for (int i = 0; i < 2; i++) c.Slots.Add(new Slot { Tribe = (Tribe)t[i], Team = i, Ai = true });
            demoPlayer = new TurnPlayer(new History { Config = c }); for (int i = 1; i < 1700; i++) { demoPlayer.Push(i, new List<Command>()); demoPlayer.StepOne(); }
            demo = new World(demoPlayer, -1); AddChild(demo); demo.Cam.Demo = true; demo.Cam.Zoom = 19; var hq = demo.S.Buildings[0]; demo.Cam.JumpTo(demo.ToWorld(hq.X + 1500, hq.Y + 3000));
        }
        menus?.QueueFree(); menus = new Menus { M = this }; AddChild(menus); if (notice != null) menus.Notice(notice, menus.Title); return menus;
    }
    public override void _Process(double delta)
    {
        if (demo == null) return; if (demoPlayer.Buffered < 3) demoPlayer.Push(demoPlayer.Sim.Tick + demoPlayer.Buffered + 1, new List<Command>()); demoPlayer.Update(delta);
        if (demoPlayer.Sim.Over && menus != null) { demo.QueueFree(); demo = null; }
    }
    public GameScreen StartGame(Session s)
    {
        if (demo != null) { demo.QueueFree(); demo = null; } menus?.QueueFree(); menus = null; if (game != null) { RemoveChild(game); game.QueueFree(); }
        Current = s; game = new GameScreen { M = this, Session = s }; AddChild(game); return game;
    }
    public string Load(string path, int slot = -1)
    {
        try
        {
            var h = Wire.UnpackHistory(File.ReadAllBytes(path)); int me = 0; var parts = Path.GetFileNameWithoutExtension(path).Split('@'); if (parts.Length > 1) int.TryParse(parts[1], out me); if (slot >= 0) me = slot; me = Math.Clamp(me, 0, h.Config.Slots.Count - 1);
            var host = new HostSession(null, Settings.Name, Tribe.Goats); host.StartFrom(h); host.MySlot = me; StartGame(host); GD.Print($"Opened a saved game: {h.Config.Mode}, seed {h.Config.Seed}, slot {me}, tick {h.Tick}");
            for (int i = 0; i < h.Config.Slots.Count; i++) if (i != me && !h.Config.Slots[i].Ai) host.CoverSlot(i); return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return "That save could not be loaded. " + e.Message; }
    }
}

/// <summary>One match in progress.</summary>
public partial class GameScreen : Node
{
    public Main M; public Session Session; public World World; public Hud Hud; public Controls Controls; public readonly List<(Vector3 p, Color c, float t)> Pings = new(); public bool Automated;
    Control overlay; Label banner; bool ended; TurnPlayer shown;
    public bool Blocked => overlay != null || Hud.Typing || BugReports.IsOpen || Session.Player.Buffered > 100;
    public override void _Ready()
    {
        Session.OnLobby = null; Session.OnStart = Rebuild; Session.OnChat = (w, t) => Hud?.Say(w == "" ? t : $"{w}: {t}", w == "" ? Ui.Dim : Ui.Ink, 9); Build();
        banner = Ui.Outlined(Ui.Text("", 34, Ui.Gold, HorizontalAlignment.Center), 12); banner.Pin(.5f, .5f); banner.MouseFilter = Control.MouseFilterEnum.Ignore; banner.ZIndex = 5; AddChild(banner);
    }
    void Build() { shown = Session.Player; World = new World(shown, Session.MySlot); AddChild(World); Controls = new Controls { G = this }; AddChild(Controls); Hud = new Hud { G = this }; AddChild(Hud); World.OnEvent = Hud.OnEvent; }
    /// <summary>The host resent the game (after a rejoin or a sync repair), so start drawing the new copy.</summary>
    void Rebuild() { foreach (var n in new Node[] { World, Controls, Hud }) { RemoveChild(n); n.QueueFree(); } Build(); MoveChild(banner, -1); }

    public override void _Process(double delta)
    {
        Session.Update(delta); if (Session.Player != shown) return;
        if (Session.Error != null) { Session.Close(); M.ShowMenus(Session.Error); return; }
        int behind = Session.Player.Buffered; banner.Text = behind > 100 ? $"Catching up…  {Ui.Clock(World.S.Tick)}" : Session.Paused && overlay == null ? $"Paused by {Session.PausedBy}" : "";
        if (World.S.Over && !ended) { ended = true; End(); }
    }
    bool Solo => Session is HostSession { Alone: true };

    public void Save(string name)
    {
        try { Directory.CreateDirectory(Main.SaveDir); File.WriteAllBytes(Path.Combine(Main.SaveDir, $"{name}@{Session.MySlot}.goat"), Wire.PackHistory(Session.Player.History)); Hud.Say("Game saved", Ui.Good); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Hud.Say("Could not save: " + e.Message, Ui.Bad); }
    }
    void Overlay(Control c) { if (overlay != null) { RemoveChild(overlay); overlay.QueueFree(); } overlay = c; if (c != null) { c.Theme = Ui.Theme; AddChild(c); } }
    public void ToggleMenu()
    {
        if (overlay != null) { if (ended) return; Overlay(null); if (Solo) Session.SetPaused(false); return; }
        if (Solo) Session.SetPaused(true);
        var root = new CenterContainer(); root.Fill(); var v = root.Add(new PanelContainer()).Add(Ui.V(10)); v.Add(Ui.Text(Solo ? "Paused" : "Menu", 26, Ui.Gold, HorizontalAlignment.Center)); void B(string s, Action a) => v.Add(Ui.Btn(s, a, 300, 20));
        B("Resume", ToggleMenu); if (!Solo) B(Session.Paused ? "Unpause for everyone" : "Pause for everyone", () => { Session.SetPaused(!Session.Paused); Overlay(null); }); B("Save game", () => { Save($"{World.S.Players[Math.Max(0, Session.MySlot)].Def.Name}, {Session.Player.Sim.Config.Mode} at {Ui.Clock(World.S.Tick).Replace(':', '.')}"); ToggleMenu(); });
        B("Settings", () => { var m = new Menus { M = M }; Overlay(m.SettingsPage(() => { Overlay(null); if (Solo) Session.SetPaused(false); m.QueueFree(); })); AddChild(m); m.Visible = false; });
        if (Solo) foreach (var (n, sp) in new[] { ("Normal speed", 1.0), ("Fast (2×)", 2.0) }) if (((HostSession)Session).Speed != sp) B(n, () => { ((HostSession)Session).Speed = sp; ToggleMenu(); });
        B("Surrender", () => { Session.SetPaused(false); Session.Issue(new Command { Kind = CmdKind.Resign }); Overlay(null); }); B("Leave to main menu", Leave); Overlay(root);
    }
    void Leave() { if (Session is ClientSession && World.S.Over) { Settings.RejoinToken = 0; Settings.Save(); } Session.Close(); M.ShowMenus(); }
    public override void _UnhandledInput(InputEvent e) { if (overlay != null && !ended && e is InputEventKey { Pressed: true, Keycode: Key.Escape }) { ToggleMenu(); GetViewport().SetInputAsHandled(); } }

    void End()
    {
        var s = World.S; bool surv = s.Config.Mode == GameMode.Survival, won = !surv && s.WinnerTeam == World.MyTeam; Audio.I?.Ui(won ? "victory" : "defeat", 0);
        var root = new CenterContainer(); root.Fill(); var v = root.Add(new PanelContainer()).Add(Ui.V(10)); v.Add(Ui.Text(surv ? $"You held out for {s.Wave} waves" : won ? "Victory!" : "Defeat", 44, won || surv ? Ui.Gold : Ui.Bad, HorizontalAlignment.Center)); v.Add(Ui.Text(surv ? $"Survived {Ui.Clock(s.Tick)}" : won ? "You are the G.O.A.T." : "Even the greatest herds stumble.", 18, Ui.Dim, HorizontalAlignment.Center));
        var g = v.Add(new GridContainer { Columns = 7 }); g.AddThemeConstantOverride("h_separation", 26); foreach (string h in new[] { "Herd", "Trained", "Lost", "Kills", "Razed", "Wood", "Gold" }) g.Add(Ui.Text(h, 15, Ui.Dim));
        foreach (var p in s.Players) { if (p.Wild) continue; g.Add(Ui.Text($"{p.Name} ({p.Def.Name})", 17, Assets.ColorOf(s, p.Index).Lightened(.25f))); foreach (int n in new[] { p.UnitsMade, p.UnitsLost, p.Kills, p.Razed, p.WoodGathered, p.GoldGathered }) g.Add(Ui.Text(n.ToString(), 17)); }
        var r = v.Add(Ui.H()); r.Alignment = BoxContainer.AlignmentMode.Center; r.Add(Ui.Btn("Look around", () => Overlay(null))); r.Add(Ui.Btn("Main menu", Leave, 200)); Overlay(root);
    }
}

/// <summary>Scripted runs used for screenshots and end-to-end network checks: pass options after "--".</summary>
public partial class AutoRun : Node
{
    public Main M; public Dictionary<string, string> Args; double t; GameScreen g; Session s; string scene; int shots; double lastFps; int frames; double worst;
    public static bool Wanted(Dictionary<string, string> a) => a.ContainsKey("scene");
    string Arg(string k, string d) => Args.TryGetValue(k, out var v) ? v : d;
    double At => double.Parse(Arg("at", "4"), System.Globalization.CultureInfo.InvariantCulture);
    public override void _Ready()
    {
        scene = Arg("scene", "menu"); int ticks = int.Parse(Arg("ticks", "0")); var tribe = Enum.Parse<Tribe>(Arg("tribe", "goats"), true); var mode = Enum.Parse<GameMode>(Arg("mode", "Standard"), true);
        switch (scene)
        {
            case "menu": M.ShowMenus(); break; case "tribes": M.ShowMenus().Tribes((int)tribe); break;
            case "lobby": { var h = new HostSession(null, Settings.Name, tribe); h.AddAi(Tribe.Cows, 1, Difficulty.Normal); h.AddAi(Tribe.Pigs, 2, Difficulty.Hard); M.ShowMenus().Lobby(h); break; }
            case "end": { ticks = 0; goto default; }
            case "settings": { var m = M.ShowMenus(); m.AddChild(m.SettingsPage(() => { })); break; }
            case "host": { var tr = EnetTransport.Host(EnetTransport.Port, out var err); if (tr == null) { GD.Print("AUTORUN FAIL " + err); GetTree().Quit(1); return; } var h = new HostSession(tr, "HostBot", tribe); h.AddOpen(1); h.Lobby.MapSize = 80; s = h; break; }
            case "join": s = new ClientSession(EnetTransport.Join(Arg("ip", "127.0.0.1"), out _), "JoinBot", tribe, ulong.Parse(Arg("token", "0"))); break;
            default:
                {
                    int n = int.Parse(Arg("players", "2")); var c = new GameConfig { Seed = int.Parse(Arg("seed", "7")), MapSize = int.Parse(Arg("size", "80")), Mode = mode }; for (int i = 0; i < n; i++) c.Slots.Add(new Slot { Name = i == 0 ? Settings.Name : "Rival " + i, Tribe = i == 0 ? tribe : i == 1 && Args.ContainsKey("foe") ? Enum.Parse<Tribe>(Args["foe"], true) : (Tribe)(((int)tribe + i) % 5), Team = i, Ai = i > 0 || ticks > 0 });
                    var host = new HostSession(null, Settings.Name, tribe); host.StartFrom(new History { Config = c, Tick = ticks }); while (host.Player.Buffered > 0) host.Player.StepOne(); g = M.StartGame(host); g.Automated = true; if (scene == "battle") Battle(g.World.S); if (scene == "end") { var foe = g.World.S.Buildings.First(b => b.Owner == 1 && b.Kind == BuildingKind.HQ); g.World.S.Apply(new Command { Kind = CmdKind.Resign, Player = 1 }); } if (scene == "out") host.Issue(new Command { Kind = CmdKind.Resign }); if (scene == "pause") g.ToggleMenu(); if (scene == "input") { AddChild(new InputCheck { M = M, G = g, Shot = Args.GetValueOrDefault("shot"), Live = Args.ContainsKey("live") }); SetProcess(false); return; } Focus(); break;
                }
        }
    }
    /// <summary>Drop two mixed armies in front of the camera.</summary>
    void Battle(Sim s)
    {
        int cx = s.Map.Cx * 1024, cy = s.Map.Cy * 1024; foreach (var c in s.Map.Camps) { }
        for (int p = 0; p < 2; p++) { var ids = new List<int>(); for (int i = 0; i < 40; i++) { var role = i < 5 ? Role.Heavy : i < 20 ? Role.Melee : i < 34 ? Role.Ranged : i < 36 ? Role.Siege : Role.Special; int side = p == 0 ? -1 : 1; ids.Add(s.AddUnit(Data.Unit(s.Players[p].Tribe, role), cx + side * (3600 + i / 8 * 1150), cy + (i % 8 - 4) * 1100, p).Id); } s.Apply(new Command { Kind = CmdKind.AttackMove, Player = (byte)p, X = cx, Y = cy, Units = ids.ToArray() }); }
    }
    void Focus()
    {
        if (Args.TryGetValue("look", out var l)) { var p = l.Split(','); g.World.Cam.JumpTo(new Vector3(p[0].ToFloat(), 0, p[1].ToFloat())); } else if (scene == "battle") g.World.Cam.JumpTo(new Vector3(g.World.S.Map.Cx, 0, g.World.S.Map.Cy + 1.5f)); if (Args.TryGetValue("zoom", out var z)) g.World.Cam.Zoom = z.ToFloat(); if (Args.ContainsKey("reveal")) g.World.Me = 0;
        switch (Arg("select", "")) { case "hq": g.World.Selected.Add(g.World.S.Buildings.First(b => b.Owner == 0 && b.Kind == BuildingKind.HQ).Id); break; case "army": foreach (var u in g.World.S.Units) if (u.Owner == 0 && u.Def.Role != Role.Worker) g.World.Selected.Add(u.Id); break; case "workers": foreach (var u in g.World.S.Units) if (u.Owner == 0 && u.Def.Role == Role.Worker) g.World.Selected.Add(u.Id); g.Hud.BuildPage = true; break; case "academy": if (g.World.S.Buildings.FirstOrDefault(b => b.Owner == 0 && b.Kind == BuildingKind.Academy) is { } a) g.World.Selected.Add(a.Id); break; }
    }
    public override void _Process(double delta)
    {
        t += delta; frames++; if (t > 1.5) worst = Math.Max(worst, delta); if (s != null) Net(delta);
        if (t < At || shots > 0) return; shots++;
        if (Args.TryGetValue("shot", out var path)) { var im = GetViewport().GetTexture().GetImage(); im.SavePng(path); }
        if (g != null) GD.Print($"AUTORUN fps {frames / t:0} worst frame {worst * 1000:0}ms units {g.World.S.Units.Count} tick {g.World.S.Tick} draws {RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame)} tris {RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalPrimitivesInFrame)}");
        if (s != null) { var sim = s.Player?.Sim; var h = s.Player?.History; GD.Print(sim == null ? $"AUTORUN FAIL not started: {s.Error}" : $"AUTORUN {scene} tick {sim.Tick} units {sim.Units.Count} commands {h.Turns.Sum(x => x.cmds.Count)} chat [{string.Join(" | ", chat)}] at800 {sum800:x8} slot {s.MySlot} token {(s as ClientSession)?.Token} ai {(s.MySlot >= 0 && s.Player != null ? (sim.Players[s.MySlot].Ai != null).ToString() : "-")} error {s.Error}" + (bugTick < 0 ? "" : $" bug window open {BugReports.IsOpen} since tick {bugTick}, tree paused {GetTree().Paused}")); s.Close(); }
        GetTree().Quit();
    }
    readonly List<string> chat = new(); uint sum800; bool readied, started; double issue; int bugTick = -1;
    void Net(double dt)
    {
        s.OnChat ??= (w, x) => chat.Add(x); if (g == null) s.Update(dt);
        if (s is HostSession h && !s.Started && s.Lobby.Slots.Count > 1 && !s.Lobby.Slots[1].Open && h.WhyNotStart() == null) h.Start(99);
        if (s is ClientSession c && c.Welcomed && !readied && c.Lobby.Slots.Count > 1) { readied = true; c.SetMySlot(c.Lobby.Slots[c.MySlot].Tribe, 1, true); }
        if (!s.Started) return; if (!started) { started = true; if (DisplayServer.GetName() != "headless") { g = M.StartGame(s); g.Automated = true; } }
        var sim = s.Player.Sim; if (sim.Tick >= 800 && sum800 == 0) sum800 = SumAt(800);
        if (Args.ContainsKey("bug") && sim.Tick > 300 && !BugReports.IsOpen && s.MySlot == 0) { BugReports.Reporter.Call("open"); bugTick = sim.Tick; }
        if ((issue -= dt) > 0) return; issue = .4; var hq = sim.Buildings.FirstOrDefault(b => b.Owner == s.MySlot && b.Kind == BuildingKind.HQ); if (hq == null) return; s.Issue(new Command { Kind = CmdKind.Train, Target = hq.Id, Param = 0 }); s.Issue(new Command { Kind = CmdKind.AttackMove, X = (int)(GD.Randi() % 80000), Y = (int)(GD.Randi() % 80000), Units = sim.Units.Where(u => u.Owner == s.MySlot).Take(2).Select(u => u.Id).ToArray() });
    }
    uint SumAt(int tick) { var h = s.Player.History; var cut = new History { Config = h.Config, Tick = tick }; foreach (var (k, l) in h.Turns) if (k <= tick) cut.Turns.Add((k, l)); var p = new TurnPlayer(cut); while (p.Buffered > 0) p.StepOne(); return p.Sim.Checksum(); }
}
