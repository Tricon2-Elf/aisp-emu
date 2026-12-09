using aisp.Common.DAL.Entities;
using aisp.Network;
using aisp.Network.Data;

namespace aisp.Common.Game;

internal enum WardrobeSocketBit : uint
{
    None = 0,
    Head = 1,
    UpperBodyLayer1 = 2,
    UpperBodyLayer2 = 4,
    UpperBodyLayer3 = 8,
    LowerBodyLayer1 = 16,
    LowerBodyLayer2 = 32,
    Hands = 64,
    Socks = 128,
    ShoesSecondary = 256,
    ShoesPrimary = 512,
    Bra = 1024,
    LowerUnderwear = 2048,

    /// <summary>
    /// Seed JSON stores accessory attach IDs / window slots, not bitmasks. The client unequips by
    /// bitwise AND, so those IDs collide with clothing (11 = hat|coat|shirt, 16 = skirt, 51 = hat|coat|skirt|pants).
    /// </summary>
    Headband = 1u << 30,
    Glasses = 1u << 12,
    Wig = 1u << 13,
    Necklace = 1u << 14,
    HairRibbonRight = 1u << 15,
    HairRibbon = 1u << 16,
    RightEarring = 1u << 17,
    LeftEarring = 1u << 18,
    RightHandbag = 1u << 19,
    Handheld = 1u << 19,
    WristPrimary = 1u << 20,
    WristRibbon = 1u << 21,
    Armband = 1u << 22,
    Bracelet = 1u << 23,
    LeftShoulderBand = 1u << 24,
    LeftShoulderBag = 1u << 26,
    Wings = 1u << 27,
    Tail = 1u << 28,
    CostumeHead = 1u << 30,
    HeldItem = 1u << 19,
    KigurumiHead = 1u << 29,
}

internal enum WardrobeCategoryId : uint
{
    None = 0,
    Hat = 0,
    Coat = 1,
    DressShirt = 2,
    TShirt = 3,
    Skirt = 4,
    Pants = 5,
    Gloves = 6,
    Socks = 7,
    Shoes = 8,
    Bra = 9,
    LowerUnderwear = 10,
    Accessory = 11,

    /// <summary>Client furniture tab group (sub_519E60 maps 12-14 → furniture).</summary>
    FurnitureFloor = 12,
    FurnitureWall = 13,
    FurnitureCeiling = 14,

    /// <summary>Drama figure boxes (141xxxxx and 142xxxxx). The client's tab mapping (0x519E60) puts
    /// categories 15 and 16 in a tab group of their own, after fashion (0 to 11) and furniture (12 to 14).</summary>
    DramaFigure = 16,
}

internal static class ItemEntityMapper
{
    // equipment2.csv defines the second clothing range with the same part families.
    // Keep unrelated 410xxxxx assets out of the wardrobe mapping.
    internal static bool IsCosplayWardrobeItem(int itemId) =>
        itemId / 100_000 is >= 400 and <= 409 or 414 or 415 or 416 or 417 or 418 or 422;

    public static uint ResolveBodyspot(int itemId, int storedSocket = 0, string? name = null)
    {
        if (IsDramaFigureItem(itemId))
            return 0;

        if (itemId is >= 10_000_000 and < 200_000_000)
        {
            var derived = DeriveClothingBodyspot(itemId, name);
            if (derived != (uint)WardrobeSocketBit.None)
                return derived;

            var accessory = DeriveAccessoryBodyspot(itemId, storedSocket);
            if (accessory != (uint)WardrobeSocketBit.None)
                return accessory;
        }

        if (storedSocket != 0)
            return (uint)storedSocket;

        return 0;
    }

    public static uint ResolveBodyspot(Item item) =>
        ResolveBodyspot(item.Id, item.Socket, item.Name);

    public static uint ResolveBodyspot(uint itemId) => ResolveBodyspot((int)itemId);

    public static uint ResolveEquipSocket(CharacterEquipSlot slot)
    {
        if (slot.ItemId is < 10_000_000 or >= 200_000_000)
            return ResolveBodyspot((int)slot.ItemId);

        var prefix = slot.ItemId / 100_000;
        if (prefix is >= 100 and <= 107 or >= 400 and <= 407)
            return 0;

        return ResolveBodyspot((int)slot.ItemId);
    }

