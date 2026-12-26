using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>In-game interface: resources, selection details, command card, minimap, messages and chat.</summary>
public partial class Hud : Control
{
    public GameScreen G; World W => G.World; Sim S => W.S; Player P => S.Players[Math.Max(0, W.Me)]; Color My => Assets.ColorOf(S, Math.Max(0, W.Me));
    public bool BuildPage;
    Label wood, gold, food, time, status, rates; Button idle; ProgressBar statusBar; HBoxContainer selBox; GridContainer card; VBoxContainer feed; PanelContainer tip; Label tipName, tipCost, tipText; LineEdit chat; public Minimap Map; float slow; string sig = "";
    static readonly Key[] Grid = { Key.Q, Key.W, Key.E, Key.R, Key.A, Key.S, Key.D, Key.F, Key.Z, Key.X, Key.C, Key.V };
    sealed class Act { public string Name, Desc = "", Why; public int Wood, Gold, Food; public Texture2D Icon; public string Glyph; public Action Do; public Func<float> Cooldown; public bool Active; }
    readonly Act[] acts = new Act[12]; readonly List<(Label l, float t)> lines = new(); readonly List<(Button b, Act a)> live = new();
    PanelContainer topBar; Label hpText; ProgressBar hpBar, queueBar; Label queueText;

    public override void _Ready()
    {
        this.Fill(); MouseFilter = MouseFilterEnum.Ignore; Theme = Ui.Theme;
        // --- top bar
        var top = topBar = this.Add(new PanelContainer()); top.Pin(0, 0, 10, 8); var row = top.Add(Ui.H(18));
        Label Res(string glyph, Color c, string help) { var b = row.Add(Ui.H(6)); b.TooltipText = help; b.MouseFilter = MouseFilterEnum.Stop; b.Add(Ui.Text(glyph, 20, c)); return b.Add(Ui.Text("0", 20)); }
        wood = Res("▲ Wood", Ui.Wood, "Chop trees with workers"); gold = Res("◆ Gold", Ui.Gold, "Mine gold with workers"); food = Res("● Food", Ui.Good, "Food used / food cap. Build Farms to raise the cap.");
        idle = row.Add(Ui.Btn("", () => G.Controls.NextIdle(), 0, 15)); idle.TooltipText = "Jump to the next idle worker (F1)";
        var mid = this.Add(new PanelContainer { MouseFilter = MouseFilterEnum.Ignore }); mid.Pin(.5f, 0, 0, 8); var mv = mid.Add(Ui.V(3)); time = mv.Add(Ui.Text("0:00", 20, Ui.Ink, HorizontalAlignment.Center)); status = mv.Add(Ui.Text("", 15, Ui.Gold, HorizontalAlignment.Center)); statusBar = mv.Add(new ProgressBar { CustomMinimumSize = new Vector2(280, 12), ShowPercentage = false, Visible = false });
        var menu = this.Add(Ui.Btn("Menu", () => G.ToggleMenu(), 0, 16)); menu.Pin(1, 0, -10, 8);
        // --- bottom: minimap, selection, commands
        var mp = this.Add(new PanelContainer()); mp.Pin(0, 1, 10, -10); Map = mp.Add(new Minimap { G = G, CustomMinimumSize = new Vector2(232, 232) });
        var sp = this.Add(new PanelContainer { CustomMinimumSize = new Vector2(640, 168) }); sp.Pin(.5f, 1, 0, -10); selBox = sp.Add(Ui.H(16));
        var cp = this.Add(new PanelContainer()); cp.Pin(1, 1, -10, -10); card = cp.Add(new GridContainer { Columns = 4 }); card.AddThemeConstantOverride("h_separation", 6); card.AddThemeConstantOverride("v_separation", 6);
        tip = this.Add(new PanelContainer { Visible = false, MouseFilter = MouseFilterEnum.Ignore }); tip.Pin(1, 1, -10, -286); var tv = tip.Add(Ui.V(3)); tipName = tv.Add(Ui.Text("", 19, Ui.Gold)); tipCost = tv.Add(Ui.Text("", 15)); tipText = tv.Add(Ui.Wrap("", 310, 15, Ui.Dim));
        feed = this.Add(Ui.V(2)); feed.Pin(0, 1, 18, -320); feed.MouseFilter = MouseFilterEnum.Ignore;
        chat = this.Add(new LineEdit { Visible = false, CustomMinimumSize = new Vector2(420, 0), PlaceholderText = "Say something, then press Enter", MaxLength = 200 }); chat.Pin(0, 1, 14, -276);
        chat.TextSubmitted += t => { if (t.Trim() != "") G.Session.Chat(t); chat.Text = ""; chat.Visible = false; chat.ReleaseFocus(); };
        Refresh();
    }
    public bool Typing => chat.Visible;
    public void OpenChat() { if (G.Session is HostSession { Alone: true }) return; chat.Visible = true; chat.GrabFocus(); }
    public override void _Input(InputEvent e) { if (chat.Visible && e is InputEventKey { Pressed: true, Keycode: Key.Escape }) { chat.Visible = false; chat.ReleaseFocus(); GetViewport().SetInputAsHandled(); } }

