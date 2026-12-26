using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>Draws a running simulation. Reads sim state every frame and never writes to it.</summary>
public partial class World : Node3D
{
    public const int Margin = 22;
    public TurnPlayer Player; public Sim S => Player.Sim;
    public int Me;                                    // whose eyes we look through; -1 shows everything
    public int MyTeam => Me < 0 ? -1 : S.Players[Me].Team;
    public CameraRig Cam; public Fx Fx;
    public readonly HashSet<int> Selected = new();
    public Action<GameEvent> OnEvent;
    public float Alpha => Player.Alpha;

    int w, h; float[] heights; int hw, hh;
    Image splat, fog; ImageTexture splatTex; public ImageTexture FogTex; float[] fogNow; byte[] fogBytes; float fogTimer;
    ShaderMaterial terrainMat, waterMat;
    int terrainSeen = -1;
    readonly Dictionary<int, List<(MultiMesh mm, int i)>> tileProps = new();
    readonly Dictionary<int, BuildingNode> buildings = new();
    readonly Dictionary<string, Batch> batches = new();
    Batch rings, bars; readonly Dictionary<int, UnitAnim> anims = new(); readonly List<Corpse> corpses = new();
    readonly List<(MeshInstance3D flag, ShaderMaterial mat, Camp c)> camps = new();
    DirectionalLight3D sun; Godot.Environment env;
    ulong frame;

    sealed class UnitAnim { public float Phase, Amp, Yaw, Flash; public int LastHp; public Vector3 Pos; public ulong Seen; }
    sealed class Corpse { public string Key; public Vector3 Pos; public float Yaw, T, Scale; public int Team; }
    sealed class BuildingNode { public MeshInstance3D Mesh; public Building B; public float SmokeT; public bool Known; }

