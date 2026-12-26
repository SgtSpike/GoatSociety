using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>Everything outside a match: title, lobby, join, tribes, load and settings.</summary>
public partial class Menus : Control
{
    public Main M; Control body; LanBeacon beacon; Action<double> tick; readonly Random rnd = new();
    public override void _Ready() { this.Fill(); Theme = Ui.Theme; Title(); }
    public override void _Process(double d) => tick?.Invoke(d);
    public override void _ExitTree() { beacon?.Dispose(); }
    void Show(Control c, Action<double> onTick = null) { beacon?.Dispose(); beacon = null; tick = onTick; if (body != null) { RemoveChild(body); body.QueueFree(); } body = c; AddChild(c); }

    /// <summary>A centred panel with a heading and a back button.</summary>
    (Control root, VBoxContainer v) Page(string title, float w, Action back)
    {
        var root = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore }; root.Fill(); var p = root.Add(new PanelContainer { CustomMinimumSize = new Vector2(w, 0) }); var v = p.Add(Ui.V(12)); var top = v.Add(Ui.H(12));
        if (back != null) top.Add(Ui.Btn("‹ Back", back, 0, 16)); var t = top.Add(Ui.Text(title, 28, Ui.Gold)); t.SizeFlagsHorizontal = SizeFlags.ExpandFill; return (root, v);
    }

    public void Title()
    {
        M.Current = null;
        var root = new Control { MouseFilter = MouseFilterEnum.Ignore }; root.Fill(); var v = root.Add(Ui.V(12)); v.Pin(0, .5f, 90, 0); v.CustomMinimumSize = new Vector2(340, 0);
        v.Add(Ui.Outlined(Ui.Text("GOAT SOCIETY", 74, Ui.Gold), 16)); v.Add(Ui.Outlined(Ui.Text("Lead your herd to victory", 22, Ui.Ink), 8)); v.Add(new Control { CustomMinimumSize = new Vector2(0, 18) });
        void B(string s, Action a) { var b = v.Add(Ui.Btn(s, a, 340, 23)); b.SizeFlagsHorizontal = SizeFlags.ShrinkBegin; b.CustomMinimumSize = new Vector2(340, 52); }
        B("Play against AI", () => Lobby(NewHost(null))); B("Multiplayer", Multiplayer); B("Load game", LoadGame); B("Meet the tribes", () => Tribes(0)); B("Settings", () => Show(SettingsPage(Title))); B("Quit", () => GetTree().Quit());
        var ver = root.Add(Ui.Outlined(Ui.Text($"v{ProjectSettings.GetSetting("application/config/version")}  ·  rules {Data.Version}", 14, Ui.Dim))); ver.Pin(0, 1, 16, -10); Show(root);
    }

    HostSession NewHost(ITransport t) { var h = new HostSession(t, Settings.Name, (Tribe)Settings.Tribe); if (t == null) h.AddAi((Tribe)rnd.Next(5), 1, Difficulty.Normal); else h.AddOpen(1); return h; }

    new void Multiplayer()
    {
        M.Current = null;
        var (root, v) = Page("Multiplayer", 640, Title); var nr = v.Add(Ui.H()); nr.Add(Ui.Text("Your name")); var name = nr.Add(new LineEdit { Text = Settings.Name, MaxLength = 20, SizeFlagsHorizontal = SizeFlags.ExpandFill }); name.TextChanged += s => Settings.Name = s.Trim() == "" ? "Goatherd" : s.Trim();
        v.Add(Ui.Btn("Host a game", () => { Settings.Save(); var t = EnetTransport.Host(EnetTransport.Port, out string err); if (t == null) Notice(err, Multiplayer); else Lobby(NewHost(t)); }, 0, 21));
        v.Add(new HSeparator()); v.Add(Ui.Text("Games on your network", 19, Ui.Gold)); var list = v.Add(Ui.V(6)); list.CustomMinimumSize = new Vector2(0, 120); list.Add(Ui.Text("Looking…", 16, Ui.Dim));
        v.Add(new HSeparator()); var r = v.Add(Ui.H()); r.Add(Ui.Text("Or join by address")); var ip = r.Add(new LineEdit { Text = Settings.LastIp, SizeFlagsHorizontal = SizeFlags.ExpandFill }); r.Add(Ui.Btn("Join", () => Join(ip.Text))); ip.TextSubmitted += Join;
        v.Add(Ui.Wrap($"To play over the internet, the host forwards UDP port {EnetTransport.Port} to their PC and shares their public address. A VPN such as Tailscale also works, with no port forwarding.", 600, 15, Ui.Dim));
        Show(root); beacon = new LanBeacon(false);
        tick = d => { if (!beacon.Listen(d)) return; Ui.Clear(list); if (beacon.Games.Count == 0) list.Add(Ui.Text("Looking…", 16, Ui.Dim)); foreach (var g in beacon.Games) { var b = list.Add(Ui.Btn($"{g.Title}   ·   {g.Info}" + (g.SameVersion ? "" : "   ·   different version"), () => Join(g.Ip))); b.Disabled = !g.SameVersion; } };
    }
    public void Join(string address)
    {
        Settings.LastIp = address.Trim(); Settings.Save(); var t = EnetTransport.Join(address, out string err); if (t == null) { Notice(err, Multiplayer); return; }
        var c = new ClientSession(t, Settings.Name, (Tribe)Settings.Tribe, Settings.RejoinIp == Settings.LastIp ? Settings.RejoinToken : 0); var (root, v) = Page("Joining " + Settings.LastIp, 460, () => { c.Close(); Multiplayer(); }); v.Add(Ui.Text("Knocking on the barn door…", 18, Ui.Dim));
        M.Current = c; c.OnStart = () => M.StartGame(c);
        Show(root, d => { c.Update(d); if (c.Error != null) { c.Close(); Notice(c.Error, Multiplayer); } else if (c.Welcomed && c.Lobby.Slots.Count > 0 && !c.Started) { Settings.RejoinToken = c.Token; Settings.RejoinIp = Settings.LastIp; Settings.Save(); Lobby(c); } });
    }
    public void Notice(string text, Action then) { var (root, v) = Page("Hold your horses", 520, null); v.Add(Ui.Wrap(text, 480, 19)); v.Add(Ui.Btn("OK", then)); Show(root); }

    // ------------------------------------------------------------------ lobby, shared by solo, host and client
    static readonly string[] Modes = { "Standard", "King of the Hill", "Survival" }, Diff = { "Easy", "Normal", "Hard" };
    static readonly string[] ModeText = { "Destroy every enemy Town Hall. Lose yours and you are out.", "Hold the hill in the middle for three minutes in total. It opens at 5:00, and only fighters count.", "Stand together against endless waves from the map edge. Every fifth wave brings a champion. How long can you last?" };
    static readonly int[] Sizes = { 80, 112, 144 }; static readonly string[] SizeNames = { "Small", "Medium", "Large" };

    public void Lobby(Session s)
    {
        M.Current = s; var host = s as HostSession; bool solo = host is { Offline: true };
        var (root, v) = Page(solo ? "Play against AI" : host != null ? "Your lobby" : $"{s.Lobby.Slots[0].Name}'s lobby", 1040, () => { s.Close(); if (solo) Title(); else Multiplayer(); });
        var opts = v.Add(Ui.H(12)); var modeText = v.Add(Ui.Wrap("", 1000, 16, Ui.Dim)); v.Add(new HSeparator()); var slots = v.Add(Ui.V(6)); var add = v.Add(Ui.H()); v.Add(new HSeparator()); var trait = v.Add(Ui.Wrap("", 1000, 16)); VBoxContainer log = null; if (!solo) { log = v.Add(Ui.V(1)); log.CustomMinimumSize = new Vector2(0, 96); var line = v.Add(new LineEdit { PlaceholderText = "Chat", MaxLength = 200 }); line.TextSubmitted += t => { if (t.Trim() != "") s.Chat(t); line.Text = ""; }; }
        var bottom = v.Add(Ui.H(12)); var why = bottom.Add(Ui.Text("", 16, Ui.Bad)); why.SizeFlagsHorizontal = SizeFlags.ExpandFill; Button go;
        if (host != null) go = bottom.Add(Ui.Btn("Start", () => { Settings.Tribe = (int)s.Lobby.Slots[0].Tribe; Settings.Save(); host.Start(rnd.Next(1, int.MaxValue)); }, 200, 24)); else go = bottom.Add(Ui.Btn("Ready", () => { var m = s.Lobby.Slots[s.MySlot]; s.SetMySlot(m.Tribe, m.Team, !m.Ready); }, 200, 24));

        void Draw()
        {
            var L = s.Lobby; if (s.MySlot < 0 || s.MySlot >= L.Slots.Count) return; Ui.Clear(opts); Ui.Clear(slots); Ui.Clear(add); int min = Map.MinSize(L.Slots.Count); if (host != null && L.MapSize < min) L.MapSize = 112;
            OptionButton O(string label, string[] items, int sel, Action<int> f) { opts.Add(Ui.Text(label, 16, Ui.Dim)); var o = opts.Add(Ui.Options(items, sel, i => { f(i); host.PushLobby(); }, 150)); o.Disabled = host == null; return o; }
            O("Mode", Modes, (int)L.Mode, i => L.Mode = (GameMode)i); var so = O("Map", SizeNames, Math.Max(0, Array.IndexOf(Sizes, L.MapSize)), i => L.MapSize = Sizes[i]); so.SetItemDisabled(0, min > 80); if (L.Mode == GameMode.Survival) O("Waves", Diff, (int)L.WaveDifficulty, i => L.WaveDifficulty = (Difficulty)i); modeText.Text = ModeText[(int)L.Mode];
            for (int k = 0; k < L.Slots.Count; k++)
            {
                int i = k; var x = L.Slots[i]; var r = slots.Add(Ui.H(12)); r.CustomMinimumSize = new Vector2(0, 50); r.Add(new ColorRect { Color = Assets.TeamColors[i], CustomMinimumSize = new Vector2(12, 0) });
                r.Add(new TextureRect { Texture = x.Open ? null : Icons.I.Unit(Data.Unit(x.Tribe, Role.Heavy), Assets.TeamColors[i]), CustomMinimumSize = new Vector2(50, 50), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered }); var nm = r.Add(Ui.Text(x.Open ? "Waiting for a player…" : x.Name + (i == s.MySlot ? "  (you)" : ""), 19, x.Open ? Ui.Dim : Ui.Ink)); nm.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                bool me = i == s.MySlot, edit = me || host != null && x.Ai; if (!x.Open) { var tr = r.Add(Ui.Options(Data.Tribes.Select(t => t.Name), (int)x.Tribe, t => { if (me) s.SetMySlot((Tribe)t, x.Team, host != null); else host.EditAi(i, (Tribe)t, x.Team, x.Difficulty); }, 130)); tr.Disabled = !edit; }
                if (L.Mode != GameMode.Survival) { var tm = r.Add(Ui.Options(Enumerable.Range(1, 6).Select(n => "Team " + n), x.Team, t => { if (me) s.SetMySlot(x.Tribe, t, host != null); else host.EditAi(i, x.Tribe, t, x.Difficulty); }, 105)); tm.Disabled = !(edit || host != null); }
                if (x.Ai) { var df = r.Add(Ui.Options(Diff, (int)x.Difficulty, d => host.EditAi(i, x.Tribe, x.Team, (Difficulty)d), 105)); df.Disabled = host == null; } else { var st = r.Add(Ui.Text(x.Open ? "" : x.Ready ? "Ready" : "Not ready", 16, x.Ready ? Ui.Good : Ui.Bad)); st.CustomMinimumSize = new Vector2(105, 0); }
                if (host != null) { var rm = r.Add(Ui.Btn("✕", () => host.RemoveSlot(i), 0, 15)); rm.Modulate = i == 0 ? Colors.Transparent : Colors.White; rm.Disabled = i == 0; }
            }
            if (host != null && L.Slots.Count < 6) { int free = Enumerable.Range(0, 6).First(t => t == 5 || L.Slots.All(x => x.Team != t)); add.Add(Ui.Btn("+ AI player", () => host.AddAi((Tribe)rnd.Next(5), free, Difficulty.Normal), 0, 16)); if (!solo) add.Add(Ui.Btn("+ Open slot", () => host.AddOpen(free), 0, 16)); }
            var mine = Data.Tribes[(int)L.Slots[s.MySlot].Tribe]; trait.Text = $"{mine.Name}: {mine.Tagline}. {mine.Trait}: {mine.TraitDesc}" + (L.Mode == GameMode.KingOfTheHill && mine.HillGuardPct > 0 ? $" In this mode they also take {mine.HillGuardPct}% less damage near the hill." : ""); if (host != null) { why.Text = host.WhyNotStart() ?? ""; go.Disabled = why.Text != ""; } else { go.Text = L.Slots[s.MySlot].Ready ? "Not ready" : "Ready"; why.Text = L.Slots[s.MySlot].Ready ? "Waiting for the host to start" : ""; }
        }
        s.OnLobby = Draw; s.OnStart = () => M.StartGame(s); if (log != null) s.OnChat = (who, t) => { log.Add(Ui.Text(who == "" ? t : $"{who}: {t}", 15, who == "" ? Ui.Dim : Ui.Ink)); while (log.GetChildCount() > 5) { var c = log.GetChild(0); log.RemoveChild(c); c.QueueFree(); } };
        Show(root); if (host != null && !solo) beacon = new LanBeacon(true); tick = d => { s.Update(d); if (s.Started) return; if (!solo && host != null) beacon?.Announce(d, s.Lobby); if (s.Error != null) { s.Close(); Notice(s.Error, Multiplayer); } }; Draw();
    }

    // ------------------------------------------------------------------ tribes
    public void Tribes(int i)
    {
        var (root, v) = Page("Meet the tribes", 1120, Title); var tabs = v.Add(Ui.H()); for (int k = 0; k < 5; k++) { int n = k; var b = tabs.Add(Ui.Btn(Data.Tribes[k].Name, () => Tribes(n), 150)); if (k == i) b.AddThemeColorOverride("font_color", Ui.Gold); }
        var t = Data.Tribes[i]; var col = Assets.TeamColors[i]; v.Add(Ui.Text(t.Tagline, 23)); v.Add(Ui.Wrap($"{t.Trait}: {t.TraitDesc}", 1080, 17, Ui.Good)); v.Add(Ui.Wrap($"{t.UniqueName} (Academy): {t.UniqueDesc}", 1080, 16, Ui.Dim)); var g = v.Add(new GridContainer { Columns = 3 }); g.AddThemeConstantOverride("h_separation", 12); g.AddThemeConstantOverride("v_separation", 12);
        for (int r = 0; r < 6; r++)
        {
            var d = Data.Unit((Tribe)i, (Role)r); var h = g.Add(new PanelContainer { CustomMinimumSize = new Vector2(355, 0) }).Add(Ui.H(10)); h.Add(new TextureRect { Texture = Icons.I.Unit(d, col), CustomMinimumSize = new Vector2(104, 104), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered }); var q = h.Add(Ui.V(2));
            q.Add(Ui.Text(d.Name, 19, Ui.Gold)); q.Add(Ui.Text($"{d.Wood} wood  {d.Gold} gold  {d.Food * d.Batch} food" + (d.Batch > 1 ? $"  (×{d.Batch})" : ""), 14, Ui.Dim)); q.Add(Ui.Text($"Health {d.Hp / 10}   Damage {d.Atk / 10}   Armour {d.Armor}", 14)); q.Add(Ui.Wrap(d.Desc + (d.Ability != null ? $" {d.Ability.Name}: {d.Ability.Desc}" : ""), 215, 14));
        }
        Show(root);
    }

    // ------------------------------------------------------------------ saves and settings
    void LoadGame()
    {
        var (root, v) = Page("Load game", 620, Title); var files = System.IO.Directory.Exists(Main.SaveDir) ? new System.IO.DirectoryInfo(Main.SaveDir).GetFiles("*.goat").OrderByDescending(f => f.LastWriteTime).Take(9).ToList() : new(); if (files.Count == 0) v.Add(Ui.Text("No saved games yet. Press F5 during a match to save.", 17, Ui.Dim));
        foreach (var f in files) v.Add(Ui.Btn($"{System.IO.Path.GetFileNameWithoutExtension(f.Name).Split('@')[0]}   ·   {f.LastWriteTime:d MMM, HH:mm}", () => { string e = M.Load(f.FullName); if (e != null) Notice(e, LoadGame); })); Show(root);
    }
    public Control SettingsPage(Action back)
    {
        var (root, v) = Page("Settings", 620, () => { Settings.Save(); back(); });
        void Row(string n, Control c) { var r = v.Add(Ui.H()); var l = r.Add(Ui.Text(n)); l.CustomMinimumSize = new Vector2(230, 0); c.SizeFlagsHorizontal = SizeFlags.ExpandFill; r.Add(c); }
        void Slide(string n, float val, float max, Action<float> f) { var s = new HSlider { MinValue = 0, MaxValue = max, Step = .01, Value = val, CustomMinimumSize = new Vector2(0, 28) }; s.ValueChanged += x => { f((float)x); Settings.Apply(GetViewport()); }; Row(n, s); }
        void Check(string n, bool val, Action<bool> f) { var c = new CheckButton { ButtonPressed = val, FocusMode = FocusModeEnum.None }; c.Toggled += x => { f(x); Settings.Apply(GetViewport()); }; Row(n, c); }
        Slide("Overall volume", Settings.Master, 1, x => Settings.Master = x); Slide("Music", Settings.Music, 1, x => Settings.Music = x); Slide("Effects", Settings.Sfx, 1, x => Settings.Sfx = x); Slide("Camera speed", Settings.ScrollSpeed, 2.5f, x => Settings.ScrollSpeed = Mathf.Max(.2f, x));
        Check("Scroll at screen edges", Settings.EdgeScroll, x => Settings.EdgeScroll = x); Check("Always show health bars", Settings.AlwaysBars, x => Settings.AlwaysBars = x); Check("Fullscreen", Settings.Fullscreen, x => Settings.Fullscreen = x);
        Row("Graphics", Ui.Options(new[] { "Low", "Medium", "High" }, Settings.Quality, i => { Settings.Quality = i; Settings.Apply(GetViewport()); })); v.Add(Ui.Text("Some graphics changes apply from the next match.", 14, Ui.Dim)); return root;
    }
}
