using System;
using System.Collections.Generic;

namespace GoatSociety.Sim;

public enum Tribe : byte { Goats, Cows, Sheep, Pigs, Chickens }
public enum Role : byte { Worker, Melee, Ranged, Heavy, Siege, Special }
public enum ArmorClass : byte { Worker, Infantry, Ranged, Heavy, Siege, Support, Building }
public enum BuildingKind : byte { HQ, House, Mill, Mine, Barracks, Range, Academy, Tower, Wall, Gate }
public enum Tech : byte { Gathering, Weapons1, Weapons2, Armor1, Armor2, Ballistics, UnlockHeavy, UnlockSiege, Unique }
public enum GameMode : byte { Standard, KingOfTheHill, Survival }
public enum Difficulty : byte { Easy, Normal, Hard }
public enum Aura : byte { None, Heal, Haste, Frenzy }

/// <summary>Timed self-buff cast by heavy units.</summary>
public sealed class AbilityDef
{
    public string Name, Desc;
    public int SpeedPct, AttackPct, Armor, Trample, DurationTicks, CooldownTicks;
}

/// <summary>Stats for one unit type. HP and damage are stored in tenths so small numbers don't round away.</summary>
public sealed class UnitDef
{
    public int Index;
    public Tribe Tribe;
    public Role Role;
    public string Name, Desc;
    public int Wood, Gold, Food, TrainTicks, Batch = 1;
    public int Hp, Atk, Cooldown;
    public int Range, Speed, Sight, Armor, Radius;   // sim distance units (1024 = one tile); Speed is per tick
    public ArmorClass Class;
    public int ProjSpeed, Splash;
    public int[] BonusPct = new int[7];              // extra damage percent, by target ArmorClass
    public int ChargePct;                            // bonus on the first hit after 3s without fighting
    public int SlowPct;                              // slows the target for 2s
    public Aura Aura;
    public int AuraPower;
    public bool Suicide;
    public AbilityDef Ability;
    public bool Combat => Role != Role.Worker && Atk > 0;
    public int Value => Wood + Gold * 5 / 4;
}

public sealed class BuildingDef
{
    public BuildingKind Kind;
    public string Name, Desc;
    public int W, H, Wood, Gold, Hp, BuildTicks, Food, Sight;
    public BuildingKind? Requires;
    public Role[] Trains = Array.Empty<Role>();
}

public sealed class TechDef
{
    public Tech Tech;
    public string Name, Desc;
    public int Wood, Gold, Ticks;
    public Tech? Requires;
}

/// <summary>What makes each tribe play differently, beyond its unit stats.</summary>
public sealed class TribeDef
{
    public Tribe Tribe;
    public string Name, Tagline, Trait, TraitDesc;
    public bool ClimbsRock, HopsWalls;
    public int RegenPer100;          // hundredths of a percent of max HP per second, out of combat
    public int FlockPct;             // attack + toughness bonus percent at full flock
    public int MudSlowPct;           // enemy slow near own buildings
    public int GoldPct = 100, WoodPct = 100;
    public int BuildingHpPct = 100;
    public int HillGuardPct;         // King of the Hill only: less damage taken near the hill, to even out how well tribes hold ground
    public string UniqueName, UniqueDesc;
}

public static class Data
{
    public const int One = 1024, TPS = 20;
    public const int WoodTrip = 10, GoldTrip = 8, GatherTicks = 50;
    public const int StartWood = 250, StartGold = 150, StartWorkers = 5, FoodMax = 320;
    /// <summary>Bump whenever rules or numbers change: peers and replays must match.</summary>
    public const int Version = 1;

