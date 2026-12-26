using System.Collections.Generic;

namespace GoatSociety.Sim;

public enum OrderKind : byte { None, Move, AttackMove, Attack, Gather, Build, Patrol, Hold }

public struct Order
{
    public OrderKind Kind;
    public int X, Y;                 // world position
    public int Target;               // entity id, or tile index for Gather
    public int X2, Y2;               // patrol return point
}

public abstract class Entity
{
    public int Id, Owner, X, Y, Hp, MaxHp;
    public bool Dead;
}

public sealed class Unit : Entity
{
    public UnitDef Def;
    public int PrevX, PrevY, FaceX, FaceY = 1024;
    public Order Order;
    public readonly List<Order> Queue = new();
    public int Target;                                  // current fight, chosen by the unit or by the player
    public int AnchorX, AnchorY;                        // where an idle unit returns after a chase
    public bool Returning;                              // heading back to its anchor
    public int Cd, SlowUntil, AbilityUntil, AbilityReady, LastFight = -1000, LastHurt = -1000, ChargedAt = -1000;
    public int LastAttack = -1000;
    public int CarryWood, CarryGold, Work, Node = -1;   // Node = tile being harvested
    public bool Working;                                // chopping, digging or building this tick
    public int WpX, WpY, WpTick = -1000;                // smoothed waypoint
    public int Stuck, Flock, Kills, Rank;
    public int PushX, PushY;
    public int HasteUntil, FrenzyUntil;
    public bool Moving;
    public int GridNext;
    public bool Carrying => CarryWood + CarryGold > 0;
}

public sealed class Building : Entity
{
    public BuildingKind Kind;
    public BuildingDef Def;
    public int TX, TY;                                  // top-left tile
    public bool Done;
    public int Progress;                                // construction ticks
    public readonly List<int> Queue = new();            // >= 0 unit role, < 0 is ~tech
    public int QueueProgress;
    public bool HasRally; public int RallyX, RallyY, RallyNode = -1;
    public int Cd, LastHurt = -1000;
}

public sealed class Projectile
{
    public int X, Y, PrevX, PrevY, Target, Owner, Damage, Splash, Speed, Tx, Ty, Total;
    public UnitDef From;                                // null for towers
    public int Attacker;
}

public sealed class Player
{
    public int Index, Team;
    public Tribe Tribe;
    public TribeDef Def;
    public string Name;
    public bool IsAi, Wild, Defeated;
    public Difficulty Difficulty;
    public int Wood, Gold, Food, FoodCap;
    public int Techs;                                   // bit per Tech
    public int KothTicks;
    public Ai Ai;
    // statistics
    public int UnitsMade, UnitsLost, Kills, WoodGathered, GoldGathered, Razed;
    public bool Has(Tech t) => (Techs >> (int)t & 1) != 0;
}

public enum CmdKind : byte { Move, AttackMove, Attack, Gather, Build, Assist, Patrol, Hold, Stop, Train, Research, CancelQueue, Rally, Place, Ability, Delete, Resign, AiTakeover, ReturnCargo, HumanReturn }

/// <summary>One player instruction. These are the only things that cross the network or go into a save file.</summary>
public sealed class Command
{
    public CmdKind Kind;
    public byte Player;              // stamped by the host, never trusted from a client
    public bool Queue;
    public int X, Y, Target, Param;
    public int[] Units = System.Array.Empty<int>();
}

public enum EventKind : byte { Melee, Shot, Hit, Explosion, UnitDied, BuildingDied, BuildingDone, UnitTrained, TechDone, Chop, Mine, Deposit, Ability, CampTaken, Wave, Defeat, Heal, UnderAttack, Placed, Error }

/// <summary>Cosmetic notification for the renderer. Never read by the simulation.</summary>
public struct GameEvent { public EventKind Kind; public int X, Y, Owner, A, B; public string Text; }