    /// <summary>A growable MultiMesh refilled every frame.</summary>
    sealed class Batch
    {
        public MultiMesh Mm; public int N; float[] buf = new float[16 * 64];
        public Batch(Node parent, Mesh mesh, Material mat, bool shadows)
        {
            Mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true, Mesh = mesh, InstanceCount = 64, VisibleInstanceCount = 0 };
            parent.AddChild(new MultiMeshInstance3D { Multimesh = Mm, MaterialOverride = mat, CastShadow = shadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off, CustomAabb = new Aabb(new Vector3(-50, -5, -50), new Vector3(400, 40, 400)) });
        }
        public void Add(in Basis b, in Vector3 p, float x, float y, float z, float w)
        {
            int o = N * 16; if (o + 16 > buf.Length) Array.Resize(ref buf, buf.Length * 2);
            buf[o] = b.X.X; buf[o + 1] = b.Y.X; buf[o + 2] = b.Z.X; buf[o + 3] = p.X; buf[o + 4] = b.X.Y; buf[o + 5] = b.Y.Y; buf[o + 6] = b.Z.Y; buf[o + 7] = p.Y; buf[o + 8] = b.X.Z; buf[o + 9] = b.Y.Z; buf[o + 10] = b.Z.Z; buf[o + 11] = p.Z;
            buf[o + 12] = x; buf[o + 13] = y; buf[o + 14] = z; buf[o + 15] = w; N++;
        }
        public void Flush()
        {
            if (Mm.InstanceCount * 16 != buf.Length) Mm.InstanceCount = buf.Length / 16;
            if (N > 0) Mm.Buffer = buf;
            Mm.VisibleInstanceCount = N; N = 0;
        }
    }

    public World(TurnPlayer p, int me) { Player = p; Me = me; }

    public override void _Ready()
    {
        Assets.Init(); w = S.Map.W; h = S.Map.H;
        fogNow = new float[w * h]; fogBytes = new byte[w * h]; fog = Image.CreateEmpty(w, h, false, Image.Format.R8); FogTex = ImageTexture.CreateFromImage(fog);
        BuildHeights(); BuildLight(); BuildTerrain(); BuildProps();
        Fx = new Fx { World = this }; AddChild(Fx);
        Cam = new CameraRig { World = this }; AddChild(Cam);
        var quad = new PlaneMesh { Size = Vector2.One * 2 }; rings = new Batch(this, quad, new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/ground_mark.gdshader"), RenderPriority = 1 }, false);
        bars = new Batch(this, new QuadMesh { Size = Vector2.One }, new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/bar.gdshader"), RenderPriority = 5 }, false);
        UpdateFog(1, true); PushFogUniforms();
        foreach (var e in S.Events) { }
        Player.OnStep += Stepped;
    }
    public override void _ExitTree() { if (Player != null) Player.OnStep -= Stepped; }

    // ------------------------------------------------------------------ terrain
    public float HeightAt(float x, float z)
    {
        float fx = Mathf.Clamp((x + Margin) * 2, 0, hw - 1.001f), fz = Mathf.Clamp((z + Margin) * 2, 0, hh - 1.001f); int ix = (int)fx, iz = (int)fz; fx -= ix; fz -= iz;
        float a = heights[iz * hw + ix], b = heights[iz * hw + ix + 1], c = heights[(iz + 1) * hw + ix], d = heights[(iz + 1) * hw + ix + 1];
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
    }
    public Vector3 Ground(float x, float z) => new(x, HeightAt(x, z), z);
    public Vector3 ToWorld(int x, int y) => Ground(x / 1024f, y / 1024f);

    float Soft(Terrain t, int x, int y)
    {
        // Blur the hard tile edges so shorelines and rocky ground look natural.
        float s = 0, tot = 0;
        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                float k = dx == 0 && dy == 0 ? 4 : dx == 0 || dy == 0 ? 1 : .5f; tot += k;
                if (S.Map.In(x + dx, y + dy) && S.Map.T[S.Map.Idx(x + dx, y + dy)] == t) s += k;
            }
        return s / tot;
    }

    void BuildHeights()
    {
        hw = (w + Margin * 2) * 2 + 1; hh = (h + Margin * 2) * 2 + 1; heights = new float[hw * hh];
        var n = new FastNoiseLite { Seed = S.Config.Seed, Frequency = .05f }; var far = new FastNoiseLite { Seed = S.Config.Seed + 1, Frequency = .035f };
        var water = new float[w * h]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) water[y * w + x] = Soft(Terrain.Water, x, y);
        float W(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 0 : water[y * w + x];
        for (int j = 0; j < hh; j++) for (int i = 0; i < hw; i++)
            {
                float x = i * .5f - Margin, z = j * .5f - Margin, fx = x - .5f, fz = z - .5f; int ix = Mathf.FloorToInt(fx), iz = Mathf.FloorToInt(fz); fx -= ix; fz -= iz;
                float wt = Mathf.Lerp(Mathf.Lerp(W(ix, iz), W(ix + 1, iz), fx), Mathf.Lerp(W(ix, iz + 1), W(ix + 1, iz + 1), fx), fz);
                float o = Mathf.Max(Mathf.Max(-x, x - w), Mathf.Max(-z, z - h));
                heights[j * hw + i] = n.GetNoise2D(x, z) * .13f - Mathf.SmoothStep(.15f, .85f, wt) * .85f + (o > 0 ? Mathf.SmoothStep(0, Margin, o) * (2.2f + far.GetNoise2D(x, z) * 3.5f) : 0);
            }
    }

    void BuildTerrain()
    {
        var v = new Vector3[hw * hh]; var nr = new Vector3[hw * hh]; var idx = new int[(hw - 1) * (hh - 1) * 6];
        float H(int i, int j) => heights[Math.Clamp(j, 0, hh - 1) * hw + Math.Clamp(i, 0, hw - 1)];
        for (int j = 0; j < hh; j++) for (int i = 0; i < hw; i++) { v[j * hw + i] = new Vector3(i * .5f - Margin, H(i, j), j * .5f - Margin); nr[j * hw + i] = new Vector3(H(i - 1, j) - H(i + 1, j), 1, H(i, j - 1) - H(i, j + 1)).Normalized(); }
        int k = 0; for (int j = 0; j < hh - 1; j++) for (int i = 0; i < hw - 1; i++) { int a = j * hw + i; idx[k++] = a; idx[k++] = a + 1; idx[k++] = a + hw; idx[k++] = a + 1; idx[k++] = a + hw + 1; idx[k++] = a + hw; }
        var arr = new Godot.Collections.Array(); arr.Resize((int)Godot.Mesh.ArrayType.Max); arr[(int)Godot.Mesh.ArrayType.Vertex] = v; arr[(int)Godot.Mesh.ArrayType.Normal] = nr; arr[(int)Godot.Mesh.ArrayType.Index] = idx;
        var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arr);
        splat = Image.CreateEmpty(w + Margin * 2, h + Margin * 2, false, Image.Format.Rgba8); splatTex = ImageTexture.CreateFromImage(splat); RefreshSplat();
        terrainMat = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/terrain.gdshader") }; waterMat = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/water.gdshader") };
        foreach (var m in new[] { terrainMat, waterMat }) { m.SetShaderParameter("splat", splatTex); m.SetShaderParameter("fog_tex", FogTex); m.SetShaderParameter("noise", Assets.Noise); m.SetShaderParameter("map_size", new Vector2(w, h)); m.SetShaderParameter("margin", (float)Margin); }
        AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = terrainMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(w, h) }, Position = new Vector3(w / 2f, -.26f, h / 2f), MaterialOverride = waterMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
    }

    void RefreshSplat()
    {
        terrainSeen = S.TerrainVersion; int sw = w + Margin * 2, sh = h + Margin * 2; var d = new byte[sw * sh * 4]; var dirt = new float[w * h];
        void Dirt(int cx, int cy, int r, float a) { for (int y = cy - r; y <= cy + r; y++) for (int x = cx - r; x <= cx + r; x++) if (S.Map.In(x, y)) { float q = new Vector2(x - cx, y - cy).Length() / r; if (q < 1) dirt[y * w + x] = Mathf.Max(dirt[y * w + x], a * (1.15f - q)); } }
        foreach (var b in S.Buildings) if (b.Kind is not (BuildingKind.Wall or BuildingKind.Gate) && Knows(b)) Dirt(b.X >> 10, b.Y >> 10, b.Def.W + 1, .95f);
        foreach (var c in S.Map.Camps) Dirt(c.X, c.Y, 4, .8f);
        if (S.Config.Mode == GameMode.KingOfTheHill) Dirt(S.Map.Cx, S.Map.Cy, 5, .9f);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int o = ((y + Margin) * sw + x + Margin) * 4;
                d[o] = (byte)(Soft(Terrain.Water, x, y) * 255); d[o + 1] = (byte)(Mathf.Min(1, Soft(Terrain.Rock, x, y) + Soft(Terrain.Gold, x, y) * .7f) * 255);
                d[o + 2] = (byte)(Mathf.Min(1, dirt[y * w + x] + Soft(Terrain.Forest, x, y) * .25f) * 255); d[o + 3] = (byte)(S.HasMud(x, y) && fogNow[y * w + x] > .3f ? 255 : 0);
            }
        splat.SetData(sw, sh, false, Image.Format.Rgba8, d); splatTex.Update(splat);
    }

    void BuildLight()
    {
        var sky = new ProceduralSkyMaterial { SkyTopColor = new Color("4a86c5"), SkyHorizonColor = new Color("c9dbe4"), GroundHorizonColor = new Color("b7c4b0"), GroundBottomColor = new Color("3c4a38") };
        env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("0c1412"), Sky = new Sky { SkyMaterial = sky }, AmbientLightSource = Godot.Environment.AmbientSource.Sky, AmbientLightEnergy = .85f, ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
            TonemapMode = Godot.Environment.ToneMapper.Agx, TonemapExposure = 1.35f, GlowEnabled = Settings.Quality > 0, GlowIntensity = .35f, GlowBloom = .04f, GlowHdrThreshold = 1.1f,
            SsaoEnabled = Settings.Quality > 0, SsaoRadius = 1.1f, SsaoIntensity = 2.2f, AdjustmentEnabled = true, AdjustmentSaturation = 1.22f, AdjustmentContrast = 1.06f,
        };
        AddChild(new WorldEnvironment { Environment = env });
        sun = new DirectionalLight3D { RotationDegrees = new Vector3(-48, -38, 0), LightColor = new Color("fff0d6"), LightEnergy = 1.75f, ShadowEnabled = true, DirectionalShadowMaxDistance = 85, DirectionalShadowMode = Settings.Quality == 0 ? DirectionalLight3D.ShadowMode.Orthogonal : DirectionalLight3D.ShadowMode.Parallel4Splits, ShadowBlur = 1.2f, DirectionalShadowBlendSplits = true };
        AddChild(sun);
    }

    void AddProps(string key, List<(Transform3D t, int tile)> list, bool shadow = true)
    {
        if (list.Count == 0) return;
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = Assets.Mesh(key), InstanceCount = list.Count };
        for (int i = 0; i < list.Count; i++)
        {
            mm.SetInstanceTransform(i, list[i].t);
            if (list[i].tile < 0) continue;
            if (!tileProps.TryGetValue(list[i].tile, out var l)) tileProps[list[i].tile] = l = new(); l.Add((mm, i));
        }
        AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = Assets.Material("prop", key), CastShadow = shadow ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off });
    }

    void BuildProps()
    {
        var r = new Random(S.Config.Seed); var sets = new Dictionary<string, List<(Transform3D, int)>>(); var m = S.Map; var grove = new FastNoiseLite { Seed = S.Config.Seed, Frequency = .045f };
        float F(float a, float b) => a + (float)r.NextDouble() * (b - a);
        void Put(string key, float x, float z, float s, int tile = -1, float sink = 0) { if (!sets.TryGetValue(key, out var l)) sets[key] = l = new(); l.Add((new Transform3D(Basis.FromEuler(new Vector3(0, F(0, 6.28f), 0)).Scaled(new Vector3(s, s * F(.92f, 1.12f), s)), Ground(x, z) + Vector3.Down * sink), tile)); }
        string Tree(float x, float z) => grove.GetNoise2D(x, z) > .05f ? "tree_" + r.Next(3, 5) : "tree_" + r.Next(0, 3);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int i = m.Idx(x, y); float cx = x + .5f, cz = y + .5f;
                switch (m.T[i])
                {
                    case Terrain.Forest: Put(Tree(cx, cz), cx + F(-.18f, .18f), cz + F(-.18f, .18f), F(.95f, 1.3f), i); if (r.Next(3) == 0) Put(Tree(cx, cz), cx + F(-.45f, .45f), cz + F(-.45f, .45f), F(.55f, .8f), i); break;
                    case Terrain.Gold: Put("gold_" + r.Next(2), cx, cz, F(.95f, 1.25f), i); break;
                    case Terrain.Rock: Put("rock_" + r.Next(3), cx + F(-.1f, .1f), cz + F(-.1f, .1f), F(.85f, 1.35f)); break;
                    case Terrain.Grass:
                        if (r.NextDouble() < (Settings.Quality == 0 ? .12 : .42)) Put("grass", x + F(0, 1), y + F(0, 1), F(.7f, 1.25f));
                        if (grove.GetNoise2D(x * 3, y * 3) > .22f && r.NextDouble() < .16) Put("flower_" + Math.Abs((int)(grove.GetNoise2D(x, y) * 12)) % 3, x + F(0, 1), y + F(0, 1), F(.8f, 1.2f));
                        break;
                }
            }
        // Woods and crags outside the playfield, so the map ends in scenery rather than a void.
        for (int k = 0; k < (w + h) * 9; k++)
        {
            float x = F(-Margin + 1, w + Margin - 1), z = F(-Margin + 1, h + Margin - 1); if (x > -1.5f && z > -1.5f && x < w + 1.5f && z < h + 1.5f) continue;
            if (r.Next(14) == 0) Put("rock_" + r.Next(3), x, z, F(1.2f, 2.8f), -1, .3f); else Put(Tree(x, z), x, z, F(1f, 1.7f));
        }
        foreach (var (k, l) in sets) AddProps(k, l, !(k == "grass" || k.StartsWith("flower")));
        foreach (var c in m.Camps) camps.Add(Landmark("camp", c.X + .5f, c.Y + .5f, c));
        if (S.Config.Mode == GameMode.KingOfTheHill) camps.Add(Landmark("hill", m.Cx, m.Cy, null));
    }
    (MeshInstance3D, ShaderMaterial, Camp) Landmark(string key, float x, float z, Camp c)
    {
        var mat = (ShaderMaterial)Assets.Material("prop", key).Duplicate(); mat.SetShaderParameter("fog_tex", FogTex); mat.SetShaderParameter("map_size", new Vector2(w, h));
        var n = new MeshInstance3D { Mesh = Assets.Mesh(key), MaterialOverride = mat, Position = Ground(x, z), Scale = Vector3.One * (key == "camp" ? 1.25f : 1.1f) }; AddChild(n); return (n, mat, c);
    }
    void PushFogUniforms() { foreach (var m in Assets.FogAware) { m.SetShaderParameter("fog_tex", FogTex); m.SetShaderParameter("map_size", new Vector2(w, h)); } }

    // ------------------------------------------------------------------ visibility
    public bool Sees(int x, int y) => Me < 0 || S.Visible(MyTeam, x, y);
    bool Knows(Building b)
    {
        if (Me < 0 || S.Players[b.Owner].Team == MyTeam) return true;
        for (int y = 0; y < b.Def.H; y++) for (int x = 0; x < b.Def.W; x++) if (S.Vis[MyTeam][S.Map.Idx(b.TX + x, b.TY + y)] == 2) return true;
        return buildings.TryGetValue(b.Id, out var n) && n.Known;
    }
    void UpdateFog(float dt, bool snap = false)
    {
        if ((fogTimer -= dt) > 0 && !snap) return; fogTimer = .04f;
        var v = Me < 0 ? null : S.Vis[MyTeam];
        for (int i = 0; i < fogNow.Length; i++)
        {
            float goal = v == null || v[i] == 2 ? 1 : v[i] == 1 ? .42f : .035f;
            fogNow[i] = snap ? goal : fogNow[i] + (goal - fogNow[i]) * .22f; 
        }
        // Soften the tile steps so sight has a rounded edge.
        for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i++)
        {
            int l = x > 0 ? 1 : 0, r = x < w - 1 ? 1 : 0, u = y > 0 ? w : 0, d = y < h - 1 ? w : 0;
            fogBytes[i] = (byte)((fogNow[i] * 4 + (fogNow[i - l] + fogNow[i + r] + fogNow[i - u] + fogNow[i + d]) * 2 + fogNow[i - l - u] + fogNow[i + r - u] + fogNow[i - l + d] + fogNow[i + r + d]) * (255f / 16));
        }
        fog.SetData(w, h, false, Image.Format.R8, fogBytes); FogTex.Update(fog);
    }

    // ------------------------------------------------------------------ events from the simulation
    void Stepped(Sim s)
    {
        if (Player.Buffered > 30) return;                                 // fast-forwarding: skip the fireworks
        foreach (var e in s.Events)
        {
            if (Me < 0 || e.Kind is EventKind.Wave or EventKind.Defeat or EventKind.Error or EventKind.CampTaken || e.Owner == Me || Sees(e.X, e.Y)) Fx.Handle(e);
            if (e.Kind == EventKind.UnitDied && Sees(e.X, e.Y))
            {
                anims.TryGetValue(e.B, out var a); var d = Data.Units[e.A];
                if (!d.Suicide) corpses.Add(new Corpse { Key = Assets.UnitKey(d), Pos = ToWorld(e.X, e.Y), Yaw = a?.Yaw ?? 0, Team = TeamIndex(e.Owner), Scale = 1 });
            }
            OnEvent?.Invoke(e);
        }
    }
    int TeamIndex(int owner) => S.Players[owner].Wild ? 6 : owner % 6;

    // ------------------------------------------------------------------ per frame
    public override void _Process(double delta)
    {
        float dt = (float)delta; frame++;
        UpdateFog(dt);
        if (terrainSeen != S.TerrainVersion)
        {
            foreach (var (tile, l) in tileProps.ToList()) if (S.Map.Amount[tile] <= 0) { foreach (var (mm, i) in l) mm.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.One * .001f), new Vector3(0, -50, 0))); tileProps.Remove(tile); }
            RefreshSplat();
        }
        DrawUnits(dt); DrawBuildings(dt); DrawShots(); DrawMarks();
        foreach (var b in batches.Values) b.Flush(); rings.Flush(); bars.Flush();
        if (frame % 15 == 0) foreach (var (_, mat, c) in camps) mat.SetShaderParameter("team_col", c == null ? HillColor() : c.Owner >= 0 ? Assets.ColorOf(S, c.Owner) : new Color("d8d0b8"));
    }
    Color HillColor() { if (S.KothHolder < 0 || S.KothContested) return new Color("d8d0b8"); foreach (var p in S.Players) if (p.Team == S.KothHolder && !p.Wild) return Assets.ColorOf(S, p.Index); return Colors.White; }

    Batch BatchFor(string key) => batches.TryGetValue(key, out var b) ? b : batches[key] = new Batch(this, Assets.Mesh(key), Assets.Material("unit", key), true);

    public Vector3 UnitPos(Unit u) { float x = Mathf.Lerp(u.PrevX, u.X, Alpha) / 1024f, z = Mathf.Lerp(u.PrevY, u.Y, Alpha) / 1024f; return Ground(x, z); }
    public static float UnitHeight(Unit u) => .75f + u.Def.Radius / 1024f * 1.5f;

    void DrawUnits(float dt)
    {
        foreach (var u in S.Units)
        {
            if (!anims.TryGetValue(u.Id, out var a)) anims[u.Id] = a = new UnitAnim { Yaw = Mathf.Atan2(-u.FaceX, -u.FaceY), Phase = u.Id * 1.3f, LastHp = u.Hp, Pos = UnitPos(u) };
            a.Seen = frame; var pos = UnitPos(u); float moved = new Vector2(pos.X - a.Pos.X, pos.Z - a.Pos.Z).Length(); a.Pos = pos;
            float stride = u.Def.Tribe == Tribe.Chickens ? 9.5f : u.Def.Tribe == Tribe.Cows ? 6f : 7.5f;
            a.Phase += moved * stride; a.Amp = Mathf.MoveToward(a.Amp, u.Moving ? 1 : 0, dt * 7);
            a.Yaw = Mathf.LerpAngle(a.Yaw, Mathf.Atan2(-u.FaceX, -u.FaceY), 1 - Mathf.Exp(-dt * 11));
            if (u.Hp < a.LastHp) a.Flash = .8f; a.LastHp = u.Hp; a.Flash = Mathf.Max(0, a.Flash - dt * 5);
            if (!Sees(u.X, u.Y) && !(Me >= 0 && S.Players[u.Owner].Team == MyTeam)) continue;
            float swing = 1, since = S.Tick - u.LastAttack - 1 + Alpha, len = u.Def.Role == Role.Siege ? 14 : 7;
            if (since >= 0 && since < len) swing = since / len;
            if (u.Working) swing = (float)((Time.GetTicksMsec() / 800.0 + u.Id * .37) % 1.0);
            float hop = 0, y = pos.Y;
            if (S.Players[u.Owner].Def.HopsWalls && S.BuildingById(S.Map.Occ[S.Map.Idx(u.X >> 10, u.Y >> 10)]) is { Kind: BuildingKind.Wall }) hop = 1.15f;
            if (u.Def.Tribe == Tribe.Goats && S.Map.T[S.Map.Idx(u.X >> 10, u.Y >> 10)] == Terrain.Rock) hop = .55f;
            pos.Y = y + hop; float sc = 1 + u.Rank * .05f + (u.MaxHp > u.Def.Hp * 3 ? .8f : 0);
            BatchFor(Assets.UnitKey(u.Def)).Add(new Basis(Vector3.Up, a.Yaw).Scaled(Vector3.One * sc), pos, a.Phase, a.Amp, swing, TeamIndex(u.Owner) + a.Flash);
            if (u.AbilityUntil > S.Tick && GD.Randf() < dt * 14) Fx.Burst(pos + Vector3.Up * .3f, new Color("ffcf5a"), 1, 1.2f, .07f, .5f);
            bool sel = Selected.Contains(u.Id);
            if (sel || Settings.AlwaysBars || u.Hp < u.MaxHp) bars.Add(Basis.Identity, pos + Vector3.Up * (UnitHeight(u) * sc + .42f), (float)u.Hp / u.MaxHp, Side(u.Owner), u.Rank, .55f + u.Def.Radius / 1024f);
            if (sel) Ring(u.X, u.Y, u.Def.Radius / 1024f * 1.45f, u.Owner == Me ? new Color(.35f, 1, .4f) : Side(u.Owner) == 1 ? new Color(.4f, .7f, 1) : new Color(1, .3f, .2f), 0, pos);
        }
        if (frame % 300 == 0) foreach (var k in anims.Where(p => p.Value.Seen + 200 < frame).Select(p => p.Key).ToList()) anims.Remove(k);
        for (int i = corpses.Count - 1; i >= 0; i--)
        {
            var c = corpses[i]; c.T += dt; if (c.T > 6) { corpses.RemoveAt(i); continue; }
            float fall = Mathf.Min(1, c.T * 3.2f), sink = Mathf.Max(0, c.T - 4) * .35f; fall = fall * fall;
            BatchFor(c.Key).Add(new Basis(Vector3.Up, c.Yaw) * new Basis(Vector3.Back, fall * 1.5f), c.Pos + Vector3.Up * (fall * .14f - sink), 0, 0, 1, c.Team + Mathf.Max(0, .6f - c.T * 2));
        }
    }
    public int Side(int owner) => owner == Me ? 0 : Me >= 0 && S.Players[owner].Team == MyTeam ? 1 : 2;

    public void Ring(int x, int y, float r, Color c, float style, Vector3? at = null) { var p = at ?? ToWorld(x, y); rings.Add(Basis.Identity.Scaled(new Vector3(r, 1, r)), p + Vector3.Up * .06f, c.R, c.G, c.B, style); }

    void DrawBuildings(float dt)
    {
        foreach (var b in S.Buildings)
        {
            if (!buildings.TryGetValue(b.Id, out var n))
            {
                if (!Knows(b)) continue;
                string key = Assets.BuildingKey(S.Players[b.Owner].Wild ? Tribe.Goats : S.Players[b.Owner].Tribe, b.Kind);
                n = buildings[b.Id] = new BuildingNode { B = b, Known = true, Mesh = new MeshInstance3D { Mesh = Assets.Mesh(key), MaterialOverride = Assets.Material("building", key), Position = ToWorld(b.X, b.Y) } };
                AddChild(n.Mesh); n.Mesh.SetInstanceShaderParameter("team_col", Assets.ColorOf(S, b.Owner)); terrainSeen = -1;
                if (b.Kind == BuildingKind.Gate && S.Map.Occ[S.Map.Idx(b.TX, Math.Max(0, b.TY - 1))] != 0) n.Mesh.RotationDegrees = new Vector3(0, 90, 0);
                if (b.Kind == BuildingKind.Wall) n.Mesh.Scale = new Vector3(1.02f, 1, 1.02f);
            }
            if (!Sees(b.X, b.Y) && Side(b.Owner) == 2) continue;
            float hp = (float)b.Hp / b.MaxHp, build = b.Done ? 1 : (float)b.Progress / Math.Max(1, b.Def.BuildTicks);
            n.Mesh.SetInstanceShaderParameter("build", b.Done ? 1f : .06f + build * .9f); n.Mesh.SetInstanceShaderParameter("damage", b.Done ? Mathf.Clamp(1.1f - hp * 1.35f, 0, 1) : 0f);
            if (b.Done && hp < .6f && (n.SmokeT -= dt) < 0)
            {
                n.SmokeT = .05f + hp * .22f; var p = ToWorld(b.X, b.Y) + new Vector3((GD.Randf() - .5f) * b.Def.W * .7f, .5f + GD.Randf() * b.Def.W * .4f, (GD.Randf() - .5f) * b.Def.H * .7f);
                Fx.Smoke(p, hp < .35f); if (hp < .35f) Fx.Flame(p);
            }
            bool sel = Selected.Contains(b.Id); float top = Assets.Mesh(Assets.BuildingKey(S.Players[b.Owner].Tribe, b.Kind)).GetAabb().End.Y;
            if (sel || b.Hp < b.MaxHp && b.Done || !b.Done) bars.Add(Basis.Identity, ToWorld(b.X, b.Y) + Vector3.Up * (top + .35f), b.Done ? hp : build, b.Done ? Side(b.Owner) : 3, 0, .5f + b.Def.W * .5f);
            if (!sel) continue;
            Ring(b.X, b.Y, b.Def.W * .74f, b.Owner == Me ? new Color(.35f, 1, .4f) : Side(b.Owner) == 1 ? new Color(.4f, .7f, 1) : new Color(1, .3f, .2f), 0);
            if (b.Kind is BuildingKind.Tower or BuildingKind.HQ) Ring(b.X, b.Y, Data.TowerRange / 1024f + (b.Kind == BuildingKind.HQ ? 1 : 0), new Color(1, .85f, .4f), 1);
            if (b.HasRally && b.Owner == Me) { Ring(b.RallyX, b.RallyY, .45f, new Color(1, .9f, .3f), 0); Ring(b.RallyX, b.RallyY, .3f + .15f * Mathf.Sin(Time.GetTicksMsec() * .006f), new Color(1, .9f, .3f), 2); }
        }
        foreach (var (id, n) in buildings.ToList())
        {
            if (S.BuildingById(id) != null || !(Side(n.B.Owner) < 2 || Sees(n.B.X, n.B.Y))) continue;     // keep showing what we last saw there
            n.Mesh.QueueFree(); buildings.Remove(id); terrainSeen = -1;
        }
    }

    static readonly string[] ShotKeys = { "shot_arrow", "shot_cud", "shot_wool", "shot_mud", "shot_egg" };
    void DrawShots()
    {
        foreach (var p in S.Shots)
        {
            float x = Mathf.Lerp(p.PrevX, p.X, Alpha) / 1024f, z = Mathf.Lerp(p.PrevY, p.Y, Alpha) / 1024f; if (!Sees(p.X, p.Y)) continue;
            float left = new Vector2(p.Tx / 1024f - x, p.Ty / 1024f - z).Length(), total = p.Total / 1024f, t = Mathf.Clamp(1 - left / Mathf.Max(total, .1f), 0, 1);
            bool siege = p.Splash > 0; float arc = total * (siege ? .42f : .11f), y0 = p.From == null ? 2.3f : .75f, y = Mathf.Lerp(y0, .4f, t) + 4 * arc * t * (1 - t);
            string key = p.From == null || p.From.Tribe == Tribe.Goats && !siege ? "shot_arrow" : p.From.Tribe == Tribe.Goats ? "shot_rock" : ShotKeys[(int)p.From.Tribe];
            var dir = new Vector3(p.Tx - p.X, 0, p.Ty - p.Y); if (dir.LengthSquared() < 1) dir = Vector3.Forward; dir = dir.Normalized(); dir.Y = (4 * arc * (1 - 2 * t) + .4f - y0) / Mathf.Max(total, .5f); dir = dir.Normalized();
            var b = Basis.LookingAt(dir, Vector3.Up); if (key != "shot_arrow") b *= new Basis(Vector3.Right, Time.GetTicksMsec() * .012f); b = b.Scaled(Vector3.One * (siege ? 1.9f : 1.15f));
            var pos = new Vector3(x, HeightAt(x, z) + y, z); BatchFor(key).Add(b, pos, 0, 0, 1, TeamIndex(p.Owner));
            if (siege && GD.Randf() < .35f) Fx.Burst(pos, new Color(.35f, .32f, .28f), 1, .25f, .08f, .5f);
        }
    }

    void DrawMarks()
    {
        foreach (var c in S.Map.Camps)
        {
            if (Me >= 0 && S.Vis[MyTeam][S.Map.Idx(c.X, c.Y)] == 0) continue;
            var col = c.Owner >= 0 ? Assets.ColorOf(S, c.Owner) : new Color(.85f, .82f, .7f); Ring(c.X * 1024 + 512, c.Y * 1024 + 512, Camp.Radius, col, 1);
            if (c.Progress > 0) bars.Add(Basis.Identity, Ground(c.X + .5f, c.Y + .5f) + Vector3.Up * 2.6f, (float)c.Progress / Camp.CaptureTicks, 3, 0, 2);
        }
        if (S.Config.Mode == GameMode.KingOfTheHill) Ring(S.Map.Cx * 1024, S.Map.Cy * 1024, Sim.KothRadius, S.Tick < Sim.KothOpenTick ? new Color(.5f, .5f, .5f) : HillColor(), 1);
    }
}

