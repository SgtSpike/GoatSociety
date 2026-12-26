using System;
using System.Collections.Generic;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>Meshes, materials, colours and sounds, loaded once and shared.</summary>
public static class Assets
{
    public static readonly Color[] TeamColors = { new("3f86ea"), new("e2483d"), new("3fbf56"), new("f0bd2e"), new("a35be0"), new("f0852e"), new("a7a079"), new("a7a079") };
    public static readonly string[] TribeKeys = { "goats", "cows", "sheep", "pigs", "chickens" };
    static readonly string[] Roles = { "worker", "melee", "ranged", "heavy", "siege", "special" };
    static readonly string[] Kinds = { "hq", "house", "mill", "mine", "barracks", "range", "academy", "tower", "wall", "gate" };
    static readonly Dictionary<string, Mesh> meshes = new(); static readonly Dictionary<string, Vector3[]> pivots = new();
    static readonly Dictionary<string, ShaderMaterial> mats = new(); static readonly Dictionary<string, AudioStream> sounds = new();
    public static readonly List<ShaderMaterial> FogAware = new();
    public static NoiseTexture2D Noise;

    public static readonly HashSet<string> UnitKeys = new();
    static Assets() { foreach (var d in Data.Units) UnitKeys.Add(UnitKey(d)); }
    public static string UnitKey(UnitDef d) => TribeKeys[(int)d.Tribe] + "_" + Roles[(int)d.Role];
    public static string BuildingKey(Tribe t, BuildingKind k) => TribeKeys[(int)t] + "_" + Kinds[(int)k];
    public static Color ColorOf(Sim s, int player) => s.Players[player].Wild ? TeamColors[6] : TeamColors[player % 6];

    public static void Init()
    {
        if (Noise != null) return;
        var json = Json.ParseString(FileAccess.GetFileAsString("res://assets/models/pivots.json")).AsGodotDictionary();
        string[] parts = { "body", "head", "legFL", "legFR", "legBL", "legBR", "tail", "weapon", "wingL", "wingR", "jaw", "spin" };
        foreach (var (k, v) in json)
        {
            var arr = new Vector3[16]; var d = v.AsGodotDictionary();
            for (int i = 0; i < parts.Length; i++) if (d.TryGetValue(parts[i], out var p)) { var a = p.AsGodotArray(); arr[i] = new Vector3((float)a[0], (float)a[1], (float)a[2]); }
            pivots[(string)k] = arr;
        }
        Noise = new NoiseTexture2D { Width = 512, Height = 512, Seamless = true, GenerateMipmaps = true, Noise = new FastNoiseLite { Seed = 4, Frequency = .012f, FractalOctaves = 4 } };
    }

    public static Mesh Mesh(string key)
    {
        if (meshes.TryGetValue(key, out var m)) return m;
        var scene = GD.Load<PackedScene>($"res://assets/models/{key}.glb").Instantiate();
        m = Find(scene); scene.QueueFree();
        return meshes[key] = m;
    }
    static Mesh Find(Node n) { if (n is MeshInstance3D mi) return mi.Mesh; foreach (var c in n.GetChildren()) if (Find(c) is { } m) return m; return null; }

    public static ShaderMaterial Material(string shader, string key)
    {
        string id = shader + ":" + key;
        if (mats.TryGetValue(id, out var m)) return m;
        m = new ShaderMaterial { Shader = GD.Load<Shader>($"res://shaders/{shader}.gdshader") };
        if (pivots.TryGetValue(key, out var p)) m.SetShaderParameter("pivots", p);
        if (shader == "unit") { m.SetShaderParameter("teams", TeamColors); m.SetShaderParameter("arm", key.EndsWith("siege") && !key.StartsWith("sheep") ? 1f : 0f); }
        if (shader is "building") m.SetShaderParameter("height", Mesh(key).GetAabb().End.Y);
        if (shader is "building" or "prop") FogAware.Add(m);
        if (shader == "prop") m.SetShaderParameter("sway", key.StartsWith("tree") ? .022f : key is "grass" || key.StartsWith("flower") ? 1.1f : 0f);
        return mats[id] = m;
    }

    public static AudioStream Sound(string name)
    {
        if (sounds.TryGetValue(name, out var s)) return s;
        string p = $"res://assets/sounds/{name}.wav";
        return sounds[name] = ResourceLoader.Exists(p) ? GD.Load<AudioStream>(p) : null;
    }
}

/// <summary>Plays effects, quieter with distance from where the camera is looking, and never too many at once.</summary>
public partial class Audio : Node
{
    public static Audio I;
    readonly List<AudioStreamPlayer> pool = new(); readonly Dictionary<string, ulong> last = new(); AudioStreamPlayer music; int next;
    public Vector3 Ear; public float EarRange = 30;
    public override void _Ready()
    {
        I = this;
        for (int i = 0; i < 28; i++) { var p = new AudioStreamPlayer { Bus = "Sfx" }; AddChild(p); pool.Add(p); }
        var s = GD.Load<AudioStreamOggVorbis>("res://assets/sounds/music.ogg"); s.Loop = true;
        music = new AudioStreamPlayer { Stream = s, Bus = "Music" }; AddChild(music); music.Play();
    }
    public void Ui(string name, float db = -4) => Play(name, db, 1);
    public void At(string name, Vector3 pos, int variants = 0, float db = -6)
    {
        float d = new Vector2(pos.X - Ear.X, pos.Z - Ear.Z).Length() / EarRange; if (d > 1.15f) return;
        if (variants > 0) name += "_" + GD.RandRange(0, variants - 1);
        Play(name, db - d * d * 16, (float)GD.RandRange(.93, 1.07));
    }
    void Play(string name, float db, float pitch)
    {
        ulong now = Time.GetTicksMsec(); if (last.TryGetValue(name, out ulong t) && now - t < 55) return;
        var s = Assets.Sound(name); if (s == null) return;
        last[name] = now; var p = pool[next = (next + 1) % pool.Count]; p.Stream = s; p.VolumeDb = db; p.PitchScale = pitch; p.Play();
    }
}
