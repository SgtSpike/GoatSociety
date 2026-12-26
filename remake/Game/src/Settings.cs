using Godot;

namespace Herd;

/// <summary>Player preferences, kept in user://settings.cfg.</summary>
public static class Settings
{
    public static string Name = "Goatherd", LastIp = "127.0.0.1";
    public static float Master = .8f, Music = .45f, Sfx = .8f, ScrollSpeed = 1f;
    public static bool Fullscreen, EdgeScroll = true, AlwaysBars;
    public static int Quality = 2;       // 0 low, 1 medium, 2 high
    public static int Tribe;
    public static ulong RejoinToken; public static string RejoinIp = "";
    const string Path = "user://settings.cfg";

    public static void Load()
    {
        var c = new ConfigFile(); if (c.Load(Path) != Error.Ok) return;
        Name = (string)c.GetValue("p", "name", Name); LastIp = (string)c.GetValue("p", "ip", LastIp); Tribe = Mathf.Clamp((int)c.GetValue("p", "tribe", 0), 0, 4);
        Master = (float)c.GetValue("a", "master", Master); Music = (float)c.GetValue("a", "music", Music); Sfx = (float)c.GetValue("a", "sfx", Sfx);
        Fullscreen = (bool)c.GetValue("v", "full", Fullscreen); Quality = Mathf.Clamp((int)c.GetValue("v", "quality", Quality), 0, 2);
        EdgeScroll = (bool)c.GetValue("g", "edge", EdgeScroll); ScrollSpeed = (float)c.GetValue("g", "scroll", ScrollSpeed); AlwaysBars = (bool)c.GetValue("g", "bars", AlwaysBars);
        ulong.TryParse((string)c.GetValue("p", "token", "0"), out RejoinToken); RejoinIp = (string)c.GetValue("p", "rejoin", "");
    }
    public static void Save()
    {
        var c = new ConfigFile();
        c.SetValue("p", "name", Name); c.SetValue("p", "ip", LastIp); c.SetValue("p", "tribe", Tribe); c.SetValue("a", "master", Master); c.SetValue("a", "music", Music); c.SetValue("a", "sfx", Sfx);
        c.SetValue("v", "full", Fullscreen); c.SetValue("v", "quality", Quality); c.SetValue("g", "edge", EdgeScroll); c.SetValue("g", "scroll", ScrollSpeed); c.SetValue("g", "bars", AlwaysBars);
        c.SetValue("p", "token", RejoinToken.ToString()); c.SetValue("p", "rejoin", RejoinIp);
        c.Save(Path);
    }
    public static void Apply(Viewport v)
    {
        for (int i = AudioServer.BusCount; i < 3; i++) { AudioServer.AddBus(); AudioServer.SetBusName(i, i == 1 ? "Music" : "Sfx"); }
        AudioServer.SetBusVolumeDb(0, Mathf.LinearToDb(Master)); AudioServer.SetBusVolumeDb(1, Mathf.LinearToDb(Music)); AudioServer.SetBusVolumeDb(2, Mathf.LinearToDb(Sfx));
        if (DisplayServer.GetName() != "headless")
        {
            var want = Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed; var now = DisplayServer.WindowGetMode();
            if (Fullscreen != (now == DisplayServer.WindowMode.Fullscreen)) DisplayServer.WindowSetMode(want);
        }
        v.Msaa3D = Quality == 0 ? Viewport.Msaa.Disabled : Quality == 1 ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Msaa4X;
        RenderingServer.DirectionalShadowAtlasSetSize(Quality == 0 ? 2048 : 4096, true);
    }
}
