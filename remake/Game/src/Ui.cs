using System;
using System.Collections.Generic;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>Look and feel shared by every panel and button.</summary>
public static class Ui
{
    public static readonly Color Ink = new("f4efe2"), Dim = new("a9b5a6"), Gold = new("f2c14e"), Bad = new("ff7a66"), Good = new("8fe07f"), Panel = new("1a2620"), Edge = new("5d6b4a"), Wood = new("d9a066");
    static Theme theme;
    public static StyleBoxFlat Box(Color bg, Color border, int bw = 2, int rad = 10, int pad = 10) { var s = new StyleBoxFlat { BgColor = bg, BorderColor = border, ContentMarginLeft = pad, ContentMarginRight = pad, ContentMarginTop = pad * .7f, ContentMarginBottom = pad * .7f }; s.SetBorderWidthAll(bw); s.SetCornerRadiusAll(rad); return s; }
    public static Theme Theme
    {
        get
        {
            if (theme != null) return theme;
            theme = new Theme { DefaultFont = new SystemFont { FontNames = new[] { "Trebuchet MS", "Verdana", "DejaVu Sans" }, FontWeight = 500 }, DefaultFontSize = 17 };
            var panel = Box(new Color(Panel, .94f), Edge); panel.ShadowColor = new Color(0, 0, 0, .35f); panel.ShadowSize = 8; theme.SetStylebox("panel", "PanelContainer", panel);
            foreach (string t in new[] { "Button", "OptionButton", "CheckButton" })
            {
                theme.SetStylebox("normal", t, Box(new Color("2d4034"), new Color("55694f"), 2, 8, 12)); theme.SetStylebox("hover", t, Box(new Color("3d5744"), Gold, 2, 8, 12)); theme.SetStylebox("pressed", t, Box(new Color("223027"), Gold, 2, 8, 12)); theme.SetStylebox("disabled", t, Box(new Color("202a24"), new Color("36433a"), 2, 8, 12)); theme.SetStylebox("focus", t, new StyleBoxEmpty());
                theme.SetColor("font_color", t, Ink); theme.SetColor("font_hover_color", t, new Color("fff6da")); theme.SetColor("font_pressed_color", t, Gold); theme.SetColor("font_disabled_color", t, new Color("68756a"));
            }
            theme.SetStylebox("normal", "LineEdit", Box(new Color("111a15"), new Color("55694f"), 2, 8, 10)); theme.SetStylebox("focus", "LineEdit", Box(new Color("111a15"), Gold, 2, 8, 10)); theme.SetColor("font_color", "Label", Ink);
            theme.SetStylebox("panel", "PopupMenu", Box(new Color("1f2d25"), Edge, 2, 6, 8)); theme.SetStylebox("hover", "PopupMenu", Box(new Color("3d5744"), Gold, 1, 4, 6));
            theme.SetStylebox("background", "ProgressBar", Box(new Color("0f1612"), new Color("3a4a3e"), 1, 5, 2)); theme.SetStylebox("fill", "ProgressBar", Box(Gold, Gold, 0, 5, 2)); theme.SetColor("font_color", "ProgressBar", Ink); theme.SetColor("font_outline_color", "ProgressBar", Colors.Black); theme.SetConstant("outline_size", "ProgressBar", 4);
            return theme;
        }
    }
    public static Label Text(string s, int size = 17, Color? c = null, HorizontalAlignment al = HorizontalAlignment.Left) { var l = new Label { Text = s, HorizontalAlignment = al, VerticalAlignment = VerticalAlignment.Center }; l.AddThemeFontSizeOverride("font_size", size); if (c is { } k) l.AddThemeColorOverride("font_color", k); return l; }
    public static Label Wrap(string s, float width, int size = 16, Color? c = null) { var l = Text(s, size, c); l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(width, 0); return l; }
    public static Label Outlined(Label l, int px = 6) { l.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, .85f)); l.AddThemeConstantOverride("outline_size", px); return l; }
    public static Button Btn(string s, Action a, float w = 0, int size = 18) { var b = new Button { Text = s, CustomMinimumSize = new Vector2(w, 0), FocusMode = Control.FocusModeEnum.None }; b.AddThemeFontSizeOverride("font_size", size); b.Pressed += () => { Audio.I?.Ui("click"); a(); }; return b; }
    /// <summary>Stick a control to a point of its parent (0 = left/top, 1 = right/bottom) and let it grow inwards from there.</summary>
    public static T Pin<T>(this T c, float ax, float ay, float dx = 0, float dy = 0) where T : Control
    {
        static Control.GrowDirection G(float a) => a < .4f ? Control.GrowDirection.End : a > .6f ? Control.GrowDirection.Begin : Control.GrowDirection.Both;
        c.AnchorLeft = c.AnchorRight = ax; c.AnchorTop = c.AnchorBottom = ay; c.OffsetLeft = c.OffsetRight = dx; c.OffsetTop = c.OffsetBottom = dy; c.GrowHorizontal = G(ax); c.GrowVertical = G(ay); return c;
    }
    public static T Fill<T>(this T c) where T : Control { c.AnchorLeft = c.AnchorTop = c.OffsetLeft = c.OffsetTop = c.OffsetRight = c.OffsetBottom = 0; c.AnchorRight = c.AnchorBottom = 1; return c; }
    public static T Add<T>(this Node p, T c) where T : Node { p.AddChild(c); return c; }
    public static VBoxContainer V(int gap = 8) { var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", gap); return v; }
    public static HBoxContainer H(int gap = 8) { var v = new HBoxContainer(); v.AddThemeConstantOverride("separation", gap); return v; }
    public static void Clear(Node n) { foreach (var c in n.GetChildren()) { n.RemoveChild(c); c.QueueFree(); } }
    public static OptionButton Options(IEnumerable<string> items, int sel, Action<int> f, float w = 130) { var o = new OptionButton { CustomMinimumSize = new Vector2(w, 0), FocusMode = Control.FocusModeEnum.None }; foreach (var i in items) o.AddItem(i); o.Selected = sel; o.ItemSelected += i => { Audio.I?.Ui("click"); f((int)i); }; return o; }
    public static string Clock(int ticks) => $"{ticks / Data.TPS / 60}:{ticks / Data.TPS % 60:00}";
}