    public static readonly TribeDef[] Tribes =
    {
        new() { Tribe = Tribe.Goats, HillGuardPct = 24, Name = "Goats", Tagline = "Nimble all-rounders", Trait = "Sure-Footed",
            TraitDesc = "Every goat can cross rocky crags that block all other tribes.", ClimbsRock = true,
            UniqueName = "Mountain Blood", UniqueDesc = "All units move 12% faster." },
        new() { Tribe = Tribe.Cows, HillGuardPct = 36, Name = "Cows", Tagline = "Few, huge and stubborn", Trait = "Pasture-Fed",
            TraitDesc = "Units regenerate health when out of combat, and workers carry half again as much.", RegenPer100 = 100, GoldPct = 150, WoodPct = 150,
            UniqueName = "Rich Milk", UniqueDesc = "Regeneration and Matron healing are 60% stronger." },
        new() { Tribe = Tribe.Sheep, Name = "Sheep", Tagline = "Strength in the flock", Trait = "Flocking",
            TraitDesc = "Units hit harder and shrug off damage while packed close to other sheep.", FlockPct = 18,
            UniqueName = "Thick Fleece", UniqueDesc = "Flocking is half again as strong." },
        new() { Tribe = Tribe.Pigs, HillGuardPct = 28, Name = "Pigs", Tagline = "Rich, muddy and explosive", Trait = "Wallow",
            TraitDesc = "Ground around pig buildings turns to mud that slows enemies. Diggers bring back 10% more gold.",
            MudSlowPct = 30, GoldPct = 110, BuildingHpPct = 110,
            UniqueName = "Deep Truffles", UniqueDesc = "Gold trips bring back a further 15%." },
        new() { Tribe = Tribe.Chickens, HillGuardPct = 0, Name = "Chickens", Tagline = "Fast, fragile, everywhere", Trait = "Flutter",
            TraitDesc = "Units hop straight over walls and gates, and fighters hatch in pairs.", HopsWalls = true, BuildingHpPct = 90,
            UniqueName = "Double Yolk", UniqueDesc = "Units hatch 25% faster." },
    };

    public static readonly UnitDef[] Units = BuildUnits();
    public static UnitDef Unit(Tribe t, Role r) => Units[(int)t * 6 + (int)r];

    static UnitDef U(Tribe t, Role r, string name, string desc, int wood, int gold, int food, int sec,
        int hp, int atk, int cd, int range, int speed, int sight, int armor, int radius)
    {
        var d = new UnitDef
        {
            Tribe = t, Role = r, Index = (int)t * 6 + (int)r, Name = name, Desc = desc, Wood = wood, Gold = gold, Food = food,
            TrainTicks = sec * TPS, Hp = hp * 10, Atk = atk * 10, Cooldown = cd, Range = range * One / 100,
            Speed = speed * One / 100 / TPS, Sight = sight, Armor = armor, Radius = radius * One / 100,
        };
        d.Class = r switch { Role.Worker => ArmorClass.Worker, Role.Melee => ArmorClass.Infantry, Role.Ranged => ArmorClass.Ranged,
            Role.Heavy => ArmorClass.Heavy, Role.Siege => ArmorClass.Siege, _ => ArmorClass.Support };
        // The counter triangle every tribe shares: melee > heavy > ranged > melee.
        if (r == Role.Melee) d.BonusPct[(int)ArmorClass.Heavy] = 40;
        if (r == Role.Heavy) { d.BonusPct[(int)ArmorClass.Ranged] = 40; d.BonusPct[(int)ArmorClass.Siege] = 40; }
        if (r == Role.Ranged) { d.BonusPct[(int)ArmorClass.Infantry] = 45; d.BonusPct[(int)ArmorClass.Building] = -60; d.ProjSpeed = 14 * One / TPS; }
        if (r is Role.Melee or Role.Heavy) d.BonusPct[(int)ArmorClass.Building] = -35;
        if (r == Role.Siege) d.BonusPct[(int)ArmorClass.Building] = 200;
        return d;
    }