    private static uint DeriveClothingBodyspot(int itemId, string? name)
    {
        return (itemId / 100_000) switch
        {
            100 or 400 => (uint)WardrobeSocketBit.Head,
            101 or 401 => ResolveUpperBodyBodyspot(name),
            102 or 402 => ResolveLowerBodyBodyspot(itemId, name),
            103 or 403 => (uint)WardrobeSocketBit.Hands,
            104 or 404 => (uint)WardrobeSocketBit.Socks,
            105 or 405 => (uint)WardrobeSocketBit.ShoesPrimary,
            106 or 406 => (uint)WardrobeSocketBit.Bra,
            107 or 407 => (uint)WardrobeSocketBit.LowerUnderwear,
            _ => (uint)WardrobeSocketBit.None,
        };
    }

    private static uint DeriveAccessoryBodyspot(int itemId, int storedSocket)
    {
        var prefix = itemId / 100_000;
        if (prefix is >= 100 and <= 107 or >= 400 and <= 407)
            return (uint)WardrobeSocketBit.None;
        if (IsDramaFigureItem(itemId))
            return (uint)WardrobeSocketBit.None;

        return AccessoryAttachMap.ToSocketBit(itemId, (uint)storedSocket);
    }

    private static uint ResolveUpperBodyBodyspot(string? name)
    {
        // Wiki: 衣装/洋服上１コート, 上２ジャケット, 上３シャツ. Prefix 101 covers all three layers.
        // Aprons are not on the shirt page; they go over a shirt (coat layer).
        if (!string.IsNullOrEmpty(name))
        {
            if (
                name.Contains("エプロン", StringComparison.Ordinal)
                || name.Contains("コート", StringComparison.Ordinal)
                || name.Contains("白衣", StringComparison.Ordinal)
            )
                return (uint)WardrobeSocketBit.UpperBodyLayer1;
            if (
                name.Contains("ジャケット", StringComparison.Ordinal)
                || name.Contains("カーディガン", StringComparison.Ordinal)
                || name.Contains("ブレザー", StringComparison.Ordinal)
                || name.Contains("学ラン", StringComparison.Ordinal)
                || name.Contains("パーカー", StringComparison.Ordinal)
                || name.Contains("スーツ", StringComparison.Ordinal)
            )
                return (uint)WardrobeSocketBit.UpperBodyLayer2;
        }

        return (uint)WardrobeSocketBit.UpperBodyLayer3;
    }

    private static uint ResolveLowerBodyBodyspot(int itemId, string? name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            if (name.Contains("スカート", StringComparison.Ordinal))
                return (uint)WardrobeSocketBit.LowerBodyLayer1;
            if (
                name.Contains("パンツ", StringComparison.Ordinal)
                || name.Contains("ズボン", StringComparison.Ordinal)
                || name.Contains("男性用", StringComparison.Ordinal)
                || name.Contains("ショートパンツ", StringComparison.Ordinal)
                || name.Contains("カブリ", StringComparison.Ordinal)
            )
                return (uint)WardrobeSocketBit.LowerBodyLayer2;
        }