/// <summary>Strategy camera: pan, zoom towards the ground, rotate, shake.</summary>
public partial class CameraRig : Node3D
{
    public World World; public Camera3D Cam; public Vector3 Focus; public float Zoom = 20, Yaw, Shake; float zoomNow = 20, yawNow; Vector3 focusNow; public bool Demo;
    public override void _Ready() { Cam = new Camera3D { Fov = 42, Near = .5f, Far = 260 }; AddChild(Cam); Cam.MakeCurrent(); var hq = World.S.Buildings.FirstOrDefault(b => b.Owner == Math.Max(0, World.Me) && b.Kind == BuildingKind.HQ); Focus = hq != null ? World.ToWorld(hq.X, hq.Y) : new Vector3(World.S.Map.W / 2f, 0, World.S.Map.H / 2f); focusNow = Focus; Place(); }
    public void Pan(Vector2 d) { var v = new Vector3(d.X, 0, d.Y).Rotated(Vector3.Up, Yaw); Focus += v; Clamp(); }
    public void Clamp() { Focus.X = Mathf.Clamp(Focus.X, 2, World.S.Map.W - 2); Focus.Z = Mathf.Clamp(Focus.Z, 2, World.S.Map.H - 2); }
    public void JumpTo(Vector3 p) { Focus = p; Clamp(); focusNow = Focus; }
    public override void _Process(double delta)
    {
        float k = 1 - Mathf.Exp(-(float)delta * 13); if (Demo) Yaw += (float)delta * .025f;
        focusNow = focusNow.Lerp(Focus, k); zoomNow = Mathf.Lerp(zoomNow, Zoom, k); yawNow = Mathf.LerpAngle(yawNow, Yaw, k); Shake = Mathf.Max(0, Shake - (float)delta * 1.6f); Place();
        if (Audio.I != null) { Audio.I.Ear = focusNow; Audio.I.EarRange = 10 + zoomNow; }
    }
    void Place()
    {
        // Closer in, the camera tips down towards eye level.
        float t = Mathf.Clamp((zoomNow - 9) / 31, 0, 1), pitch = Mathf.DegToRad(Mathf.Lerp(43, 62, t)); var off = new Vector3(0, Mathf.Sin(pitch), Mathf.Cos(pitch)) * zoomNow; var f = focusNow; f.Y = Mathf.Max(0, World.HeightAt(f.X, f.Z));
        var j = Shake > 0 ? new Vector3(GD.Randf() - .5f, GD.Randf() - .5f, GD.Randf() - .5f) * Shake * Shake * .7f : Vector3.Zero;
        Cam.LookAtFromPosition(f + off.Rotated(Vector3.Up, yawNow) + j, f + j * .5f, Vector3.Up);
    }
    /// <summary>Where a screen point touches the ground.</summary>
    public Vector3 Pick(Vector2 screen)
    {
        var o = Cam.ProjectRayOrigin(screen); var d = Cam.ProjectRayNormal(screen); float y = 0; Vector3 p = o;
        for (int i = 0; i < 4; i++) { if (d.Y > -.01f) return Focus; p = o + d * ((y - o.Y) / d.Y); y = World.HeightAt(p.X, p.Z); }
        return p;
    }
}