    static UnitDef[] BuildUnits()
    {
        const Tribe G = Tribe.Goats, C = Tribe.Cows, S = Tribe.Sheep, P = Tribe.Pigs, K = Tribe.Chickens;
        var l = new List<UnitDef>
        {
            //                                                                          wood gold fd sec   hp atk cd  rng  spd sgt arm rad
            U(G, Role.Worker,  "Kid Worker", "Gathers, builds and repairs.",              50,   0,  4, 12,  50,  5, 20,  40, 275, 6, 0, 32),
            U(G, Role.Melee,   "Billy Guard", "Steady spear goat. Strong against heavies.",    30,  50,   4,  14, 121,  18,  20,  50, 240,   7,   3,  36),
            U(G, Role.Ranged,  "Bow Goat", "Outranges most fighters. Keep behind the line.",     40,  48,   4,  14,  75,  17,  24, 550, 250,   9,   0,  34),
            U(G, Role.Heavy,   "Ram Knight", "Armoured charger. Its first hit lands much harder.",    50, 102,   7,  22, 214,  26,  22,  55, 310,   7,   5,  46),
            U(G, Role.Siege,   "Goatapult", "Slow long-range catapult that flattens buildings.", 120, 110,  10,  30, 130,  42,  80, 850, 150,   9,   0,  60),
            U(G, Role.Special, "Druid", "Heals nearby wounded allies.",                   40,  90,  4, 20,  70,  0, 20, 400, 245, 8, 0, 34),

            U(C, Role.Worker,  "Farmhand", "Slow but carries half again as much.",          75,   0,   5,  15,  90,   7,  24,  40, 240,   6,   0,  40),
            U(C, Role.Melee,   "Bull Guard", "A wall of beef.",                                55,  84,   8,  20, 210,  27,  26,  55, 218,   7,   4,  48),
            U(C, Role.Ranged,  "Cud Slinger", "Lobs heavy wads of cud.",                      65,  78,   8,  20, 156,  34,  32, 500, 215,   8,   1,  46),
            U(C, Role.Heavy,   "Longhorn", "The toughest unit in the field. Can stampede.",      90, 185,  13,  30, 420,  44,  28,  65, 268,   7,   6,  60),
            U(C, Role.Siege,   "Pat Hurler", "Hurls something unspeakable a very long way.", 150, 140,  12,  34, 200,  52,  88, 850, 140,   9,   0,  66),
            U(C, Role.Special, "Milk Matron", "Heals nearby allies quickly.",             60, 110,   7,  24, 140,   0,  20, 400, 215,   8,   1,  46),

            U(S, Role.Worker,  "Lamb Hand", "Cheap and quick to raise.",                 40,   0,  4, 10,  42,  4, 20,  40, 265, 6, 0, 32),
            U(S, Role.Melee,   "Ewe Militia", "Weak alone, fearsome in a flock.",            20,  30,   3,   9,  74,  10,  20,  45, 235,   7,   2,  32),
            U(S, Role.Ranged,  "Wool Slinger", "Cheap massed missiles.",                     26,  31,   3,   9,  50,  10,  24, 500, 235,   8,   0,  32),
            U(S, Role.Heavy,   "Ironwool", "Steel-plated fleece. Soaks up arrows.",       45,  95,   7,  19, 190,  19,  22,  50, 265,   7,   7,  42),
            U(S, Role.Siege,   "Battering Ram", "An actual ram. Runs headlong into buildings.", 90, 70,  8, 24, 240, 40, 36, 45, 215, 7, 6, 50),
            U(S, Role.Special, "Bellwether", "Its bell speeds up the whole flock.",      40,  80,  4, 18,  85,  0, 20, 400, 250, 8, 1, 36),

            U(P, Role.Worker,  "Truffle Digger", "Nose for gold.",                        45,   0,  4,  12,  58,   5,  20,  40, 255,   6,   0,  34),
            U(P, Role.Melee,   "Hog Brawler", "Tough and mean, a little slow.",               40,  46,   4,  15, 162,  19,  21,  50, 234,   7,   2,  40),
            U(P, Role.Ranged,  "Mud Slinger", "Mud slows whatever it hits.",                45,  52,   4,  15,  93,  17,  26, 510, 230,   8,   0,  38),
            U(P, Role.Heavy,   "Iron Boar", "Tusked charger.",                                60, 104,   7,  23, 272,  30,  24,  55, 285,   7,   4,  50),
            U(P, Role.Siege,   "Slop Mortar", "The best siege weapon in the farmyard.", 110, 110, 12, 28, 140, 44, 76, 900, 150, 9, 0, 62),
            U(P, Role.Special, "Boomer Boar", "Runs in and explodes. Devastating against clumps and walls.", 40, 60,  4, 16, 80, 85, 20, 30, 300, 7, 0, 36),

            U(K, Role.Worker,  "Forager Chick", "Fast and fragile.",                     40,   0,  4, 10,  34,  4, 18,  40, 310, 7, 0, 26),
            U(K, Role.Melee,   "Pecker", "Hatches in pairs. Quick raider.",                  34,  52,   2,  14,  52,   9,  15,  40, 300,   8,   1,  28),
            U(K, Role.Ranged,  "Egg Thrower", "Hatches in pairs. Pelts and retreats.",      40,  56,   2,  14,  38,   8,  20, 480, 300,   9,   0,  28),
            U(K, Role.Heavy,   "War Rooster", "Spurred duelist with blistering speed.",    45, 112,   7,  20, 150,  19,  14,  50, 360,   8,   3,  40),
            U(K, Role.Siege,   "Omelauncher", "Rapid-fire egg artillery.",              110, 100, 10, 28,  95, 25, 48, 800, 170, 9, 0, 54),
            U(K, Role.Special, "Mother Hen", "Nearby allies attack faster.",             40,  85,  4, 18,  70,  0, 20, 400, 290, 9, 0, 34),
        };
        UnitDef D(Tribe t, Role r) => l[(int)t * 6 + (int)r];
        foreach (var t in new[] { G, C, P, K }) { var s = D(t, Role.Siege); s.ProjSpeed = 9 * One / TPS; s.Splash = 130 * One / 100; }
        D(S, Role.Siege).BonusPct[(int)ArmorClass.Building] = 250;
        D(P, Role.Siege).Splash = 160 * One / 100;
        D(K, Role.Siege).Splash = 100 * One / 100;
        D(K, Role.Melee).Batch = D(K, Role.Ranged).Batch = 2;
        D(G, Role.Heavy).ChargePct = 100; D(P, Role.Heavy).ChargePct = 80; D(C, Role.Heavy).ChargePct = 40;
        D(P, Role.Ranged).SlowPct = 25;
        D(G, Role.Special).Aura = Aura.Heal; D(G, Role.Special).AuraPower = 50;     // tenths of HP per second
        D(C, Role.Special).Aura = Aura.Heal; D(C, Role.Special).AuraPower = 80;
        D(S, Role.Special).Aura = Aura.Haste; D(S, Role.Special).AuraPower = 18;
        D(K, Role.Special).Aura = Aura.Frenzy; D(K, Role.Special).AuraPower = 20;
        var boom = D(P, Role.Special); boom.Suicide = true; boom.Splash = 180 * One / 100; boom.BonusPct[(int)ArmorClass.Building] = 120;

        D(G, Role.Heavy).Ability = new() { Name = "Headlong Charge", Desc = "+50% speed and +30% damage for 5s.", SpeedPct = 50, AttackPct = 30, DurationTicks = 100, CooldownTicks = 600 };
        D(C, Role.Heavy).Ability = new() { Name = "Stampede", Desc = "+45% speed and tramples everything it touches for 5s.", SpeedPct = 45, Trample = 60, DurationTicks = 100, CooldownTicks = 700 };
        D(S, Role.Heavy).Ability = new() { Name = "Wool Up", Desc = "+14 armour for 7s.", Armor = 14, DurationTicks = 140, CooldownTicks = 600 };
        D(P, Role.Heavy).Ability = new() { Name = "Hog Wild", Desc = "+45% damage and +20% speed for 6s.", AttackPct = 45, SpeedPct = 20, DurationTicks = 120, CooldownTicks = 640 };
        D(K, Role.Heavy).Ability = new() { Name = "Cockfight", Desc = "+40% damage and +8 armour for 5s.", AttackPct = 40, Armor = 8, DurationTicks = 100, CooldownTicks = 600 };
        return l.ToArray();
    }