    public void Say(string text, Color? c = null, float secs = 5)
    {
        if (lines.Count > 0 && lines[^1].l.Text == text) { lines[^1] = (lines[^1].l, secs); return; }      // repeats refresh the line instead of piling up
        var l = feed.Add(Ui.Outlined(Ui.Text(text, 17, c ?? Ui.Ink))); l.MouseFilter = MouseFilterEnum.Ignore; lines.Add((l, secs)); while (lines.Count > 8) { lines[0].l.QueueFree(); lines.RemoveAt(0); }
    }

    public void OnEvent(GameEvent e)
    {
        bool mine = e.Owner == W.Me; var pos = W.ToWorld(e.X, e.Y);
        switch (e.Kind)
        {
            case EventKind.Error: if (mine) Say(e.Text, Ui.Bad, 3); break;
            case EventKind.UnderAttack: if (mine) { Say("Your base is under attack!  (Space to look)", Ui.Bad); G.Controls.LastAlert = pos; Map.Ping(pos, Ui.Bad); } break;
            case EventKind.TechDone: if (mine) Say($"{Data.TechName((Tech)e.A, P.Tribe)} complete", Ui.Good); break;
            case EventKind.CampTaken: Say(mine ? "Camp captured: steady wood and gold" : $"{S.Players[e.Owner].Name} captured a camp", mine ? Ui.Good : Ui.Dim); Map.Ping(pos, Assets.ColorOf(S, e.Owner)); break;
            case EventKind.Wave: Say($"Wave {e.A}: {Data.Tribes[e.B].Name} on the horizon!" + (e.A % 5 == 0 ? "  They brought a champion." : ""), Ui.Gold, 7); break;
            case EventKind.Defeat: Say(mine ? "Your herd has been scattered." : $"{S.Players[e.Owner].Name} has been defeated", Ui.Gold, 8);
                if (mine && !S.Over && S.Players.All(p => p.Defeated || p.Wild || p.Team != W.MyTeam)) { W.Me = -1; W.Selected.Clear(); Refresh(); topBar.Visible = false; Say("The whole map is revealed. Stay and watch, or leave from the menu.", null, 10); }
                break;
            case EventKind.BuildingDone: if (mine) { Say($"{Data.Buildings[e.A].Name} finished"); sig = ""; } break;
        }
    }