/// <summary>Chunky particles, all drawn from one MultiMesh, plus the sounds that go with them.</summary>
public partial class Fx : Node3D
{
    public World World; const int Max = 2600;
    struct P { public Vector3 Pos, Vel; public Color C; public float Life, Max, Size, Grav, Grow; }
    readonly P[] ps = new P[Max]; int n; MultiMesh mm; readonly List<(OmniLight3D l, float t)> lights = new();
    public override void _Ready()
    {
        var mat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel, VertexColorUseAsAlbedo = true, Roughness = 1, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, EmissionEnabled = false };
        mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = new SphereMesh { Radius = .5f, Height = 1, RadialSegments = 7, Rings = 4 }, InstanceCount = Max, VisibleInstanceCount = 0 };
        AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, CustomAabb = new Aabb(new Vector3(-50, -5, -50), new Vector3(400, 60, 400)) });
    }
    static float R(float a) => (GD.Randf() * 2 - 1) * a;
    void Add(in P p) { if (n < Max) ps[n++] = p; else ps[GD.RandRange(0, Max - 1)] = p; }
    public void Burst(Vector3 p, Color c, int count, float speed, float size, float life, float grav = 6) { for (int i = 0; i < count; i++) Add(new P { Pos = p + new Vector3(R(.1f), R(.1f), R(.1f)), Vel = new Vector3(R(speed), speed * (.3f + GD.Randf()), R(speed)), C = c.Lightened(R(.12f) + .06f), Life = life * (.6f + GD.Randf() * .6f), Max = life, Size = size * (.6f + GD.Randf() * .8f), Grav = grav }); }
    public void Smoke(Vector3 p, bool dark) => Add(new P { Pos = p, Vel = new Vector3(R(.2f) + .25f, .9f + GD.Randf() * .5f, R(.2f)), C = dark ? new Color(.11f, .10f, .10f, .55f) : new Color(.42f, .41f, .40f, .42f), Life = 1.8f, Max = 1.8f, Size = .28f, Grow = .55f });
    public void Flame(Vector3 p) => Add(new P { Pos = p, Vel = new Vector3(R(.2f), 1.5f, R(.2f)), C = GD.Randf() < .5f ? new Color(3.2f, 1.2f, .2f, .95f) : new Color(3.4f, 2.1f, .5f, .95f), Life = .5f, Max = .5f, Size = .34f, Grow = -.5f });
    void Dust(Vector3 p, int c, float s) { for (int i = 0; i < c; i++) Add(new P { Pos = p + new Vector3(R(.3f * s), .1f, R(.3f * s)), Vel = new Vector3(R(1.6f * s), .4f + GD.Randf() * .8f, R(1.6f * s)), C = new Color(.55f, .47f, .34f, .5f), Life = 1.1f, Max = 1.1f, Size = .25f * s, Grow = .5f * s }); }
    public void Boom(Vector3 p, float s)
    {
        for (int i = 0; i < 16; i++) { var v = new Vector3(R(3f), 1 + GD.Randf() * 3, R(3f)) * s; Add(new P { Pos = p, Vel = v, C = i % 2 == 0 ? new Color(3.5f, 1.5f, .3f, .95f) : new Color(3.6f, 2.5f, .8f, .95f), Life = .42f, Max = .42f, Size = .5f * s, Grow = -.3f }); }
        for (int i = 0; i < 8; i++) Smoke(p + new Vector3(R(.5f), .2f, R(.5f)) * s, true); Burst(p, new Color(.32f, .24f, .15f), 14, 3.6f * s, .13f, .9f); Dust(p, 8, s);
        if (Settings.Quality > 0 && lights.Count < 6) { var l = new OmniLight3D { Position = p + Vector3.Up, LightColor = new Color(1, .65f, .3f), LightEnergy = 5 * s, OmniRange = 6 * s }; AddChild(l); lights.Add((l, .25f)); }
        float d = (p - World.Cam.Focus).Length(); if (d < 16) World.Cam.Shake = Mathf.Min(.8f, World.Cam.Shake + .3f * s * (1 - d / 16));
    }

    static string Voice(Tribe t) => Assets.TribeKeys[(int)t];
    public void Handle(in GameEvent e)
    {
        var p = World.ToWorld(e.X, e.Y); var a = Audio.I; bool mine = e.Owner == World.Me;
        switch (e.Kind)
        {
            case EventKind.Melee: Burst(p + Vector3.Up * .5f, new Color("ffe2a0"), 3, 1.8f, .06f, .3f); a?.At("melee", p, 3, -9); break;
            case EventKind.Shot: a?.At("shot", p, 3, -11); break;
            case EventKind.Hit: Burst(p + Vector3.Up * .5f, HitColor(e.A), 5, 1.6f, .07f, .4f); a?.At("hit", p, 3, -11); break;
            case EventKind.Explosion: Boom(p + Vector3.Up * .3f, Data.Units[e.A].Suicide ? 1.35f : .8f); a?.At("boom", p, 3, -3); break;
            case EventKind.UnitDied: { var d = Data.Units[e.A]; Burst(p + Vector3.Up * .5f, d.Tribe is Tribe.Chickens or Tribe.Sheep ? new Color("fbf6ea") : new Color("c94a3a"), d.Tribe is Tribe.Chickens or Tribe.Sheep ? 14 : 8, 1.7f, .09f, .9f, d.Tribe == Tribe.Chickens ? 2 : 5); Dust(p, 3, .8f); a?.At(Voice(d.Tribe), p, 3, -10); break; }
            case EventKind.BuildingDied: { float s = Data.Buildings[e.A].W * .5f; for (int i = 0; i < 3 + s * 3; i++) Dust(p + new Vector3(R(s), 0, R(s)), 5, 1.5f); Burst(p + Vector3.Up * .5f, new Color("7a5433"), 26, 3.4f, .2f, 1.4f); Boom(p + Vector3.Up * .4f, .7f + s * .4f); a?.At("collapse", p, 0, -2); break; }
            case EventKind.BuildingDone: Dust(p, 14, Data.Buildings[e.A].W * .5f); Burst(p + Vector3.Up, new Color("ffd860"), 14, 2.2f, .08f, .9f); if (mine) a?.Ui("built"); break;
            case EventKind.Placed: Dust(p, 10, 1); if (mine) a?.Ui("place"); break;
            case EventKind.UnitTrained: if (mine) a?.At("trained", p, 0, -9); break;
            case EventKind.TechDone: if (mine) a?.Ui("tech"); Burst(p + Vector3.Up * 2, new Color("8fd0ff"), 24, 2.4f, .09f, 1.1f); break;
            case EventKind.Chop: Burst(p + Vector3.Up * .5f, new Color("b98a55"), 3, 1.3f, .06f, .5f); a?.At("chop", p, 3, -15); break;
            case EventKind.Mine: Burst(p + Vector3.Up * .4f, new Color("ffd34a"), 3, 1.4f, .05f, .5f); a?.At("mine", p, 3, -17); break;
            case EventKind.Deposit: if (e.B > 0 && mine) a?.At("coin", p, 0, -18); break;
            case EventKind.Ability: { var d = Data.Units[e.A]; Dust(p, 10, 1.1f); Burst(p + Vector3.Up * .5f, new Color("ffcf5a"), 14, 2.6f, .09f, .7f); a?.At(Voice(d.Tribe), p, 3, -5); a?.At("ability", p, 0, -9); break; }
            case EventKind.Heal: for (int i = 0; i < 2; i++) Add(new P { Pos = p + new Vector3(R(.3f), .5f + GD.Randf() * .4f, R(.3f)), Vel = Vector3.Up * .9f, C = new Color(.6f, 1.6f, .55f, .9f), Life = .8f, Max = .8f, Size = .10f }); break;
            case EventKind.CampTaken: a?.At("camp", p, 0, -4); Burst(p + Vector3.Up, new Color("ffe27a"), 24, 3, .1f, 1); break;
            case EventKind.Wave: a?.Ui("wave", -1); break;
            case EventKind.UnderAttack: if (mine) a?.Ui("alert", -5); break;
            case EventKind.Error: if (mine) a?.Ui("error", -6); break;
        }
    }
    static Color HitColor(int unit) => unit < 0 ? new Color("ffe2a0") : Data.Units[unit].Tribe switch { Tribe.Cows => new Color("7d8f3a"), Tribe.Sheep => new Color("f4eee0"), Tribe.Pigs => new Color("5a3c26"), Tribe.Chickens => new Color("ffd24a"), _ => new Color("ffe2a0") };

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        for (int i = lights.Count - 1; i >= 0; i--) { var (l, t) = lights[i]; t -= dt; if (t <= 0) { l.QueueFree(); lights.RemoveAt(i); } else { l.LightEnergy *= .86f; lights[i] = (l, t); } }
        for (int i = 0; i < n;)
        {
            ref var p = ref ps[i]; p.Life -= dt; if (p.Life <= 0) { ps[i] = ps[--n]; continue; }
            p.Vel.Y -= p.Grav * dt; p.Pos += p.Vel * dt; p.Size = Mathf.Max(.01f, p.Size + p.Grow * dt); float g = World.HeightAt(p.Pos.X, p.Pos.Z);
            if (p.Grav > 0 && p.Pos.Y < g + .03f) { p.Pos.Y = g + .03f; p.Vel = new Vector3(p.Vel.X * .5f, -p.Vel.Y * .3f, p.Vel.Z * .5f); }
            float f = p.Life / p.Max; mm.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.One * p.Size * (p.Grow > 0 ? 1 : Mathf.Min(1, f * 2.5f))), p.Pos)); mm.SetInstanceColor(i, new Color(p.C, p.C.A * Mathf.Min(1, f * 1.8f))); i++;
        }
        mm.VisibleInstanceCount = n;
    }
}
