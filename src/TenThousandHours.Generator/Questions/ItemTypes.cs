namespace TenThousandHours.Questions;

/// <summary>The wiki's item types (the <c>type</c> stat): the groups questions use, and how a question says them.</summary>
internal static class ItemTypes
{
    public const string AssaultRifle = "Assault rifle";
    public const string AssaultCarbine = "Assault carbine";
    public const string SubmachineGun = "Submachine gun";
    public const string LightMachineGun = "Light machine gun";
    public const string MarksmanRifle = "Designated marksman rifle";

    public const string Backpack = "Backpack";
    public const string ChestRig = "Chest rig";
    public const string ArmoredChestRig = "Armored chest rig";

    /// <summary>The cases, wallets and boxes you carry things in (not the secure container).</summary>
    public const string Container = "Container";
    public const string SecureContainer = "Secure container";

    /// <summary>Every type that has a number of slots inside it (what the feed calls <c>capacity</c>).</summary>
    public static readonly string[] SlotHolders = [Backpack, ChestRig, ArmoredChestRig, Container, SecureContainer];

    // Meds, food and grenades (T26).
    public const string Medkit = "Medkit";
    public const string InjuryTreatment = "Injury treatment";
    public const string Injector = "Injector";
    public const string Food = "Food";
    public const string Drink = "Drink";

    /// <summary>Pills and balms: the painkillers.</summary>
    public static readonly string[] Painkillers = ["Pills", "Balm"];

    /// <summary>Everything that can cure something.</summary>
    public static readonly string[] Meds = [Medkit, InjuryTreatment, .. Painkillers, Injector];

    /// <summary>Food and drink: what gives energy and hydration.</summary>
    public static readonly string[] Provisions = [Food, Drink];

    public static readonly string[] Grenades =
        ["Fragmentation grenade", "Impact fragmentation grenade", "Smoke grenade", "Stun grenade", "Gas grenade"];

    public const string Magazine = "Magazine";
    public const string Helmet = "Helmet";

    public static readonly string[] Bullets = ["Round", "Slug"];
    public const string Buckshot = "Buckshot";

    /// <summary>The guns that can fire automatically; the wiki gives the others a meaningless rate of fire.</summary>
    public static readonly string[] AutomaticGuns =
        [AssaultRifle, AssaultCarbine, SubmachineGun, LightMachineGun, MarksmanRifle];

    public static readonly string[] Guns =
        [.. AutomaticGuns, "Bolt-action rifle", "Pistol", "Revolver", "Shotgun", "Revolver shotgun"];

    public static readonly string[] Launchers =
    [
        "Grenade launcher", "Revolver grenade launcher", "Underbarrel grenade launcher", "Rocket launcher",
        "Signal pistol", "Stationary automatic grenade launcher", "Stationary heavy machine gun"
    ];

    public static readonly string[] Foregrips = ["Foregrip"];
    public static readonly string[] PistolGrips = ["Pistol grip"];
    public static readonly string[] Stocks = ["Stock", "Chassis"];
    public static readonly string[] MuzzleDevices = ["Flash hider/muzzle brake", "Suppressor", "Muzzle adapter"];

    /// <summary>Gun parts that are not in the "parts" category.</summary>
    public static readonly string[] OtherParts =
    [
        "Assault scope", "Auxiliary part", "Barrel", "Bipod", "Charging handle", "Compact reflex sight", "Dust cover",
        "Flashlight", "Gas block", "Handguard", "Iron sight", Magazine, "Mount", "Night vision scope", "Receiver",
        "Reflex sight", "Scope", "Slide", "Tactical combo device", "Thermal vision sight"
    ];

    /// <summary>Armor that comes with plates; the plates decide its class.</summary>
    public static readonly string[] PlateCarriers = ["Armor vest", "Armored chest rig"];

    /// <summary>Armor with a class of its own.</summary>
    public static readonly string[] HardArmor =
    [
        Helmet, "Heavy Armor plate", "Light Armor plate", "Additional armor", "Visor", "Heavy Armored mask",
        "Light Armored mask"
    ];

    // Spellings the wiki uses for the same type.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tools"] = "Tool",
        ["Valuables"] = "Valuable",
        ["Flammable materials"] = "Flammable material",
        ["Quest Item"] = "Quest item",
        // Duffle bag, Transformer Bag: backpacks that the wiki gives a type of their own.
        ["Bag"] = "Backpack"
    };

    // Only the types that do not read well in lower case.
    private static readonly Dictionary<string, string> Nouns = new(StringComparer.Ordinal)
    {
        ["Additional armor"] = "helmet armor piece",
        ["BattlePass documents"] = "item",
        ["Buckshot"] = "buckshot round",
        ["Currency"] = "item",
        ["Designated marksman rifle"] = "marksman rifle",
        ["Electronics"] = "electronic item",
        ["Extraction intel"] = "item",
        ["Flash hider/muzzle brake"] = "muzzle device",
        ["Food"] = "food",
        ["Goggles"] = "eyewear item",
        ["Injury treatment"] = "medical item",
        ["Medical supply"] = "medical supply item",
        ["Other"] = "item",
        ["Pills"] = "painkiller",
        ["Balm"] = "painkiller",
        ["Tarko figurine"] = "figurine",
        ["Vanity helmet mod"] = "helmet mod"
    };

    public static string Normalize(string type) => Aliases.GetValueOrDefault(type, type);

    /// <summary>How a question names the type: "Which {noun} ...", "this {noun}".</summary>
    public static string GetNoun(string type) => Nouns.GetValueOrDefault(type, type.ToLowerInvariant());
}
