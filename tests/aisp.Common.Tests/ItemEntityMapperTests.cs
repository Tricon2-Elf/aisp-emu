using System.Buffers.Binary;
using aisp.Common.DAL.Entities;
using aisp.Common.Game;
using aisp.Network;
using aisp.Network.Data;

namespace aisp.Common.Tests;

public class ItemEntityMapperTests
{
    [Theory]
    [InlineData(12200080, 60, 5u)] // Fuko's starfish
    [InlineData(12200130, 60, 3u)] // Botan plush
    [InlineData(12200240, 60, 3u)] // Kotomi's teddy bear
    [InlineData(12200300, 60, 3u)] // taiyaki
    [InlineData(42200020, 60, 3u)] // Chibimoth plush
    [InlineData(12200140, 60, 3u)] // chr_act_tbl hug-plush profile, not the ball profile (4)
    [InlineData(12200141, 60, 3u)]
    [InlineData(12200142, 60, 3u)]
    [InlineData(12200140, 1 << 29, 3u)] // previously advertised mask
    [InlineData(12200150, 60, 0u)] // next handheld has its own mesh
    [InlineData(12200060, 60, 0u)]
    public void Held_item_catalog_sends_visible_hand_socket_and_separate_action_profile(
        int id,
        int storedSocket,
        uint profile
    )
    {
        var item = new Item
        {
            Id = id,
            IconId = id,
            Socket = storedSocket,
        };
        var payload = ItemEntityMapper.ToItemBaseListData(item).ToBytes();
        Assert.Equal(1u << 19, BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0x75)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0x79)));
        Assert.Equal(profile, BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0x44D)));
    }

    [Theory]
    [InlineData(40100000, 0, 8u, 3u)]
    [InlineData(40200000, 0, 16u, 4u)]
    [InlineData(40300000, 0, 64u, 6u)]
    [InlineData(40400000, 0, 128u, 7u)]
    [InlineData(40500000, 0, 512u, 8u)]
    [InlineData(40600000, 0, 1024u, 9u)]
    [InlineData(40700000, 0, 2048u, 10u)]
    [InlineData(40800000, 11, 4096u, 11u)]
    [InlineData(40900000, 51, 8192u, 11u)]
    [InlineData(41400000, 26, 67108864u, 11u)]
    public void Second_clothing_range_uses_wardrobe_categories(
        int id,
        int storedSocket,
        uint socket,
        uint category
    )
    {
        var item = new Item
        {
            Id = id,
            Name = "N/A",
            Socket = storedSocket,
            IconId = id,
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(socket, data.Socket1);
        Assert.Equal(category, data.Category);
        Assert.Equal((uint)id, data.ItemId);
    }

    [Fact]
    public void Second_range_does_not_reclassify_furniture_assets()
    {
        Assert.False(ItemEntityMapper.IsCosplayWardrobeItem(41000000));
        Assert.Equal(12u, ItemEntityMapper.ResolveInventoryTabCategory(41000000));
    }

    [Theory]
    [InlineData(40100040, 8u, 0u, 3u, 101u, ItemFlags.PermitsUnderwearTop)]
    [InlineData(40200040, 16u, 0u, 4u, 102u, ItemFlags.PermitsUnderwearBottom)]
    [InlineData(40500010, 512u, 256u, 8u, 105u, ItemFlags.None)]
    public void Koko_casual_items_keep_asset_ids_and_use_clothing_metadata(
        int id,
        uint socket1,
        uint socket2,
        uint category,
        uint placement,
        ItemFlags flags
    )
    {
        var item = new Item
        {
            Id = id,
            Name = "N/A",
            IconId = id,
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal((uint)id, data.ItemId);
        Assert.Equal((uint)id, data.IconId);
        Assert.Equal(socket1, data.Socket1);
        Assert.Equal(socket2, data.Socket2);
        Assert.Equal(category, data.Category);
        Assert.Equal(category, ItemEntityMapper.ResolveInventoryTabCategory(item));
        Assert.Equal(placement, data.PlacementTypeId);
        Assert.Equal(flags, data.Flags);
        Assert.Equal(
            0u,
            ItemEntityMapper.ResolveEquipSocket(new CharacterEquipSlot { ItemId = (uint)id })
        );
    }

    [Theory]
    [InlineData(10100220, 8)] // shirt
    [InlineData(10200100, 32)] // pants
    [InlineData(10200000, 16)] // skirt
    [InlineData(10400030, 128)] // socks
    [InlineData(10500070, 512)] // shoes (primary wardrobe slot)
    [InlineData(10000010, 1)] // hat
    public void ResolveBodyspot_maps_clothing_to_client_slot_dockets(int itemId, uint expected)
    {
        Assert.Equal(expected, ItemEntityMapper.ResolveBodyspot(itemId));
    }

    [Theory]
    [InlineData(10100320, "女性用シャツ紫色", 8)]
    [InlineData(10100340, "外神田ショップエプロン", 2)]
    [InlineData(10100341, "調理部のエプロン(ひよこ)", 2)]
    [InlineData(10100310, "黒コート♂", 2)]
    [InlineData(10100260, "風見学園本校・女子ジャケット♀", 4)]
    public void ResolveBodyspot_splits_101_prefix_by_wiki_upper_layer(
        int itemId,
        string name,
        uint expected
    )
    {
        var item = new Item
        {
            Id = itemId,
            Socket = 8,
            Name = name,
        };
        Assert.Equal(expected, ItemEntityMapper.ResolveBodyspot(item));
    }

    [Fact]
    public void ResolveBodyspot_ignores_stored_socket_for_clothing()
    {
        var item = new Item
        {
            Id = 10500070,
            Socket = 16,
            Name = "テスト靴",
        };
        Assert.Equal(512u, ItemEntityMapper.ResolveBodyspot(item));
    }

    [Theory]
    [InlineData(10100220)] // shirt
    [InlineData(10200100)] // pants
    [InlineData(10400030)] // socks
    [InlineData(10500070)] // shoes
    public void ResolveEquipSocket_sends_zero_for_clothing_so_client_uses_catalog_bodyspot(
        uint itemId
    )
    {
        var slot = new CharacterEquipSlot(0, itemId);
        Assert.Equal(0u, ItemEntityMapper.ResolveEquipSocket(slot));
    }

    [Fact]
    public void ResolveEquipSocket_keeps_114_wings_backpacks_and_tails_on_distinct_cells()
    {
        var backpack = new CharacterEquipSlot(
            (byte)CharacterEquipmentSlotIndex.LeftShoulderBag,
            11400020
        );
        var wings = new CharacterEquipSlot((byte)CharacterEquipmentSlotIndex.Wings, 11400001);
        var tail = new CharacterEquipSlot((byte)CharacterEquipmentSlotIndex.Tail, 11400070);

        Assert.Equal(
            (uint)WardrobeSocketBit.LeftShoulderBag,
            ItemEntityMapper.ResolveEquipSocket(backpack)
        );
        Assert.Equal((uint)WardrobeSocketBit.Wings, ItemEntityMapper.ResolveEquipSocket(wings));
        Assert.Equal((uint)WardrobeSocketBit.Tail, ItemEntityMapper.ResolveEquipSocket(tail));
        Assert.Equal(1u << 28, ItemEntityMapper.ResolveEquipSocket(tail));
        Assert.NotEqual(1u << 25, ItemEntityMapper.ResolveEquipSocket(tail));
        Assert.NotEqual(
            ItemEntityMapper.ResolveEquipSocket(backpack),
            ItemEntityMapper.ResolveEquipSocket(wings)
        );
        Assert.NotEqual(
            ItemEntityMapper.ResolveEquipSocket(wings),
            ItemEntityMapper.ResolveEquipSocket(tail)
        );
    }

    [Fact]
    public void ToItemBaseListData_sets_dual_shoe_catalog_sockets()
    {
        var item = new Item
        {
            Id = 10500070,
            Socket = 0,
            Name = "テスト靴",
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(512u, data.Socket1);
        Assert.Equal(256u, data.Socket2);
        Assert.Equal(8u, data.Category);
    }

    [Fact]
    public void ToItemBaseListData_sets_socket2_zero_for_single_slot_clothing()
    {
        var item = new Item
        {
            Id = 10100220,
            Socket = 0,
            Name = "テストシャツ",
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(8u, data.Socket1);
        Assert.Equal(0u, data.Socket2);
    }

    [Fact]
    public void ToItemBaseListData_uses_runtime_head_bodyspot_for_hats()
    {
        var item = new Item
        {
            Id = 10000050,
            Socket = 10,
            Name = "保護帽",
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(1u, data.Socket1);
        Assert.Equal(0u, data.Socket2);
        Assert.Equal(0u, data.Category);
    }

    [Theory]
    [InlineData(10100220, 101)]
    [InlineData(10500070, 105)]
    [InlineData(10000050, 100)]
    [InlineData(10800000, 108)]
    [InlineData(10900000, 109)]
    [InlineData(11200000, 112)]
    [InlineData(11400020, 114)]
    [InlineData(11600060, 116)]
    [InlineData(11700020, 117)]
    [InlineData(11800030, 118)]
    public void ToItemBaseListData_sets_limit_map_key_for_wardrobe_equip_checks(
        int itemId,
        uint expectedKey
    )
    {
        var item = new Item
        {
            Id = itemId,
            Socket = 0,
            Name = "test",
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(expectedKey, data.PlacementTypeId);
    }

    [Theory]
    [InlineData(10100220, 3)] // shirt
    [InlineData(10200100, 5)] // pants
    [InlineData(10200000, 4)] // skirt
    [InlineData(10400030, 7)] // socks
    [InlineData(10500070, 8)] // shoes
    [InlineData(10600000, 9)] // bra
    [InlineData(10800000, 11)] // accessory
    [InlineData(11400020, 11)] // backpack / wings
    [InlineData(11600060, 11)] // necklace
    [InlineData(11700020, 11)] // head accessory (hat cell)
    [InlineData(11800030, 11)] // mask (hat cell)
    public void ToItemBaseListData_maps_wardrobe_category_by_item_type(
        int itemId,
        uint expectedCategory
    )
    {
        var item = new Item
        {
            Id = itemId,
            Socket = 0,
            Name = "test",
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(expectedCategory, data.Category);
    }

    [Fact]
    public void ResolveBodyspot_uses_stored_socket_for_accessories()
    {
        var item = new Item
        {
            Id = 10800000,
            Socket = 11,
            Name = "ふちなしメガネ",
        };
        Assert.Equal((uint)WardrobeSocketBit.Glasses, ItemEntityMapper.ResolveBodyspot(item));
    }

    [Theory]
    [InlineData(10800000, 11, (uint)WardrobeSocketBit.Glasses)]
    [InlineData(10800080, 15, (uint)WardrobeSocketBit.LeftEarring)]
    [InlineData(10800150, 16, (uint)WardrobeSocketBit.RightEarring)]
    [InlineData(10899999, 23, (uint)WardrobeSocketBit.Bracelet)]
    [InlineData(10900000, 51, (uint)WardrobeSocketBit.Wig)]
    [InlineData(10930050, 11, (uint)WardrobeSocketBit.Wig)]
    [InlineData(11600060, 12, (uint)WardrobeSocketBit.Necklace)]
    [InlineData(11600010, 0, (uint)WardrobeSocketBit.Necklace)]
    [InlineData(11700020, 14, (uint)WardrobeSocketBit.Head)]
    [InlineData(11800030, 11, (uint)WardrobeSocketBit.Head)]
    [InlineData(11200000, 0, (uint)WardrobeSocketBit.RightHandbag)]
    public void ResolveBodyspot_maps_accessory_seed_ids_to_one_hot_bits(
        int itemId,
        int storedSocket,
        uint expectedBit
    )
    {
        const uint clothingMask = 1 | 2 | 4 | 8 | 16 | 32 | 64 | 128 | 256 | 512 | 1024 | 2048;
        var bit = ItemEntityMapper.ResolveBodyspot(itemId, storedSocket);
        Assert.Equal(expectedBit, bit);
        // 117/118 share the hat/head clothing bit so they replace a worn hat.
        Assert.Equal(0u, bit & (clothingMask & ~expectedBit));
        Assert.Equal(0u, bit & (1u << 26));
    }

    [Theory]
    [InlineData(10200100, 32u)] // pants
    [InlineData(10700020, 2048u)] // lower underwear
    public void ToItemBaseListData_keeps_lower_body_sockets_separate(
        int itemId,
        uint expectedSocket
    )
    {
        var item = new Item
        {
            Id = itemId,
            Socket = 0,
            Name = "test",
        };
        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(expectedSocket, data.Socket1);
        Assert.Equal(0u, data.Socket2);
    }

    [Fact]
    public void ToItemBaseListData_sets_modesty_coverage_flags_for_upper_and_lower_clothing()
    {
        var top = new Item
        {
            Id = 10100220,
            Socket = 0,
            Name = "テストシャツ",
        };
        var bottom = new Item
        {
            Id = 10200100,
            Socket = 0,
            Name = "テストパンツ",
        };
        var bra = new Item
        {
            Id = 10600000,
            Socket = 0,
            Name = "テストブラ",
        };
        var underwear = new Item
        {
            Id = 10700020,
            Socket = 0,
            Name = "テスト下着",
        };
        var hat = new Item
        {
            Id = 10000050,
            Socket = 10,
            Name = "保護帽",
        };

        var topData = ItemEntityMapper.ToItemBaseListData(top);
        var bottomData = ItemEntityMapper.ToItemBaseListData(bottom);
        var braData = ItemEntityMapper.ToItemBaseListData(bra);
        var underwearData = ItemEntityMapper.ToItemBaseListData(underwear);
        var hatData = ItemEntityMapper.ToItemBaseListData(hat);

        Assert.True((topData.Flags & ItemFlags.PermitsUnderwearTop) != 0);
        Assert.True((bottomData.Flags & ItemFlags.PermitsUnderwearBottom) != 0);
        Assert.True((braData.Flags & ItemFlags.PermitsUnderwearTop) != 0);
        Assert.True((underwearData.Flags & ItemFlags.PermitsUnderwearBottom) != 0);
        Assert.Equal(ItemFlags.None, hatData.Flags);
    }

    [Theory]
    [InlineData(FurniturePlacementFlags.Floor, 12u)]
    [InlineData(FurniturePlacementFlags.Wall, 13u)]
    [InlineData(FurniturePlacementFlags.Ceiling, 14u)]
    public void ToItemBaseListData_maps_furniture_to_wardrobe_furniture_categories(
        FurniturePlacementFlags flags,
        uint expectedCategory
    )
    {
        var item = new Item
        {
            Id = 11_000_000,
            Socket = 0,
            Name = "テスト家具",
            Furniture = new Furniture
            {
                ItemId = 11_000_000,
                PlacementFlags = flags,
                Type = 0,
            },
        };

        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(expectedCategory, data.Category);
    }

    [Fact]
    public void ToItemBaseListData_furniture_without_row_defaults_to_floor_category()
    {
        var item = new Item
        {
            Id = 11_000_590,
            Socket = 0,
            Name = "テスト家具",
        };

        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal(12u, data.Category);
    }

    [Theory]
    [InlineData(11400020, 26, (uint)WardrobeSocketBit.LeftShoulderBag)]
    [InlineData(11400001, 26, (uint)WardrobeSocketBit.Wings)]
    [InlineData(11400150, 0, (uint)WardrobeSocketBit.Wings)]
    [InlineData(11400070, 27, (uint)WardrobeSocketBit.Tail)]
    [InlineData(11400070, 26, (uint)WardrobeSocketBit.Tail)]
    public void ResolveBodyspot_maps_114_backpacks_wings_and_tails(
        int itemId,
        int storedSocket,
        uint expectedBit
    )
    {
        Assert.Equal(expectedBit, ItemEntityMapper.ResolveBodyspot(itemId, storedSocket));
    }

    [Fact]
    public void ToItemBaseListData_keeps_114_backpacks_as_accessories_even_when_persisted_as_furniture()
    {
        var item = new Item
        {
            Id = 11400020,
            Socket = 26,
            Name = "スクールリュック",
            CatalogCategory = (int)WardrobeCategoryId.FurnitureFloor,
            Furniture = new Furniture
            {
                ItemId = 11400020,
                PlacementFlags = FurniturePlacementFlags.Floor,
                Type = 0,
            },
        };

        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal((uint)WardrobeCategoryId.Accessory, data.Category);
        Assert.Equal((uint)WardrobeSocketBit.LeftShoulderBag, data.Socket1);
        Assert.Equal(114u, data.PlacementTypeId);
        Assert.Equal(
            (uint)WardrobeCategoryId.Accessory,
            ItemEntityMapper.ResolveInventoryTabCategory(item)
        );
    }

    [Theory]
    [InlineData(14100000)]
    [InlineData(14100011)]
    [InlineData(14200000)]
    [InlineData(14200011)]
    public void Drama_figure_boxes_take_the_figure_tab(int itemId)
    {
        Assert.True(ItemEntityMapper.IsDramaFigureItem(itemId));
        Assert.Equal(
            (uint)WardrobeCategoryId.DramaFigure,
            ItemEntityMapper.ResolveInventoryTabCategory(itemId)
        );

        var data = ItemEntityMapper.ToItemBaseListData(
            new Item
            {
                Id = itemId,
                Socket = 0,
                Name = "テストフィギュア",
            }
        );
        Assert.Equal((uint)WardrobeCategoryId.DramaFigure, data.Category);
        Assert.Equal(0u, data.Socket1);
        Assert.Equal(ItemFlags.None, data.Flags);
        Assert.False(ItemEntityMapper.IsFurnitureCatalogCategory((int)data.Category));
    }

    [Fact]
    public void ToItemBaseListData_keeps_141_figure_boxes_off_the_furniture_tab_even_when_persisted_as_furniture()
    {
        var item = new Item
        {
            Id = 14100000,
            Socket = 0,
            Name = "長身+りりしいモデル",
            CatalogCategory = (int)WardrobeCategoryId.FurnitureFloor,
        };

        var data = ItemEntityMapper.ToItemBaseListData(item);
        Assert.Equal((uint)WardrobeCategoryId.DramaFigure, data.Category);
        Assert.Equal(
            (uint)WardrobeCategoryId.DramaFigure,
            ItemEntityMapper.ResolveInventoryTabCategory(item)
        );
    }
}