/// <summary>Renders little portraits of the real 3D models for buttons and panels, a couple per frame.</summary>
public partial class Icons : Node
{
    public static Icons I;
    readonly Dictionary<string, ImageTexture> cache = new(); readonly Queue<(string key, Color c, ImageTexture tex)> todo = new(); SubViewport vp; MeshInstance3D mesh; Camera3D cam; int wait; ImageTexture current, white;
    public bool Busy => todo.Count > 0 || current != null;
    public override void _Ready()
    {
        I = this; vp = new SubViewport { Size = new Vector2I(144, 144), TransparentBg = true, OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Msaa3D = Viewport.Msaa.Msaa4X }; AddChild(vp);
        vp.AddChild(new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0, 0, 0, 0), AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color("cfe0ee"), AmbientLightEnergy = .75f, TonemapMode = Godot.Environment.ToneMapper.Filmic } });
        vp.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-42, 38, 0), LightEnergy = 1.7f, LightColor = new Color("fff0d8") }); mesh = new MeshInstance3D(); vp.AddChild(mesh); cam = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Current = true, Near = .1f, Far = 60 }; vp.AddChild(cam);
        var im = Image.CreateEmpty(1, 1, false, Image.Format.R8); im.Fill(Colors.White); white = ImageTexture.CreateFromImage(im);
    }
    public Texture2D Unit(UnitDef d, Color c) => Get(Assets.UnitKey(d), c);
    public Texture2D Building(Tribe t, BuildingKind k, Color c) => Get(Assets.BuildingKey(t, k), c);
    public Texture2D Get(string key, Color c)
    {
        string id = key + c.ToHtml(); if (cache.TryGetValue(id, out var t)) return t;
        t = ImageTexture.CreateFromImage(Image.CreateEmpty(144, 144, false, Image.Format.Rgba8)); cache[id] = t; todo.Enqueue((key, c, t)); return t;
    }
    public override void _Process(double delta)
    {
        if (current != null) { if (++wait < 2) return; var im = vp.GetTexture().GetImage(); if (im != null && im.GetWidth() == 144) { im.Convert(Image.Format.Rgba8); current.SetImage(im); } current = null; }
        if (todo.Count == 0) return;
        var (key, c, tex) = todo.Dequeue(); Assets.Init(); bool unit = Assets.UnitKeys.Contains(key); var m = Assets.Mesh(key); mesh.Mesh = m; var mat = (ShaderMaterial)Assets.Material(unit ? "unit" : "building", key).Duplicate();
        if (unit) { var arr = new Color[8]; Array.Fill(arr, c); mat.SetShaderParameter("teams", arr); } else { mat.SetShaderParameter("fog_tex", white); mesh.SetInstanceShaderParameter("team_col", c); }
        mesh.MaterialOverride = mat; mesh.RotationDegrees = new Vector3(0, unit ? 145 : 24, 0); var bb = m.GetAabb(); var mid = new Vector3(0, bb.GetCenter().Y, 0); bool siege = key.EndsWith("siege");
        float size = Mathf.Max(bb.Size.Y * 1.12f, Mathf.Max(bb.Size.X, bb.Size.Z) * (unit ? .98f : 1.12f)); cam.Size = size; cam.LookAtFromPosition(mid + new Vector3(0, unit ? 3.2f : 7f, 10), mid, Vector3.Up);
        current = tex; wait = 0; vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }
}