    // ------------------------------------------------------------------ selection panel and command card
    public void Refresh() { sig = ""; }
    string Signature()
    {
        var sb = new System.Text.StringBuilder(); sb.Append(BuildPage).Append((int)G.Controls.Aim); foreach (int id in W.Selected) sb.Append(id).Append(',');
        if (G.Controls.MyBuilding() is { } b) { sb.Append(b.Done).Append(b.Queue.Count); foreach (int q in b.Queue) sb.Append(q); }
        sb.Append(P.Techs); for (int i = 0; i < 10; i++) sb.Append(S.HasBuilding(P.Index, (BuildingKind)i) ? '1' : '0'); return sb.ToString();
    }
    void Rebuild()
    {
        Ui.Clear(selBox); Ui.Clear(card); live.Clear(); Array.Clear(acts); hpBar = queueBar = null; hpText = queueText = null; tip.Visible = false;
        var units = W.Selected.Select(S.Get).OfType<Unit>().ToList(); var mine = units.Where(u => u.Owner == W.Me).ToList(); var bld = W.Selected.Select(S.Get).OfType<Building>().FirstOrDefault();
        if (!mine.Any(u => u.Def.Role == Role.Worker)) BuildPage = false;
        if (units.Count == 1) ShowUnit(units[0]); else if (units.Count > 1) ShowGroup(units); else if (bld != null) ShowBuilding(bld); else ShowNothing();
        if (W.Me >= 0) { if (mine.Count > 0) UnitActs(mine); else if (bld != null && bld.Owner == W.Me) BuildingActs(bld); }
        for (int i = 0; i < 12; i++) card.AddChild(MakeButton(i, acts[i]));
    }
    Control Portrait(Texture2D t, float s, Color edge) { var p = new PanelContainer(); p.AddThemeStyleboxOverride("panel", Ui.Box(new Color("2b3d33"), edge, 3, 10, 4)); p.Add(new TextureRect { Texture = t, CustomMinimumSize = new Vector2(s, s), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered }); p.SizeFlagsVertical = SizeFlags.ShrinkCenter; return p; }
    void Health(VBoxContainer v) { var r = v.Add(Ui.H(8)); hpBar = r.Add(new ProgressBar { CustomMinimumSize = new Vector2(190, 18), ShowPercentage = false }); hpBar.AddThemeStyleboxOverride("fill", Ui.Box(new Color("57b94c"), Colors.Black, 0, 5, 0)); hpText = r.Add(Ui.Text("", 15)); }