        return itemId == 10200100
            ? (uint)WardrobeSocketBit.LowerBodyLayer2
            : (uint)WardrobeSocketBit.LowerBodyLayer1;
    }

    public static ItemData ToItemBaseListData(
        Item item,
        string? localisedName = null,
        string? localisedDescription = null,
        string? localisedLimitDescription = null
    )
    {
        const string itemDataDefaultDescription = "N/A";
        const string itemDataDefaultLimitDescription = "N/A";
        var id = (uint)item.Id;
        var iconId = (uint)item.IconId;
        var (socket1, socket2) = GetCatalogSockets(item.Id, ResolveBodyspot(item));
        var category = ResolveItemCatalogCategory(item);
        var limitMapKey = ResolveLimitMapKey(item.Id);

        return new ItemData
        {
            Key = id,
            SortedListPriority = id,
            ItemId = id,
            IconId = iconId,
            Name = localisedName ?? item.Name,
            Description = localisedDescription ?? itemDataDefaultDescription,
            LimitDesc = localisedLimitDescription ?? itemDataDefaultLimitDescription,
            Socket1 = socket1,
            Socket2 = socket2,
            Category = category,
            Flags = ResolveItemFlags(item.Id),
            MaxPossessionCount = (ushort)short.MaxValue,
            PlacementTypeId = limitMapKey,
            EmotionId = ResolveHeldActionProfile(item.Id),
        };
    }

    // chr_act_tbl profile keys. Items on the same hand mount can require different poses.
    private static uint ResolveHeldActionProfile(int itemId) =>
        itemId switch
        {
            12200080 => 5, // Fuko's starfish
            12200130 or 12200240 or 12200300 or 42200020 => 3, // Botan, Kotomi's bear, taiyaki, Chibimoth
            >= 12200140 and <= 12200142 => 3, // dango colors, same hug-plush pose
            _ => 0,
        };

    public static uint ResolveInventoryTabCategory(Item item) => ResolveCatalogCategory(item);

    public static uint ResolveInventoryTabCategory(int itemId, string? name = null) =>
        ResolveCatalogCategory(itemId, name, placementFlags: null);

    internal static uint ResolvePersistedCatalogCategory(
        int itemId,
        string? canonicalName,
        FurniturePlacementFlags? placementFlags
    ) => ResolveCatalogCategory(itemId, canonicalName, placementFlags);

    private static uint ResolveItemCatalogCategory(Item item)
    {
        if (IsWardrobeAccessoryItem(item.Id))
            return (uint)WardrobeCategoryId.Accessory;

        if (IsDramaFigureItem(item.Id))
            return (uint)WardrobeCategoryId.DramaFigure;

        return item.CatalogCategory is int persisted
            ? (uint)persisted
            : ResolveCatalogCategory(item);
    }

    private static uint ResolveCatalogCategory(Item item) =>
        ResolveCatalogCategory(item.Id, item.Name, item.Furniture?.PlacementFlags);

    private static uint ResolveCatalogCategory(
        int itemId,
        string? name,
        FurniturePlacementFlags? placementFlags
    )
    {
        if (itemId is < 10_000_000 or >= 200_000_000)
            return (uint)WardrobeCategoryId.None;

        var prefix = itemId / 100_000;

        // Furniture catalog IDs are 11xxxxxx except wardrobe accessory prefixes 112-118 / 122-124.
        // Check this before placement flags so backpacks / wings (114xxxxx) cannot be furniture.
        if (IsWardrobeAccessoryPrefix(prefix))
            return (uint)WardrobeCategoryId.Accessory;

        if (IsDramaFigureItem(itemId))
            return (uint)WardrobeCategoryId.DramaFigure;

        if (placementFlags is { } flags && flags != 0)
            return ResolveFurnitureCategory(flags);

        if (prefix is >= 110 and < 400 or >= 410)
            return (uint)WardrobeCategoryId.FurnitureFloor;

        if (
            !string.IsNullOrEmpty(name)
            && (
                name.Contains("コート", StringComparison.Ordinal)
                || name.Contains("アウター", StringComparison.Ordinal)
            )
        )
            return (uint)WardrobeCategoryId.Coat;

        return prefix switch
        {
            100 or 400 => (uint)WardrobeCategoryId.Hat,
            101 or 401 => ResolveUpperBodyCategory(name),
            102 or 402 => ResolveLowerBodyCategory(itemId, name),
            103 or 403 => (uint)WardrobeCategoryId.Gloves,
            104 or 404 => (uint)WardrobeCategoryId.Socks,
            105 or 405 => (uint)WardrobeCategoryId.Shoes,
            106 or 406 => (uint)WardrobeCategoryId.Bra,
            107 or 407 => (uint)WardrobeCategoryId.LowerUnderwear,
            108 or 408 => (uint)WardrobeCategoryId.Accessory,
            _ => (uint)WardrobeCategoryId.None,
        };
    }

    private static uint ResolveFurnitureCategory(FurniturePlacementFlags flags)
    {
        if ((flags & FurniturePlacementFlags.Floor) != 0)
            return (uint)WardrobeCategoryId.FurnitureFloor;
        if ((flags & FurniturePlacementFlags.Wall) != 0)
            return (uint)WardrobeCategoryId.FurnitureWall;
        if ((flags & FurniturePlacementFlags.Ceiling) != 0)
            return (uint)WardrobeCategoryId.FurnitureCeiling;

        return (uint)WardrobeCategoryId.FurnitureFloor;
    }

    private static uint ResolveUpperBodyCategory(string? name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            if (
                name.Contains("Yシャツ", StringComparison.Ordinal)
                || name.Contains("ワイシャツ", StringComparison.Ordinal)
                || name.Contains("ブラウス", StringComparison.Ordinal)
            )
                return (uint)WardrobeCategoryId.DressShirt;
        }

        return (uint)WardrobeCategoryId.TShirt;
    }

    private static uint ResolveLowerBodyCategory(int itemId, string? name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            if (name.Contains("スカート", StringComparison.Ordinal))
                return (uint)WardrobeCategoryId.Skirt;
            if (
                name.Contains("パンツ", StringComparison.Ordinal)
                || name.Contains("ズボン", StringComparison.Ordinal)
                || name.Contains("男性用", StringComparison.Ordinal)
                || name.Contains("ショートパンツ", StringComparison.Ordinal)
                || name.Contains("カブリ", StringComparison.Ordinal)
            )
                return (uint)WardrobeCategoryId.Pants;
        }

        return itemId == 10200100 ? (uint)WardrobeCategoryId.Pants : (uint)WardrobeCategoryId.Skirt;
    }

    private static (uint Socket1, uint Socket2) GetCatalogSockets(int itemId, uint socket)
    {
        if (itemId / 100_000 is 105 or 405)
            return ((uint)WardrobeSocketBit.ShoesPrimary, (uint)WardrobeSocketBit.ShoesSecondary);

        return (socket, 0);
    }

    internal static bool IsWardrobeAccessoryItem(int itemId) =>
        itemId is >= 10_000_000 and < 200_000_000 && IsWardrobeAccessoryPrefix(itemId / 100_000);

    internal static bool IsFurnitureCatalogCategory(int category) => category is >= 12 and <= 14;

    /// <summary>The drama figure boxes sold as bag items: 141xxxxx for the MEN dolls, 142xxxxx for the WOMEN dolls.</summary>
    internal static bool IsDramaFigureItem(int itemId) => itemId / 100_000 is 141 or 142;

    private static bool IsWardrobeAccessoryPrefix(int prefix) =>
        prefix
            is 108
                or 109
                or 112
                or >= 114
                and <= 118
                or >= 122
                and <= 124
                or 408
                or 409
                or >= 414
                and <= 418
                or 422;

    private static uint ResolveLimitMapKey(int itemId)
    {
        if (itemId is < 10_000_000 or >= 200_000_000)
            return (uint)itemId;

        var prefix = itemId / 100_000;
        return prefix switch
        {
            100
            or 101
            or 102
            or 103
            or 104
            or 105
            or 106
            or 107
            or 108
            or 109
            or 112
            or 114
            or 115
            or 116
            or 117
            or 118
            or 122
            or 123
            or 124 => (uint)prefix,
            400 => 100u,
            401 => 101u,
            402 => 102u,
            403 => 103u,
            404 => 104u,
            405 => 105u,
            406 => 106u,
            407 => 107u,
            408 => 108u,
            409 => 109u,
            414 => 114u,
            415 => 115u,
            416 => 116u,
            417 => 117u,
            418 => 118u,
            422 => 122u,
            _ => 200u,
        };
    }

    private static ItemFlags ResolveItemFlags(int itemId)
    {
        if (itemId is < 10_000_000 or >= 200_000_000)
            return ItemFlags.None;

        return (itemId / 100_000) switch
        {
            101 or 401 => ItemFlags.PermitsUnderwearTop,
            102 or 402 => ItemFlags.PermitsUnderwearBottom,
            106 or 406 => ItemFlags.PermitsUnderwearTop,
            107 or 407 => ItemFlags.PermitsUnderwearBottom,
            _ => ItemFlags.None,
        };
    }
}
