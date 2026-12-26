using System;

namespace GoatSociety.Sim;

/// <summary>Integer-only helpers. Nothing in the simulation may use floating point: results must match on every machine.</summary>
public static class FMath
{
    public static int Sqrt(long v)
    {
        if (v <= 0) return 0;
        long x = v, y = (x + 1) >> 1;
        int bits = 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)v);
        x = 1L << ((bits + 1) / 2);
        while (true) { y = (x + v / x) >> 1; if (y >= x) return (int)x; x = y; }
    }
    public static int Dist(int dx, int dy) => Sqrt((long)dx * dx + (long)dy * dy);
    public static long Dist2(int dx, int dy) => (long)dx * dx + (long)dy * dy;
}

public sealed class Rng
{
    public ulong State;
    public Rng(ulong seed) { State = seed * 0x9E3779B97F4A7C15UL + 0x1234567UL; if (State == 0) State = 1; Next(); Next(); }
    public uint Next()
    {
        State ^= State >> 12; State ^= State << 25; State ^= State >> 27;
        return (uint)((State * 0x2545F4914F6CDD1DUL) >> 32);
    }
    /// <summary>Uniform-ish integer in [lo, hi].</summary>
    public int Range(int lo, int hi) => hi <= lo ? lo : lo + (int)(Next() % (uint)(hi - lo + 1));
}