    public static readonly BuildingDef[] Buildings =
    {
        new() { Kind = BuildingKind.HQ, Name = "Town Hall", Desc = "Your herd's heart. Fires on nearby enemies. Lose it and you lose the game.", W = 4, H = 4, Hp = 24000, Food = 40, Sight = 9, Trains = new[] { Role.Worker } },
        new() { Kind = BuildingKind.House, Name = "Farm", Desc = "Raises your food cap by 40.", W = 2, H = 2, Wood = 60, Hp = 3000, BuildTicks = 15 * TPS, Food = 40, Sight = 4 },
        new() { Kind = BuildingKind.Mill, Name = "Lumber Mill", Desc = "Drop-off point for wood. Unlocks the Barracks.", W = 2, H = 2, Wood = 80, Hp = 3500, BuildTicks = 16 * TPS, Sight = 5 },
        new() { Kind = BuildingKind.Mine, Name = "Gold Depot", Desc = "Drop-off point for gold.", W = 2, H = 2, Wood = 70, Hp = 3500, BuildTicks = 16 * TPS, Sight = 5 },
        new() { Kind = BuildingKind.Barracks, Name = "Barracks", Desc = "Trains melee fighters, and heavies once unlocked.", W = 3, H = 3, Wood = 130, Gold = 40, Hp = 7000, BuildTicks = 26 * TPS, Sight = 6, Requires = BuildingKind.Mill, Trains = new[] { Role.Melee, Role.Heavy } },
        new() { Kind = BuildingKind.Range, Name = "Archery Range", Desc = "Trains ranged fighters, and siege once unlocked.", W = 3, H = 3, Wood = 130, Gold = 60, Hp = 6000, BuildTicks = 28 * TPS, Sight = 6, Requires = BuildingKind.Barracks, Trains = new[] { Role.Ranged, Role.Siege } },
        new() { Kind = BuildingKind.Academy, Name = "Academy", Desc = "Researches upgrades and trains specialists.", W = 3, H = 3, Wood = 160, Gold = 100, Hp = 6500, BuildTicks = 36 * TPS, Sight = 6, Requires = BuildingKind.Barracks, Trains = new[] { Role.Special } },
        new() { Kind = BuildingKind.Tower, Name = "Watchtower", Desc = "Fires on enemies in range.", W = 2, H = 2, Wood = 90, Gold = 60, Hp = 5500, BuildTicks = 22 * TPS, Sight = 10, Requires = BuildingKind.Mill },
        new() { Kind = BuildingKind.Wall, Name = "Wall", Desc = "Blocks enemy movement.", W = 1, H = 1, Wood = 6, Hp = 5000, BuildTicks = 4 * TPS, Sight = 2 },
        new() { Kind = BuildingKind.Gate, Name = "Gate", Desc = "Lets you and your allies through.", W = 1, H = 1, Wood = 25, Gold = 5, Hp = 5000, BuildTicks = 7 * TPS, Sight = 3 },
    };
    public static BuildingDef Building(BuildingKind k) => Buildings[(int)k];
    public const int TowerRange = 750 * One / 100, TowerAtk = 170, TowerCooldown = 24;