    void ShowNothing() { var v = selBox.Add(Ui.V(6)); v.SizeFlagsVertical = SizeFlags.ShrinkCenter; if (W.Me < 0) { v.Add(Ui.Text("Watching", 20, Ui.Gold)); return; } var d = P.Def; v.Add(Ui.Text($"{d.Name}: {d.Trait}", 20, Ui.Gold)); v.Add(Ui.Wrap(d.TraitDesc, 590, 16, Ui.Dim)); v.Add(Ui.Wrap("F1 idle worker · F3 whole army · F2 report a bug · Ctrl+1–9 set group · Space last alert · Home town hall · wheel zoom · Ctrl+wheel rotate", 590, 14, new Color(Ui.Dim, .75f))); }
    void ShowUnit(Unit u)
    {
        var d = u.Def; selBox.Add(Portrait(Icons.I.Unit(d, Assets.ColorOf(S, u.Owner)), 124, Assets.ColorOf(S, u.Owner))); var v = selBox.Add(Ui.V(5)); v.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        v.Add(Ui.Text(d.Name + (u.Rank > 0 ? "  " + new string('★', u.Rank) : ""), 21, Ui.Gold)); Health(v);
        string s = d.Atk > 0 ? $"Damage {S.AttackOf(u, null) / 10f:0.#}   Every {d.Cooldown / 20f:0.##}s   Range {(d.ProjSpeed > 0 ? (S.RangeOf(u) / 1024f).ToString("0.#") : "melee")}   " : ""; v.Add(Ui.Text($"{s}Armour {S.ArmorOf(u)}   Kills {u.Kills}", 15)); v.Add(Ui.Wrap(d.Desc + (u.Owner != W.Me ? $"  ({S.Players[u.Owner].Name})" : ""), 440, 15, Ui.Dim));
    }
    void ShowGroup(List<Unit> l)
    {
        var f = selBox.Add(new HFlowContainer { CustomMinimumSize = new Vector2(610, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter }); f.AddThemeConstantOverride("h_separation", 8);
        foreach (var g in l.GroupBy(u => u.Def).OrderByDescending(g => g.Key.Value))
        {
            var def = g.Key; var b = f.Add(new Button { CustomMinimumSize = new Vector2(92, 112), Icon = Icons.I.Unit(def, Assets.ColorOf(S, g.First().Owner)), ExpandIcon = true, IconAlignment = HorizontalAlignment.Center, VerticalIconAlignment = VerticalAlignment.Top, Text = $"×{g.Count()}", FocusMode = FocusModeEnum.None, TooltipText = $"{def.Name}: click to select only these, Shift+click to drop them" });
            var ids = g.Select(u => u.Id).ToList(); b.Pressed += () => { if (Input.IsKeyPressed(Key.Shift)) foreach (int i in ids) W.Selected.Remove(i); else { W.Selected.Clear(); foreach (int i in ids) W.Selected.Add(i); } Refresh(); };
        }
    }
    void ShowBuilding(Building b)
    {
        var o = S.Players[b.Owner]; selBox.Add(Portrait(Icons.I.Building(o.Tribe, b.Kind, Assets.ColorOf(S, b.Owner)), 124, Assets.ColorOf(S, b.Owner))); var v = selBox.Add(Ui.V(5)); v.SizeFlagsVertical = SizeFlags.ShrinkCenter; v.Add(Ui.Text(b.Def.Name, 21, Ui.Gold)); Health(v);
        if (b.Owner != W.Me) { v.Add(Ui.Text(o.Name, 16, Ui.Dim)); return; }
        if (!b.Done) { queueText = v.Add(Ui.Text("Under construction", 15)); queueBar = v.Add(new ProgressBar { CustomMinimumSize = new Vector2(300, 14), ShowPercentage = false }); return; }
        if (b.Queue.Count == 0) { v.Add(Ui.Wrap(b.Def.Desc + (b.Def.Trains.Length > 0 ? " Right-click the ground to set where new units gather." : ""), 440, 15, Ui.Dim)); return; }
        queueText = v.Add(Ui.Text("", 15)); queueBar = v.Add(new ProgressBar { CustomMinimumSize = new Vector2(400, 12), ShowPercentage = false }); var r = v.Add(Ui.H(5));
        for (int i = 0; i < b.Queue.Count; i++)
        {
            int k = i, q = b.Queue[i]; var bt = r.Add(new Button { CustomMinimumSize = new Vector2(48, 48), FocusMode = FocusModeEnum.None, TooltipText = "Click to cancel and refund" }); if (q >= 0) { bt.Icon = Icons.I.Unit(Data.Unit(P.Tribe, (Role)q), My); bt.ExpandIcon = true; } else { bt.Text = Glyph((Tech)~q); bt.AddThemeFontSizeOverride("font_size", 20); }
            foreach (string st in new[] { "normal", "hover", "pressed" }) bt.AddThemeStyleboxOverride(st, Ui.Box(new Color("2d4034"), st == "hover" ? Ui.Bad : new Color("55694f"), 2, 7, 2)); bt.Pressed += () => G.Controls.Send(CmdKind.CancelQueue, target: b.Id, param: k);
        }
    }

    static string Glyph(Tech t) => t switch { Tech.Gathering => "🧺", Tech.Weapons1 => "⚔", Tech.Weapons2 => "⚔⚔", Tech.Armor1 => "🛡", Tech.Armor2 => "🛡🛡", Tech.Ballistics => "🏹", Tech.UnlockHeavy => "🐏", Tech.UnlockSiege => "💥", _ => "✦" };
    void UnitActs(List<Unit> l)
    {
        var c = G.Controls; var P = this.P;
        if (BuildPage)
        {
            int i = 0; foreach (var d in Data.Buildings) { if (d.Kind == BuildingKind.HQ) continue; var k = d.Kind; acts[i] = new Act { Name = d.Name, Desc = d.Desc + (k == BuildingKind.Wall ? " Drag to draw a line." : ""), Wood = d.Wood, Gold = d.Gold, Icon = Icons.I.Building(P.Tribe, k, My), Why = d.Requires is { } r && !S.HasBuilding(P.Index, r) ? "Requires " + Data.Building(r).Name : null, Do = () => c.StartPlacing(k), Active = c.Aim == Aim.Place && c.Placing == k }; i++; }
            acts[11] = new Act { Name = "Back", Desc = "Return to orders.", Glyph = "↩", Do = () => { BuildPage = false; c.Cancel(); } }; return;
        }
        if (l.Any(u => u.Def.Role == Role.Worker)) acts[0] = new Act { Name = "Build", Desc = "Choose a building for these workers to construct.", Glyph = "🔨", Do = () => { BuildPage = true; Refresh(); } };
        var hero = l.FirstOrDefault(u => u.Def.Ability != null); if (hero != null) acts[1] = new Act { Name = hero.Def.Ability.Name, Desc = hero.Def.Ability.Desc + $" Recharges in {hero.Def.Ability.CooldownTicks / 20}s.", Glyph = "⚡", Do = () => c.Send(CmdKind.Ability, units: l.Where(u => u.Def.Ability != null && S.Tick >= u.AbilityReady).Select(u => u.Id).ToArray()), Cooldown = () => { var h = c.Mine().Where(u => u.Def.Ability != null).ToList(); return h.Count == 0 ? 0 : h.Min(u => Mathf.Clamp((u.AbilityReady - S.Tick) / (float)u.Def.Ability.CooldownTicks, 0, 1)); } };
        void Aimed(int slot, string n, string g, string d, Aim a) => acts[slot] = new Act { Name = n, Glyph = g, Desc = d, Active = c.Aim == a, Do = () => { c.Cancel(); c.Aim = a; Refresh(); } };
        Aimed(4, "Attack-move", "⚔", "March to a spot and fight anything on the way. Click a target to attack it.", Aim.AttackMove); acts[5] = new Act { Name = "Stop", Glyph = "✋", Desc = "Drop all orders.", Do = () => c.Send(CmdKind.Stop, units: c.Mine().Select(u => u.Id).ToArray()) }; acts[6] = new Act { Name = "Hold ground", Glyph = "⚓", Desc = "Stand still and only fight what comes within reach.", Do = () => c.Send(CmdKind.Hold, units: c.Mine().Select(u => u.Id).ToArray()) }; Aimed(7, "Patrol", "🔁", "Walk back and forth, fighting anything in sight.", Aim.Patrol); Aimed(8, "Move", "➤", "Walk somewhere without stopping to fight. Same as right-click.", Aim.Move);
    }
    void BuildingActs(Building b)
    {
        var c = G.Controls; int id = b.Id; if (!b.Done) { acts[11] = new Act { Name = "Cancel construction", Glyph = "✖", Desc = "Tear it down and get 75% of the cost back.", Do = () => c.Send(CmdKind.CancelQueue, target: id) }; return; }
        int i = 0; foreach (var r in b.Def.Trains)
        {
            var d = Data.Unit(P.Tribe, r); string why = r == Role.Heavy && !P.Has(Tech.UnlockHeavy) ? "Requires Heavy Training (Academy)" : r == Role.Siege && !P.Has(Tech.UnlockSiege) ? "Requires Siegecraft (Academy)" : null;
            acts[i++] = new Act { Name = (d.Batch > 1 ? $"{d.Batch} × " : "") + d.Name, Desc = d.Desc + Strong(d), Wood = d.Wood, Gold = d.Gold, Food = d.Food * d.Batch, Icon = Icons.I.Unit(d, My), Why = why, Do = () => { for (int n = 0; n < (Input.IsKeyPressed(Key.Shift) ? 5 : 1); n++) c.Send(CmdKind.Train, target: id, param: (int)r, queue: false); } };
        }
        if (b.Kind == BuildingKind.Academy)
            foreach (var t in Data.Techs) { if (P.Has(t.Tech)) continue; var k = t.Tech; string why = t.Requires is { } q && !P.Has(q) ? "Requires " + Data.GetTech(q).Name : S.Researching(P.Index, k) ? "In progress" : null; acts[i++] = new Act { Name = Data.TechName(k, P.Tribe), Desc = Data.TechDesc(k, P.Tribe), Wood = t.Wood, Gold = t.Gold, Glyph = Glyph(k), Why = why, Do = () => c.Send(CmdKind.Research, target: id, param: (int)k) }; if (i >= 12) break; }
    }
    static string Strong(UnitDef d) { var g = new List<string>(); string[] n = { "workers", "infantry", "ranged", "heavies", "siege", "support", "buildings" }; for (int i = 0; i < 7; i++) if (d.BonusPct[i] > 0) g.Add($"+{d.BonusPct[i]}% vs {n[i]}"); return g.Count > 0 ? "\n" + string.Join(", ", g) : ""; }

    Button MakeButton(int slot, Act a)
    {
        var b = new Button { CustomMinimumSize = new Vector2(76, 76), FocusMode = FocusModeEnum.None, Disabled = a == null }; foreach (string s in new[] { "normal", "hover", "pressed", "disabled" }) b.AddThemeStyleboxOverride(s, Ui.Box(a == null ? new Color(.08f, .11f, .09f, .6f) : new Color(s == "hover" ? "3d5744" : "2d4034"), a == null ? new Color("2a362e") : a.Active || s == "hover" ? Ui.Gold : new Color("55694f"), 2, 9, 3));
        if (a == null) return b;
        if (a.Icon != null) { b.Icon = a.Icon; b.ExpandIcon = true; b.IconAlignment = HorizontalAlignment.Center; } else { b.Text = a.Glyph; b.AddThemeFontSizeOverride("font_size", 30); }
        var k = b.Add(Ui.Outlined(Ui.Text(Grid[slot].ToString(), 14, Ui.Gold), 5)); k.Position = new Vector2(5, 1); k.MouseFilter = MouseFilterEnum.Ignore;
        b.Pressed += () => Run(slot); b.MouseEntered += () => ShowTip(a); b.MouseExited += () => tip.Visible = false; live.Add((b, a)); return b;
    }
    void ShowTip(Act a) { tipName.Text = a.Name; var c = new List<string>(); if (a.Wood > 0) c.Add($"{a.Wood} wood"); if (a.Gold > 0) c.Add($"{a.Gold} gold"); if (a.Food > 0) c.Add($"{a.Food} food"); if (a.Why != null) c.Add(a.Why); tipCost.Text = string.Join("   ", c); tipCost.Visible = c.Count > 0; tipCost.AddThemeColorOverride("font_color", a.Why != null || P.Wood < a.Wood || P.Gold < a.Gold ? Ui.Bad : Ui.Good); tipText.Text = a.Desc; tip.ResetSize(); tip.Visible = true; }
    void Run(int slot) { var a = acts[slot]; if (a == null) return; if (a.Why != null) { Say(a.Why, Ui.Bad, 3); Audio.I?.Ui("error"); return; } Audio.I?.Ui("click", -10); a.Do(); }
    public void Hotkey(Key k) { int i = Array.IndexOf(Grid, k); if (i >= 0) { if (sig != Signature()) { sig = Signature(); Rebuild(); } Run(i); } }

    public override void _Process(double delta)
    {
        float dt = (float)delta; for (int i = lines.Count - 1; i >= 0; i--) { var (l, t) = lines[i]; t -= dt; if (t <= 0) { l.QueueFree(); lines.RemoveAt(i); } else { l.Modulate = new Color(1, 1, 1, Mathf.Min(1, t)); lines[i] = (l, t); } }
        string s = Signature(); if (s != sig) { sig = s; Rebuild(); }
        if ((slow -= dt) > 0) return; slow = .1f;
        wood.Text = P.Wood.ToString(); gold.Text = P.Gold.ToString(); food.Text = $"{P.Food}/{P.FoodCap}"; food.AddThemeColorOverride("font_color", P.Food >= P.FoodCap - 3 ? Ui.Bad : Ui.Ink); time.Text = Ui.Clock(S.Tick);
        int id = S.Units.Count(u => u.Owner == W.Me && u.Def.Role == Role.Worker && u.Order.Kind == OrderKind.None); idle.Text = $"{id} idle"; idle.Visible = id > 0;
        Status();
        foreach (var (b, a) in live) { bool poor = P.Wood < a.Wood || P.Gold < a.Gold; float cd = a.Cooldown?.Invoke() ?? 0; b.Modulate = a.Why != null ? new Color(.45f, .45f, .45f) : cd > 0 ? new Color(.5f, .5f, .6f) : poor ? new Color(1, .62f, .58f) : Colors.White; }
        if (W.Selected.Count != 1 || S.Get(W.Selected.First()) is not { } e || hpBar == null) return;
        hpBar.MaxValue = e.MaxHp; hpBar.Value = e.Hp; hpText.Text = $"{e.Hp / 10} / {e.MaxHp / 10}";
        if (e is not Building q || queueBar == null) return;
        if (!q.Done) { queueBar.MaxValue = q.Def.BuildTicks; queueBar.Value = q.Progress; queueText.Text = $"Under construction  {100 * q.Progress / Math.Max(1, q.Def.BuildTicks)}%"; return; }
        if (q.Queue.Count == 0) return; int it = q.Queue[0]; int total = it < 0 ? Data.GetTech((Tech)~it).Ticks : S.TrainTicksOf(P, Data.Unit(P.Tribe, (Role)it)); queueBar.MaxValue = total; queueBar.Value = q.QueueProgress; bool stuck = it >= 0 && q.QueueProgress == 0 && P.Food >= P.FoodCap - Data.Unit(P.Tribe, (Role)it).Food;
        queueText.Text = stuck ? "Waiting for food: build another Farm" : (it < 0 ? "Researching " + Data.TechName((Tech)~it, P.Tribe) : "Training " + Data.Unit(P.Tribe, (Role)it).Name) + $"   {(total - q.QueueProgress) / 20 + 1}s"; queueText.AddThemeColorOverride("font_color", stuck ? Ui.Bad : Ui.Ink);
    }
    void Status()
    {
        statusBar.Visible = false; status.Visible = true;
        switch (S.Config.Mode)
        {
            case GameMode.KingOfTheHill:
                if (S.Tick < Sim.KothOpenTick) { status.Text = $"The hill opens in {Ui.Clock(Sim.KothOpenTick - S.Tick + 19)}"; break; }
                var lead = S.Players.Where(p => !p.Wild).OrderByDescending(p => p.KothTicks).First(); statusBar.Visible = true; statusBar.MaxValue = Sim.KothWinTicks; statusBar.Value = lead.KothTicks;
                string who = S.KothContested ? "Hill contested" : S.KothHolder < 0 ? "Hill is empty" : S.KothHolder == W.MyTeam ? "You hold the hill" : $"{S.Players.First(p => p.Team == S.KothHolder).Name} holds the hill"; int left = Math.Max(0, Sim.KothWinTicks - lead.KothTicks); status.Text = $"{who}  ·  {(lead.Team == W.MyTeam ? "you need" : lead.Name + " needs")} {Ui.Clock(left)}"; break;
            case GameMode.Survival: status.Text = S.Wave == 0 ? $"First wave in {Ui.Clock(Math.Max(0, S.NextWaveTick - S.Tick))}" : $"Wave {S.Wave}  ·  next in {Ui.Clock(Math.Max(0, S.NextWaveTick - S.Tick))}"; break;
            default: status.Text = "Destroy the enemy Town Hall"; status.Visible = S.Tick < 1200; break;
        }
    }
}

public partial class Minimap : Control
{
    public GameScreen G; World W => G.World; Sim S => W.S; Image img; ImageTexture tex; float t; bool drag; readonly List<(Vector3 p, Color c, float t)> pings = new();
    public void Ping(Vector3 p, Color c) => pings.Add((p, c, 3));
    public override void _Ready() { MouseFilter = MouseFilterEnum.Stop; img = Image.CreateEmpty(S.Map.W, S.Map.H, false, Image.Format.Rgb8); tex = ImageTexture.CreateFromImage(img); }
    public override void _Process(double delta)
    {
        QueueRedraw(); for (int i = pings.Count - 1; i >= 0; i--) { var (p, c, q) = pings[i]; if ((q -= (float)delta) < 0) pings.RemoveAt(i); else pings[i] = (p, c, q); }
        if ((t -= (float)delta) > 0) return; t = .2f; int w = S.Map.W, h = S.Map.H; var d = new byte[w * h * 3]; var v = W.Me < 0 ? null : S.Vis[W.MyTeam];
        void Px(int i, Color c, float f = 1) { d[i * 3] = (byte)(Mathf.Min(1, c.R * f) * 255); d[i * 3 + 1] = (byte)(Mathf.Min(1, c.G * f) * 255); d[i * 3 + 2] = (byte)(Mathf.Min(1, c.B * f) * 255); }
        for (int i = 0; i < w * h; i++) { float f = v == null || v[i] == 2 ? 1 : v[i] == 1 ? .55f : .08f; Px(i, S.Map.T[i] switch { Terrain.Water => new Color("2f7f9c"), Terrain.Forest => new Color("2f6132"), Terrain.Gold => new Color("f2c130"), Terrain.Rock => new Color("8b8980"), _ => new Color("6e9a48") }, f); }
        foreach (var b in S.Buildings) { if (W.Side(b.Owner) == 2 && !W.Sees(b.X, b.Y)) continue; for (int y = 0; y < b.Def.H; y++) for (int x = 0; x < b.Def.W; x++) Px(S.Map.Idx(b.TX + x, b.TY + y), Assets.ColorOf(S, b.Owner), 1.1f); }
        foreach (var u in S.Units) { if (!W.Sees(u.X, u.Y)) continue; var c = W.Selected.Contains(u.Id) ? Colors.White : Assets.ColorOf(S, u.Owner).Lightened(.25f); int x = u.X >> 10, y = u.Y >> 10; Px(S.Map.Idx(x, y), c); if (u.Def.Role != Role.Worker && x + 1 < w) Px(S.Map.Idx(x + 1, y), c); }
        img.SetData(w, h, false, Image.Format.Rgb8, d); tex.Update(img);
    }
    Vector2 ToMap(Vector3 p) => new(p.X / S.Map.W * Size.X, p.Z / S.Map.H * Size.Y);
    public override void _Draw()
    {
        DrawTextureRect(tex, new Rect2(Vector2.Zero, Size), false);
        foreach (var c in S.Map.Camps) { if (W.Me >= 0 && S.Vis[W.MyTeam][S.Map.Idx(c.X, c.Y)] == 0) continue; DrawArc(ToMap(new Vector3(c.X, 0, c.Y)), 5, 0, 6.3f, 14, c.Owner >= 0 ? Assets.ColorOf(S, c.Owner) : new Color("e8e0c8"), 2); }
        if (S.Config.Mode == GameMode.KingOfTheHill) DrawArc(Size / 2, 9, 0, 6.3f, 20, Ui.Gold, 2.5f);
        foreach (var (p, c, q) in pings) DrawArc(ToMap(p), 4 + q % 1 * 14, 0, 6.3f, 20, c, 2.5f);
        var s = GetViewportRect().Size; var pts = new[] { Vector2.Zero, new Vector2(s.X, 0), s, new Vector2(0, s.Y) }.Select(q => ToMap(W.Cam.Pick(q)).Clamp(Vector2.Zero, Size)).ToArray(); for (int i = 0; i < 4; i++) DrawLine(pts[i], pts[(i + 1) % 4], new Color(1, 1, 1, .85f), 1.5f);
    }
    public override void _GuiInput(InputEvent e)
    {
        Vector3 At(Vector2 p) => W.Ground(Mathf.Clamp(p.X / Size.X, 0, 1) * S.Map.W, Mathf.Clamp(p.Y / Size.Y, 0, 1) * S.Map.H);
        if (e is InputEventMouseButton m)
        {
            if (m.ButtonIndex == MouseButton.Left) { if (m.Pressed && G.Controls.Aim is Aim.AttackMove or Aim.Move or Aim.Patrol) { G.Controls.Order(At(m.Position)); G.Controls.Cancel(); } else { drag = m.Pressed; if (drag) W.Cam.JumpTo(At(m.Position)); } }
            else if (m.ButtonIndex == MouseButton.Right && m.Pressed) { var p = At(m.Position); var ids = G.Controls.Mine().Select(u => u.Id).ToArray(); if (ids.Length > 0) G.Controls.Send(CmdKind.Move, (int)(p.X * 1024), (int)(p.Z * 1024), units: ids); else if (G.Controls.MyBuilding() is { } b) G.Controls.Send(CmdKind.Rally, (int)(p.X * 1024), (int)(p.Z * 1024), b.Id); }
            AcceptEvent();
        }
        else if (e is InputEventMouseMotion mm && drag) W.Cam.JumpTo(At(mm.Position));
    }
}
