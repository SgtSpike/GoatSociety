using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GoatSociety.Sim;

namespace Herd;

public enum Aim { None, AttackMove, Move, Patrol, Place }

/// <summary>Turns mouse and keyboard input into selections and commands.</summary>
public partial class Controls : Control
{
    public GameScreen G; World W => G.World; Sim S => W.S; HashSet<int> Sel => W.Selected;
    public Aim Aim; public BuildingKind Placing; MeshInstance3D ghost; ShaderMaterial ghostMat;
    Vector2 dragFrom; bool dragging, panning; ulong lastClick, lastGroupTap; int lastGroup = -1, idleIndex; Vector2 lastClickPos; ulong deleteArmed;
    readonly int[][] groups = new int[10][]; public Vector3 LastAlert; Vector2I? wallFrom;
    readonly List<MeshInstance3D> wallGhosts = new();

    public override void _Ready() { this.Fill(); MouseFilter = MouseFilterEnum.Ignore; ghostMat = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/ghost.gdshader") }; }

    public List<Unit> Mine() => S.Units.Where(u => u.Owner == W.Me && Sel.Contains(u.Id)).ToList();
    public Building MyBuilding() => Sel.Count == 1 && S.BuildingById(Sel.First()) is { } b && b.Owner == W.Me ? b : null;
    int[] Ids(Func<Unit, bool> f = null) => Mine().Where(u => f == null || f(u)).Select(u => u.Id).ToArray();
    static bool Shift => Input.IsKeyPressed(Key.Shift); static bool Ctrl => Input.IsKeyPressed(Key.Ctrl);

    public void Send(CmdKind k, int x = 0, int y = 0, int target = 0, int param = 0, int[] units = null, bool? queue = null) { if (!S.Over) G.Session.Issue(new Command { Kind = k, X = x, Y = y, Target = target, Param = param, Units = units ?? Array.Empty<int>(), Queue = queue ?? Shift }); }
    (int x, int y) SimPos(Vector3 p) => ((int)(p.X * 1024), (int)(p.Z * 1024));

    // ------------------------------------------------------------------ picking
    Unit UnitAt(Vector2 at)
    {
        Unit best = null; float bd = 1; var cam = W.Cam.Cam;
        foreach (var u in S.Units)
        {
            if (!W.Sees(u.X, u.Y) && W.Side(u.Owner) == 2) continue;
            var p = W.UnitPos(u) + Vector3.Up * World.UnitHeight(u) * .45f; if (cam.IsPositionBehind(p)) continue;
            var c = cam.UnprojectPosition(p); float r = c.DistanceTo(cam.UnprojectPosition(p + cam.GlobalBasis.X * (u.Def.Radius / 1024f * 1.25f + .08f))); float d = c.DistanceTo(at) / Mathf.Max(r, 9);
            if (d < bd) { bd = d; best = u; }
        }
        return best;
    }
    Building BuildingAt(Vector2 at)
    {
        var o = W.Cam.Cam.ProjectRayOrigin(at); var d = W.Cam.Cam.ProjectRayNormal(at); if (d.Y > -.01f) return null;
        for (float y = 2.2f; y >= 0; y -= .2f)
        {
            var p = o + d * ((y - o.Y) / d.Y); int x = Mathf.FloorToInt(p.X), z = Mathf.FloorToInt(p.Z); if (!S.Map.In(x, z)) continue;
            if (S.BuildingById(S.Map.Occ[S.Map.Idx(x, z)]) is { } b && (y < .1f || y < b.Def.W * .55f || b.Kind == BuildingKind.Tower) && (W.Side(b.Owner) < 2 || S.Vis[W.MyTeam < 0 ? 0 : W.MyTeam][S.Map.Idx(x, z)] > 0)) return b;
        }
        return null;
    }
    int NodeAt(Vector2 at)
    {
        var o = W.Cam.Cam.ProjectRayOrigin(at); var d = W.Cam.Cam.ProjectRayNormal(at); if (d.Y > -.01f) return -1;
        foreach (float y in new[] { .9f, .45f, 0f }) { var p = o + d * ((y - o.Y) / d.Y); int x = Mathf.FloorToInt(p.X), z = Mathf.FloorToInt(p.Z); if (S.Map.In(x, z) && S.Map.Amount[S.Map.Idx(x, z)] > 0 && (W.Me < 0 || S.Vis[W.MyTeam][S.Map.Idx(x, z)] > 0)) return S.Map.Idx(x, z); }
        return -1;
    }

    // ------------------------------------------------------------------ mouse
    public override void _UnhandledInput(InputEvent e)
    {
        if (G.Blocked) return;
        switch (e)
        {
            case InputEventMouseButton mb: Mouse(mb); break;
            case InputEventMouseMotion mm when panning: W.Cam.Pan(-mm.Relative * W.Cam.Zoom * .0016f); break;
            case InputEventKey { Pressed: true } k: Keys(k); GetViewport().SetInputAsHandled(); break;
        }
    }
    void Mouse(InputEventMouseButton m)
    {
        var at = m.Position;
        if (m.ButtonIndex == MouseButton.Middle) { panning = m.Pressed; return; }
        if (m.Pressed && m.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            if (!m.Pressed) return; int s = m.ButtonIndex == MouseButton.WheelUp ? -1 : 1;
            if (Ctrl) { W.Cam.Yaw += s * .12f; return; }
            var before = W.Cam.Pick(at); float z = W.Cam.Zoom; W.Cam.Zoom = Mathf.Clamp(z * (1 + s * .11f), 9, 46); if (s < 0) { W.Cam.Focus = W.Cam.Focus.Lerp(before, 1 - W.Cam.Zoom / z); W.Cam.Clamp(); }
            return;
        }
        if (m.ButtonIndex == MouseButton.Left)
        {
            if (m.Pressed)
            {
                if (Aim == Aim.Place) { if (Placing == BuildingKind.Wall) wallFrom = PlaceTile(at); else TryPlace(PlaceTile(at)); return; }
                if (Aim != Aim.None) { Target(at); return; }
                dragging = true; dragFrom = at;
            }
            else
            {
                if (wallFrom is { } wf) { foreach (var t in Line(wf, PlaceTile(at))) TryPlace(t, true); wallFrom = null; if (!Shift) Cancel(); return; }
                if (!dragging) return; dragging = false; QueueRedraw(); if (at.DistanceTo(dragFrom) < 7) Click(at); else BoxSelect(new Rect2(dragFrom, at - dragFrom).Abs());
            }
        }
        if (m.ButtonIndex == MouseButton.Right && m.Pressed) { if (Aim != Aim.None) Cancel(); else Context(at); }
    }
    void Click(Vector2 at)
    {
        ulong now = Time.GetTicksMsec(); bool twice = now - lastClick < 320 && at.DistanceTo(lastClickPos) < 12; lastClick = now; lastClickPos = at;
        var u = UnitAt(at); Entity e = u; e ??= BuildingAt(at);
        if (e == null) { if (!Shift) Sel.Clear(); G.Hud.Refresh(); return; }
        if (u != null && u.Owner == W.Me && (twice || Ctrl))
        {
            if (!Shift) Sel.Clear(); var view = GetViewportRect().Grow(-10);
            foreach (var o in S.Units) if (o.Owner == W.Me && o.Def == u.Def && view.HasPoint(W.Cam.Cam.UnprojectPosition(W.UnitPos(o)))) Sel.Add(o.Id);
        }
        else if (Shift && e.Owner == W.Me && e is Unit) { DropOthers(); if (!Sel.Remove(e.Id)) Sel.Add(e.Id); }
        else { Sel.Clear(); Sel.Add(e.Id); if (e is Unit su && su.Owner == W.Me) Audio.I?.At(Assets.TribeKeys[(int)su.Def.Tribe], W.UnitPos(su), 3, -11); }
        G.Hud.Refresh();
    }
    void DropOthers() => Sel.RemoveWhere(i => S.Get(i) is not Unit u || u.Owner != W.Me);
    void BoxSelect(Rect2 r)
    {
        if (!Shift) Sel.Clear(); else DropOthers();
        var hit = S.Units.Where(u => u.Owner == W.Me && r.HasPoint(W.Cam.Cam.UnprojectPosition(W.UnitPos(u) + Vector3.Up * .4f))).ToList();
        if (hit.Any(u => u.Def.Role != Role.Worker)) hit.RemoveAll(u => u.Def.Role == Role.Worker);      // fighters win over workers in a mixed box
        foreach (var u in hit) Sel.Add(u.Id);
        if (hit.Count > 0) Audio.I?.At(Assets.TribeKeys[(int)hit[0].Def.Tribe], W.UnitPos(hit[0]), 3, -11);
        else foreach (var b in S.Buildings) if (b.Owner == W.Me && Sel.Count == 0 && r.HasPoint(W.Cam.Cam.UnprojectPosition(W.ToWorld(b.X, b.Y)))) Sel.Add(b.Id);
        G.Hud.Refresh();
    }
    void Mark(Vector3 p, Color c) => G.Pings.Add((p, c, .5f));

    void Context(Vector2 at)
    {
        var p = W.Cam.Pick(at); var (x, y) = SimPos(p);
        if (MyBuilding() is { } mb) { if (mb.Def.Trains.Length > 0) { int n = NodeAt(at); if (n >= 0) { x = (n % S.Map.W) * 1024 + 512; y = (n / S.Map.W) * 1024 + 512; } Send(CmdKind.Rally, x, y, mb.Id); Mark(p, Ui.Gold); } return; }
        var units = Ids(); if (units.Length == 0) return;
        Entity e = UnitAt(at); e ??= BuildingAt(at);
        if (e != null && S.Hostile(e.Owner, W.Me)) { Send(CmdKind.Attack, target: e.Id, units: units); Mark(W.ToWorld(e.X, e.Y), new Color(1, .3f, .2f)); return; }
        var workers = Ids(u => u.Def.Role == Role.Worker);
        if (e is Building b && b.Owner == W.Me && workers.Length > 0)
        {
            if (!b.Done || b.Hp < b.MaxHp) { Send(CmdKind.Assist, target: b.Id, units: workers); Mark(W.ToWorld(b.X, b.Y), Ui.Gold); return; }
            if (b.Kind is BuildingKind.HQ or BuildingKind.Mill or BuildingKind.Mine) { Send(CmdKind.ReturnCargo, units: workers); return; }
        }
        int node = NodeAt(at);
        if (node >= 0 && workers.Length > 0) { Send(CmdKind.Gather, target: node, units: workers); Mark(W.Ground(node % S.Map.W + .5f, node / S.Map.W + .5f), Ui.Gold); if (workers.Length == units.Length) return; units = Ids(u => u.Def.Role != Role.Worker); }
        Send(CmdKind.Move, x, y, units: units); Mark(p, new Color(.4f, 1, .45f));
    }
    void Target(Vector2 at) { var p = W.Cam.Pick(at); Order(p, UnitAt(at) as Entity ?? BuildingAt(at)); if (!Shift) Cancel(); }
    /// <summary>Finish an aimed order; also used when clicking the minimap.</summary>
    public void Order(Vector3 p, Entity e = null)
    {
        var (x, y) = SimPos(p); var ids = Ids();
        if (Aim == Aim.AttackMove && e != null && S.Hostile(e.Owner, W.Me)) Send(CmdKind.Attack, target: e.Id, units: ids);
        else Send(Aim switch { Aim.AttackMove => CmdKind.AttackMove, Aim.Patrol => CmdKind.Patrol, _ => CmdKind.Move }, x, y, units: ids);
        Mark(p, Aim == Aim.AttackMove ? new Color(1, .3f, .2f) : new Color(.4f, 1, .45f));
    }
    public void Cancel() { Aim = Aim.None; wallFrom = null; ghost?.QueueFree(); ghost = null; foreach (var g in wallGhosts) g.QueueFree(); wallGhosts.Clear(); G.Hud.Refresh(); }

    // ------------------------------------------------------------------ building placement
    public void StartPlacing(BuildingKind k)
    {
        string why = S.WhyNotBuild(S.Players[W.Me], k); if (why != null) { G.Hud.Say(why, Ui.Bad); Audio.I?.Ui("error"); return; }
        Cancel(); Aim = Aim.Place; Placing = k; ghost = Ghost(k); W.AddChild(ghost);
    }
    MeshInstance3D Ghost(BuildingKind k) => new() { Mesh = Assets.Mesh(Assets.BuildingKey(S.Players[W.Me].Tribe, k)), MaterialOverride = (Material)ghostMat.Duplicate(), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
    Vector2I PlaceTile(Vector2 at) { var p = W.Cam.Pick(at); var d = Data.Building(Placing); return new(Mathf.RoundToInt(p.X - d.W / 2f), Mathf.RoundToInt(p.Z - d.H / 2f)); }
    static IEnumerable<Vector2I> Line(Vector2I a, Vector2I b) { int dx = Math.Sign(b.X - a.X), dy = Math.Sign(b.Y - a.Y); int n = 0; yield return a; while (a.X != b.X && Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y) && n++ < 40) { a.X += dx; yield return a; } while (a.Y != b.Y && n++ < 40) { a.Y += dy; yield return a; } while (a.X != b.X && n++ < 40) { a.X += dx; yield return a; } }
    void TryPlace(Vector2I t, bool batch = false)
    {
        if (!S.CanPlace(W.Me, Placing, t.X, t.Y)) { if (!batch) { G.Hud.Say("Cannot build there", Ui.Bad); Audio.I?.Ui("error"); } return; }
        Send(CmdKind.Place, t.X, t.Y, param: (int)Placing, units: Ids(u => u.Def.Role == Role.Worker), queue: Shift || batch); if (!batch && !Shift) Cancel();
    }
    void ShowGhost(MeshInstance3D g, Vector2I t) { var d = Data.Building(Placing); g.Position = W.Ground(t.X + d.W / 2f, t.Y + d.H / 2f) + Vector3.Up * .03f; ((ShaderMaterial)g.MaterialOverride).SetShaderParameter("tint", S.CanPlace(W.Me, Placing, t.X, t.Y) ? new Color(.4f, 1, .5f, .6f) : new Color(1, .25f, .2f, .6f)); }

    // ------------------------------------------------------------------ keyboard
    void Keys(InputEventKey k)
    {
        var key = k.Keycode; if (k.Echo) return;
        if (key is >= Key.Key0 and <= Key.Key9)
        {
            int g = (int)(key - Key.Key0);
            if (Ctrl) { groups[g] = Sel.ToArray(); G.Hud.Say($"Group {g} set"); return; }
            if (groups[g] == null) return; Sel.Clear(); foreach (int i in groups[g]) if (S.Get(i) != null) Sel.Add(i);
            ulong now = Time.GetTicksMsec(); if (lastGroup == g && now - lastGroupTap < 350) Center(); lastGroup = g; lastGroupTap = now; G.Hud.Refresh(); return;
        }
        switch (key)
        {
            case Key.Escape: if (Aim != Aim.None) Cancel(); else if (G.Hud.BuildPage) { G.Hud.BuildPage = false; G.Hud.Refresh(); } else if (Sel.Count > 0) { Sel.Clear(); G.Hud.Refresh(); } else G.ToggleMenu(); break;
            case Key.F10: G.ToggleMenu(); break;
            case Key.Space: if (LastAlert != Vector3.Zero) W.Cam.JumpTo(LastAlert); else Center(); break;
            case Key.Home: case Key.Backspace: GoHome(); break;
            case Key.F1: case Key.Period: NextIdle(); break;
            case Key.F3: SelectArmy(); break;
            case Key.F5: G.Save("quicksave"); break;
            case Key.Enter: case Key.KpEnter: G.Hud.OpenChat(); break;
            case Key.Delete:
                if (Time.GetTicksMsec() - deleteArmed < 1500) { Send(CmdKind.Delete, target: MyBuilding()?.Id ?? 0, units: Ids()); deleteArmed = 0; }
                else if (Mine().Count > 0 || MyBuilding() != null) { deleteArmed = Time.GetTicksMsec(); G.Hud.Say("Press Delete again to destroy the selection", Ui.Bad); }
                break;
            default: if (!Ctrl) G.Hud.Hotkey(key); break;
        }
    }
    public void GoHome() { var hq = S.Buildings.FirstOrDefault(b => b.Owner == W.Me && b.Kind == BuildingKind.HQ); if (hq != null) { Sel.Clear(); Sel.Add(hq.Id); W.Cam.JumpTo(W.ToWorld(hq.X, hq.Y)); G.Hud.Refresh(); } }
    public void SelectArmy() { Sel.Clear(); foreach (var u in S.Units) if (u.Owner == W.Me && u.Def.Role != Role.Worker) Sel.Add(u.Id); G.Hud.Refresh(); }
    public void NextIdle()
    {
        var idle = S.Units.Where(u => u.Owner == W.Me && u.Def.Role == Role.Worker && u.Order.Kind == OrderKind.None).ToList(); if (idle.Count == 0) { G.Hud.Say("No idle workers"); return; }
        var u = idle[idleIndex++ % idle.Count]; Sel.Clear(); Sel.Add(u.Id); W.Cam.JumpTo(W.UnitPos(u)); G.Hud.Refresh();
    }
    void Center() { var l = Sel.Select(S.Get).Where(e => e != null).ToList(); if (l.Count > 0) W.Cam.JumpTo(W.ToWorld((int)l.Average(e => e.X), (int)l.Average(e => e.Y))); }

    // ------------------------------------------------------------------ per frame
    public override void _Process(double delta)
    {
        float dt = (float)delta; if (Sel.RemoveWhere(i => S.Get(i) == null) > 0) G.Hud.Refresh();
        if (dragging) QueueRedraw();
        for (int i = G.Pings.Count - 1; i >= 0; i--) { var (p, c, t) = G.Pings[i]; t -= dt; if (t <= 0) { G.Pings.RemoveAt(i); continue; } G.Pings[i] = (p, c, t); W.Ring((int)(p.X * 1024), (int)(p.Z * 1024), .2f + t * 1.4f, c, 0); }
        if (G.Blocked) return;
        var at = GetViewport().GetMousePosition(); var size = GetViewportRect().Size; var d = Vector2.Zero;
        if (Input.IsKeyPressed(Key.Left)) d.X--; if (Input.IsKeyPressed(Key.Right)) d.X++; if (Input.IsKeyPressed(Key.Up)) d.Y--; if (Input.IsKeyPressed(Key.Down)) d.Y++;
        if (Settings.EdgeScroll && GetWindow().HasFocus() && !panning && !G.Automated) { if (at.X < 4) d.X--; if (at.X > size.X - 5) d.X++; if (at.Y < 4) d.Y--; if (at.Y > size.Y - 5) d.Y++; }
        if (d != Vector2.Zero) W.Cam.Pan(d.Normalized() * dt * W.Cam.Zoom * 1.25f * Settings.ScrollSpeed);
        if (Aim == Aim.Place && ghost != null)
        {
            var t = PlaceTile(at); ShowGhost(ghost, t); var line = wallFrom is { } f ? Line(f, t).ToList() : new(); while (wallGhosts.Count < line.Count) { var g = Ghost(Placing); W.AddChild(g); wallGhosts.Add(g); }
            for (int i = 0; i < wallGhosts.Count; i++) { wallGhosts[i].Visible = i < line.Count; if (i < line.Count) ShowGhost(wallGhosts[i], line[i]); }
        }
        Input.SetDefaultCursorShape(Aim is Aim.AttackMove or Aim.Patrol or Aim.Move ? Input.CursorShape.Cross : Input.CursorShape.Arrow);
    }
    public override void _Draw() { if (!dragging) return; var at = GetViewport().GetMousePosition(); if (at.DistanceTo(dragFrom) < 7) return; var r = new Rect2(dragFrom, at - dragFrom).Abs(); DrawRect(r, new Color(.4f, 1, .5f, .12f)); DrawRect(r, new Color(.5f, 1, .6f, .9f), false, 2); }
}
