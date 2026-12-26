using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>Plays with real mouse and keyboard events and checks that each does the right thing. Run with: -- --scene=input</summary>
public partial class InputCheck : Node
{
    public Main M; public GameScreen G; public string Shot; public bool Live; int bad; World W => G.World; Sim S => W.S; HashSet<int> Sel => W.Selected;
    async Task Wait(double s) => await ToSignal(GetTree().CreateTimer(s), SceneTreeTimer.SignalName.Timeout);
    void Check(string what, bool ok) { GD.Print($"AUTORUN {(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; }
    void Send(InputEvent e) => Input.ParseInputEvent(e);
    Vector2 Screen(Vector3 p) => W.Cam.Cam.UnprojectPosition(p); Vector2 Tile(float x, float y) => Screen(W.Ground(x, y));
    async Task Mouse(Vector2 at, MouseButton b, bool down) { var t = GetViewport().GetScreenTransform() * at; Send(new InputEventMouseMotion { Position = t, GlobalPosition = t }); await Wait(.05); Send(new InputEventMouseButton { Position = t, GlobalPosition = t, ButtonIndex = b, Pressed = down }); await Wait(.05); }
    async Task Click(Vector2 at, MouseButton b = MouseButton.Left) { await Mouse(at, b, true); await Mouse(at, b, false); await Wait(.35); }
    async Task Press(Key k, bool ctrl = false) { if (ctrl) Send(new InputEventKey { Keycode = Key.Ctrl, PhysicalKeycode = Key.Ctrl, Pressed = true }); foreach (bool d in new[] { true, false }) { Send(new InputEventKey { Keycode = k, PhysicalKeycode = k, Pressed = d, CtrlPressed = ctrl }); await Wait(.06); } if (ctrl) Send(new InputEventKey { Keycode = Key.Ctrl, PhysicalKeycode = Key.Ctrl, Pressed = false }); await Wait(.35); }
    public override async void _Ready()
    {
        try { await Run(); } catch (Exception e) { GD.Print("AUTORUN FAIL " + e); bad++; }
        GD.Print($"AUTORUN input check: {(bad == 0 ? "all passed" : bad + " failed")}"); GetTree().Quit(bad == 0 ? 0 : 1);
    }
    async Task Run()
    {
        await Wait(2.5); if (Live) { await LiveReport(); return; }
        var hq = S.Buildings.First(b => b.Owner == 0); var workers = S.Units.Where(u => u.Owner == 0).ToList(); var pts = workers.Select(u => Screen(W.UnitPos(u))).ToList();
        await Mouse(new Vector2(pts.Min(p => p.X) - 40, pts.Min(p => p.Y) - 50), MouseButton.Left, true); await Mouse(new Vector2(pts.Max(p => p.X) + 40, pts.Max(p => p.Y) + 30), MouseButton.Left, false); await Wait(.2); Check("drag a box over the workers", Sel.Count == workers.Count && workers.Count > 0);
        await Press(Key.Key1, true); await Press(Key.Q); Check("Q opens the build page", G.Hud.BuildPage); await Press(Key.Q); Check("Q picks the Farm", G.Controls.Aim == Aim.Place && G.Controls.Placing == BuildingKind.House);
        int tx = -1, ty = -1; for (int r = 4; r < 9 && tx < 0; r++) for (int x = hq.TX - r; x < hq.TX + 4 + r && tx < 0; x++) { var q = Tile(x + 1, hq.TY + 4 + r - 3); if (S.CanPlace(0, BuildingKind.House, x, hq.TY + r + 1) && q.X > 300 && q.X < 1200 && q.Y < 650) { tx = x; ty = hq.TY + r + 1; } }
        await Click(Tile(tx + 1, ty + 1)); Check("clicking places a Farm where the ghost was", S.Buildings.Any(b => b.Owner == 0 && b.Kind == BuildingKind.House && b.TX == tx && b.TY == ty)); Check("placing ends after one click", G.Controls.Aim == Aim.None);
        await Click(Tile(hq.TX + 2, hq.TY + 2)); Check("clicking selects the Town Hall", Sel.SetEquals(new[] { hq.Id })); await Press(Key.Q); Check("Q trains a worker", hq.Queue.Count == 1); await Click(Tile(hq.TX - 1, hq.TY + 5), MouseButton.Right); Check("right-click sets the rally point", hq.HasRally);
        await Press(Key.Key1); Check("1 recalls the group", Sel.Count == workers.Count);
        int node = -1; float nd = 1e9f; for (int i = 0; i < S.Map.Amount.Length; i++) { if (S.Map.Amount[i] <= 0 || S.Map.T[i] != Terrain.Gold || S.Vis[0][i] < 2) continue; float d = new Vector2(i % S.Map.W - hq.TX, i / S.Map.W - hq.TY).Length(); if (d < nd) { nd = d; node = i; } }
        await Click(Screen(W.Ground(node % S.Map.W + .5f, node / S.Map.W + .5f) + Vector3.Up * .3f), MouseButton.Right); Check("right-click sends workers to gold", workers.Count(u => u.Order.Kind == OrderKind.Gather && S.Map.T[u.Order.Target] == Terrain.Gold) == workers.Count);
        await Press(Key.A); Check("A aims an attack-move", G.Controls.Aim == Aim.AttackMove); await Click(Tile(hq.TX + 2, hq.TY + 7)); Check("clicking confirms the attack-move", workers.All(u => u.Order.Kind is OrderKind.AttackMove or OrderKind.None) && G.Controls.Aim == Aim.None); await Press(Key.S); Check("S stops", workers.All(u => u.Order.Kind == OrderKind.None));
        float z = W.Cam.Zoom; await Mouse(new Vector2(800, 400), MouseButton.WheelDown, true); Check("wheel zooms out", W.Cam.Zoom > z); var f = W.Cam.Focus; Send(new InputEventKey { Keycode = Key.Right, PhysicalKeycode = Key.Right, Pressed = true }); await Wait(.4); Send(new InputEventKey { Keycode = Key.Right, PhysicalKeycode = Key.Right, Pressed = false }); Check("arrow key scrolls", W.Cam.Focus.X > f.X + .5f);
        await Click(G.Hud.Map.GetGlobalRect().GetCenter()); Check("minimap click moves the camera", Math.Abs(W.Cam.Focus.X - S.Map.Cx) < 4 && Math.Abs(W.Cam.Focus.Z - S.Map.Cy) < 4);
        await Press(Key.Escape); if (!G.Session.Paused) await Press(Key.Escape); int t0 = S.Tick; await Wait(.4); Check("Escape opens the menu and pauses", G.Session.Paused && S.Tick - t0 < 3); await Press(Key.Escape); t0 = S.Tick; await Wait(.4); Check("Escape again resumes", !G.Session.Paused && S.Tick > t0);
        await Press(Key.F3); Check("F3 selects the army without opening the bug window", !BugReports.IsOpen);
        await BugReport();
        string path = Path.Combine(Main.SaveDir, "inputcheck@0.goat"); G.Save("inputcheck"); int tick = S.Tick; uint sum = S.Checksum(); string err = M.Load(path); File.Delete(path); G = M.Game; while (G.Session.Player.Buffered > 0 && S.Tick < tick) G.Session.Player.StepOne(); Check($"save and load gives the same game {err}", err == null && S.Tick == tick && S.Checksum() == sum);
    }

    /// <summary>F2 to a delivered report, using a throwaway folder instead of the studio's drive and inbox.</summary>
    async Task BugReport()
    {
        var r = BugReports.Reporter; string dir = ProjectSettings.GlobalizePath("user://bug_check"); if (Directory.Exists(dir)) Directory.Delete(dir, true); Directory.CreateDirectory(dir + "/studio");
        r.Set("studio_root", dir + "/studio"); r.Set("inbox_url", ""); r.Set("waiting_dir", dir + "/waiting"); foreach (var u in S.Units.Where(u => u.Owner == 0).Take(2)) Sel.Add(u.Id);
        await Press(Key.F2); await Wait(.3); int t0 = S.Tick; uint sum = S.Checksum(); await Wait(.4); Check("F2 opens the bug window and stops a solo game", BugReports.IsOpen && GetTree().Paused && S.Tick == t0);
        foreach (char ch in "Test a s d") { Send(new InputEventKey { Keycode = (Key)char.ToUpper(ch), Unicode = ch, Pressed = true }); await Wait(.02); Send(new InputEventKey { Keycode = (Key)char.ToUpper(ch), Pressed = false }); }
        await Wait(.1); if (Shot != null) { GetViewport().GetTexture().GetImage().SavePng(Shot); }
        await Press(Key.Enter); string at = dir + "/studio/Goat Society/Bug reports/001"; for (int i = 0; i < 50 && !File.Exists(at + "/report.md"); i++) await Wait(.1);
        Check("the report arrives with a picture and the game", File.Exists(at + "/report.md") && File.Exists(at + "/screenshot.jpg") && File.Exists(at + "/game.sav")); if (!File.Exists(at + "/report.md")) return;
        string text = File.ReadAllText(at + "/report.md"); GD.Print(text); Check("it says what was typed and what was going on", text.Contains("Test a s d") && text.Contains($"Seed and map size: {S.Config.Seed}") && text.Contains(sum.ToString("x8")) && text.Contains("Selected: 2 "));
        var p = new TurnPlayer(Wire.UnpackHistory(File.ReadAllBytes(at + "/game.sav"))); while (p.Buffered > 0 && p.Sim.Tick < t0) p.StepOne(); Check("the attached game replays to the same moment", p.Sim.Tick == t0 && p.Sim.Checksum() == sum);
        t0 = S.Tick; await Wait(.4); Check("the game goes on afterwards", !BugReports.IsOpen && !GetTree().Paused && S.Tick > t0); Directory.Delete(dir, true);
    }
    /// <summary>--scene=input --live: sends one real, labelled report to the studio, to check the way there works.</summary>
    async Task LiveReport()
    {
        int network = -1, online = -1; BugReports.Reporter.Connect("sent", Callable.From((int n, int o) => { network = n; online = o; }));
        await Press(Key.F2); await Wait(.4); foreach (char ch in "Test report from installing the bug reporter. Please ignore.") { Send(new InputEventKey { Unicode = ch, Pressed = true }); await Wait(.02); }
        await Press(Key.Enter); for (int i = 0; i < 300 && network < 0; i++) await Wait(.1); Check($"a real report was sent (studio network {network}, online {online})", network + online > 0);
    }
}
