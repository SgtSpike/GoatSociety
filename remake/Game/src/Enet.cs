using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Godot;
using GoatSociety.Sim;

namespace Herd;

/// <summary>ENet implementation of the game's message pipe. Everything travels on one reliable, ordered channel.</summary>
public sealed class EnetTransport : ITransport
{
    public const int Port = 45679;
    readonly ENetConnection conn = new(); readonly Dictionary<int, ENetPacketPeer> peers = new(); readonly Dictionary<ulong, int> ids = new(); readonly bool host; int next = 1;
    readonly Queue<NetEvent> local = new();

    EnetTransport(bool host) { this.host = host; }
    public static EnetTransport Host(int port, out string error)
    {
        var t = new EnetTransport(true); var e = t.conn.CreateHostBound("*", port, 8, 1);
        error = e == Error.Ok ? null : $"Could not open port {port}. Is another game already hosting?";
        return e == Error.Ok ? t : null;
    }
    public static EnetTransport Join(string address, out string error)
    {
        int port = Port; string h = address.Trim(); int c = h.LastIndexOf(':');
        if (c > 0 && h.Count(x => x == ':') == 1 && int.TryParse(h[(c + 1)..], out int p)) { port = p; h = h[..c]; }
        var t = new EnetTransport(false); t.conn.CreateHost(1, 1);
        var peer = t.conn.ConnectToHost(h, port, 1); error = peer == null ? "That address could not be understood." : null;
        if (peer == null) return null;
        t.peers[0] = peer; t.ids[peer.GetInstanceId()] = 0; peer.SetTimeout(32, 5000, 15000);
        return t;
    }
    public void Send(int peer, byte[] data) { if (peers.TryGetValue(peer, out var p) && p.GetState() == ENetPacketPeer.PeerState.Connected) p.Send(0, data, (int)ENetPacketPeer.FlagReliable); }
    public bool Poll(out NetEvent e)
    {
        e = default;
        if (local.Count > 0) { e = local.Dequeue(); return true; }
        while (true)
        {
            var r = conn.Service(); var kind = (ENetConnection.EventType)(int)r[0];
            if (kind is ENetConnection.EventType.None or ENetConnection.EventType.Error) return false;
            var peer = r[1].As<ENetPacketPeer>(); ulong iid = peer.GetInstanceId();
            if (kind == ENetConnection.EventType.Connect)
            {
                if (host) { ids[iid] = next; peers[next++] = peer; peer.SetTimeout(32, 5000, 15000); }
                e = new NetEvent { Kind = NetEventKind.Connected, Peer = ids[iid] }; return true;
            }
            if (!ids.TryGetValue(iid, out int id)) continue;
            if (kind == ENetConnection.EventType.Disconnect) { ids.Remove(iid); peers.Remove(id); e = new NetEvent { Kind = NetEventKind.Disconnected, Peer = id }; return true; }
            e = new NetEvent { Kind = NetEventKind.Data, Peer = id, Data = peer.GetPacket() }; return true;
        }
    }
    public void Kick(int peer) { if (peers.TryGetValue(peer, out var p)) p.PeerDisconnectLater(); }
    public void Close() { foreach (var p in peers.Values) p.PeerDisconnect(); conn.Flush(); conn.Destroy(); peers.Clear(); }
}

/// <summary>Finds games on the local network with small UDP broadcasts.</summary>
public sealed class LanBeacon : IDisposable
{
    const int Port = 45678; UdpClient udp; double timer; readonly bool host;
    public sealed class Found { public string Ip, Title, Info; public double Age; public bool SameVersion; }
    public readonly List<Found> Games = new();

    public LanBeacon(bool host)
    {
        this.host = host;
        try
        {
            udp = new UdpClient { EnableBroadcast = true };
            if (!host) { udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); udp.Client.Bind(new IPEndPoint(IPAddress.Any, Port)); }
        }
        catch (SocketException e) { GD.PushWarning("LAN discovery unavailable: " + e.Message); udp = null; }
    }
    public void Announce(double dt, LobbyState l)
    {
        if (udp == null || (timer -= dt) > 0) return; timer = 1;
        int open = l.Slots.Count(s => s.Open);
        var d = Encoding.UTF8.GetBytes($"GOAT2|{Data.Version}|{l.Slots[0].Name.Replace('|', ' ')}'s game|{l.Mode} · {open} open");
        foreach (var to in new[] { IPAddress.Broadcast, IPAddress.Loopback }) try { udp.Send(d, d.Length, new IPEndPoint(to, Port)); } catch (SocketException) { }
    }
    public bool Listen(double dt)
    {
        if (udp == null) return false; bool changed = false;
        foreach (var g in Games) g.Age += dt;
        changed |= Games.RemoveAll(g => g.Age > 4) > 0;
        try
        {
            while (udp.Available > 0)
            {
                IPEndPoint from = null; var p = Encoding.UTF8.GetString(udp.Receive(ref from)).Split('|');
                if (p.Length < 4 || p[0] != "GOAT2") continue;
                string ip = from.Address.ToString(); var g = Games.Find(x => x.Ip == ip || (x.Title == p[2] && ip == "127.0.0.1"));
                if (g == null) { Games.Add(g = new Found { Ip = ip }); changed = true; }
                string info = p[3].Length > 60 ? p[3][..60] : p[3]; changed |= g.Info != info; g.Title = p[2].Length > 40 ? p[2][..40] : p[2]; g.Info = info; g.Age = 0; g.SameVersion = p[1] == Data.Version.ToString();
            }
        }
        catch (SocketException) { }
        return changed;
    }
    public void Dispose() { udp?.Dispose(); udp = null; }
}