    public static readonly TechDef[] Techs =
    {
        new() { Tech = Tech.Gathering, Name = "Better Baskets", Desc = "Workers carry 25% more.", Wood = 100, Gold = 80, Ticks = 30 * TPS },
        new() { Tech = Tech.Weapons1, Name = "Iron Weapons", Desc = "All units deal 15% more damage.", Wood = 60, Gold = 120, Ticks = 35 * TPS },
        new() { Tech = Tech.Weapons2, Name = "Steel Weapons", Desc = "A further 15% damage.", Wood = 100, Gold = 220, Ticks = 50 * TPS, Requires = Tech.Weapons1 },
        new() { Tech = Tech.Armor1, Name = "Leather Armour", Desc = "All units gain 2 armour.", Wood = 80, Gold = 100, Ticks = 35 * TPS },
        new() { Tech = Tech.Armor2, Name = "Steel Armour", Desc = "A further 3 armour.", Wood = 120, Gold = 200, Ticks = 50 * TPS, Requires = Tech.Armor1 },
        new() { Tech = Tech.Ballistics, Name = "Ballistics", Desc = "Ranged units and towers gain range and 15% damage.", Wood = 80, Gold = 140, Ticks = 40 * TPS },
        new() { Tech = Tech.UnlockHeavy, Name = "Heavy Training", Desc = "Barracks can train heavy units.", Wood = 120, Gold = 150, Ticks = 40 * TPS },
        new() { Tech = Tech.UnlockSiege, Name = "Siegecraft", Desc = "Archery Range can build siege units.", Wood = 150, Gold = 150, Ticks = 45 * TPS },
        new() { Tech = Tech.Unique, Name = "Tribal Secret", Desc = "", Wood = 120, Gold = 160, Ticks = 45 * TPS },
    };
    public static TechDef GetTech(Tech t) => Techs[(int)t];
    public static string TechName(Tech t, Tribe tr) => t == Tech.Unique ? Tribes[(int)tr].UniqueName : Techs[(int)t].Name;
    public static string TechDesc(Tech t, Tribe tr) => t == Tech.Unique ? Tribes[(int)tr].UniqueDesc : Techs[(int)t].Desc;
}
