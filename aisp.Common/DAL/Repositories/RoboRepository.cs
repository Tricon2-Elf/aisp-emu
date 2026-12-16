using aisp.Common.DAL.Entities;
using aisp.Common.Game;
using aisp.Network;
using aisp.Network.Data;
using Microsoft.EntityFrameworkCore;

namespace aisp.Common.DAL.Repositories;

public interface IRoboRepository
{
    Task<bool> ExistsAsync(int characterId, uint roboId, CancellationToken ct = default);
    Task<RoboData?> GetAsync(int characterId, uint roboId, CancellationToken ct = default);
    Task<IReadOnlyList<RoboData>> GetAllAsync(int characterId, CancellationToken ct = default);
    Task<IReadOnlyList<uint>> GetRoboIdsByStateAsync(
        int characterId,
        RoboState state,
        CancellationToken ct = default
    );
    Task SetStateAsync(
        int characterId,
        IReadOnlyCollection<uint> roboIds,
        RoboState state,
        CancellationToken ct = default
    );
    Task<RoboEquipReplaceResult?> ReplaceEquipmentAsync(
        int characterId,
        uint roboId,
        IReadOnlyList<ItemEquipEntry> equips,
        CancellationToken ct = default
    );
    Task<bool> ReplaceDistributedStatusPointsAsync(
        int characterId,
        uint roboId,
        IReadOnlyList<uint> values,
        CancellationToken ct = default
    );
    Task UpsertAsync(int characterId, RoboData robo, CancellationToken ct = default);

    /// <summary>
    /// Returns equipped items to character inventory, applies starter clothing, renames the doll,
    /// and updates character personality plus this doll's model/hairstyle. Returns false if missing.
    /// </summary>
    Task<bool> ResetEquipmentAndRenameAsync(
        int characterId,
        uint roboId,
        string name,
        CharadollPersonality personality,
        CancellationToken ct = default
    );
}

public sealed class RoboRepository(MainContext db) : IRoboRepository
{
    private const uint ObjectIdBase = 2_000_000_000u;
    private const uint MaximumRobosPerCharacter = 10;
    private const uint MaximumClientObjectId = int.MaxValue;

    public static uint GetObjectId(uint ownerCharacterId, uint roboId)
    {
        if (roboId is 0 or > MaximumRobosPerCharacter)
            throw new ArgumentOutOfRangeException(
                nameof(roboId),
                roboId,
                $"Robo IDs must be between 1 and {MaximumRobosPerCharacter}."
            );

        var objectId = checked(
            ObjectIdBase + checked(ownerCharacterId * MaximumRobosPerCharacter) + roboId - 1
        );
        if (objectId > MaximumClientObjectId)
            throw new ArgumentOutOfRangeException(
                nameof(ownerCharacterId),
                ownerCharacterId,
                "Character ID is too large for the client object-ID namespace."
            );

        return objectId;
    }

    public static bool TryGetRoboId(uint ownerCharacterId, uint objectId, out uint roboId)
    {
        var firstObjectId =
            (ulong)ObjectIdBase + (ulong)ownerCharacterId * MaximumRobosPerCharacter;
        if (firstObjectId > MaximumClientObjectId || (ulong)objectId < firstObjectId)
        {
            roboId = 0;
            return false;
        }

        var offset = (ulong)objectId - firstObjectId;
        if (offset >= MaximumRobosPerCharacter)
        {
            roboId = 0;
            return false;
        }

        roboId = checked((uint)offset + 1);
        return true;
    }

    public Task<bool> ExistsAsync(int characterId, uint roboId, CancellationToken ct = default)
    {
        return db
            .Robos.AsNoTracking()
            .AnyAsync(x => x.CharacterId == characterId && x.RoboId == roboId, ct);
    }

    public async Task<RoboData?> GetAsync(
        int characterId,
        uint roboId,
        CancellationToken ct = default
    )
    {
        var entity = await WithDetails(db.Robos.AsNoTracking())
            .SingleOrDefaultAsync(x => x.CharacterId == characterId && x.RoboId == roboId, ct);
        return entity is null ? null : ToRoboData(entity);
    }

    public async Task<IReadOnlyList<RoboData>> GetAllAsync(
        int characterId,
        CancellationToken ct = default
    )
    {
        var entities = await WithDetails(db.Robos.AsNoTracking())
            .Where(x => x.CharacterId == characterId)
            .OrderBy(x => x.RoboId)
            .ToListAsync(ct);
        return entities.Select(ToRoboData).ToList();
    }

    public async Task<IReadOnlyList<uint>> GetRoboIdsByStateAsync(
        int characterId,
        RoboState state,
        CancellationToken ct = default
    )
    {
        return await db
            .Robos.AsNoTracking()
            .Where(x => x.CharacterId == characterId && x.State == (uint)state)
            .Select(x => x.RoboId)
            .ToListAsync(ct);
    }

    public async Task SetStateAsync(
        int characterId,
        IReadOnlyCollection<uint> roboIds,
        RoboState state,
        CancellationToken ct = default
    )
    {
        if (roboIds.Count == 0)
            return;

        var entities = await db
            .Robos.Where(x => x.CharacterId == characterId && roboIds.Contains(x.RoboId))
            .ToListAsync(ct);
        if (entities.Count == 0)
            return;

        var now = DateTime.UtcNow;
        foreach (var entity in entities)
        {
            entity.State = (uint)state;
            entity.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<RoboEquipReplaceResult?> ReplaceEquipmentAsync(
        int characterId,
        uint roboId,
        IReadOnlyList<ItemEquipEntry> equips,
        CancellationToken ct = default
    )
    {
        if (equips.Count > CharaData.EquipmentSlotCount)
            throw new InvalidDataException(
                $"Robo equipment cannot contain more than {CharaData.EquipmentSlotCount} entries."
            );

        var entity = await WithDetails(db.Robos)
            .SingleOrDefaultAsync(x => x.CharacterId == characterId && x.RoboId == roboId, ct);
        if (entity is null)
            return null;

        var newBySlot = new Dictionary<byte, ItemEquipEntry>();
        foreach (var equip in equips)
        {
            if (
                equip.ItemId == 0
                || !EquipSlotMapper.TryResolveSlotIndex(
                    equip.ItemId,
                    equip.SocketBit,
                    out var slotIndex
                )
            )
                continue;

            var socket = ItemEntityMapper.ResolveBodyspot(
                (int)equip.ItemId,
                storedSocket: (int)equip.SocketBit
            );
            newBySlot[slotIndex] = socket == 0 ? equip : new ItemEquipEntry(equip.ItemId, socket);
        }

        var removed = new List<EquippedItemChange>();
        var pendingAdds = new List<(byte SlotIndex, ItemEquipEntry Equip)>();

        foreach (var row in entity.Equipment)
        {
            if (row.ItemId == 0)
                continue;

            if (
                newBySlot.TryGetValue(row.SlotIndex, out var replacement)
                && replacement.ItemId == row.ItemId
            )
                continue;

            removed.Add(
                new EquippedItemChange(
                    (int)row.ItemId,
                    ItemName: null,
                    ItemEntityMapper.ResolveBodyspot((int)row.ItemId, storedSocket: (int)row.Socket)
                )
            );
        }

        foreach (var (slotIndex, equip) in newBySlot)
        {
            var old = entity.Equipment.FirstOrDefault(e => e.SlotIndex == slotIndex);
            if (old is not null && old.ItemId == equip.ItemId)
                continue;

            pendingAdds.Add((slotIndex, equip));
        }

        var addedItemIds = pendingAdds.Select(x => (int)x.Equip.ItemId).Distinct().ToList();
        var addedItemsById = await db
            .Items.Where(i => addedItemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, ct);

        var added = new List<EquippedItemChange>(pendingAdds.Count);
        foreach (var (_, equip) in pendingAdds)
        {
            var equipItemId = (int)equip.ItemId;
            addedItemsById.TryGetValue(equipItemId, out var item);
            var socket = ItemEntityMapper.ResolveBodyspot(
                equipItemId,
                storedSocket: item?.Socket ?? (int)equip.SocketBit,
                name: item?.Name
            );
            if (socket == 0)
                socket = equip.SocketBit;
            added.Add(new EquippedItemChange(equipItemId, item?.Name, socket));
        }

        var changedItemIds = removed
            .Select(x => x.ItemId)
            .Concat(added.Select(x => x.ItemId))
            .Distinct()
            .ToList();
        var inventoryByItemId = await db
            .CharacterInventories.Where(i =>
                i.CharacterId == characterId && changedItemIds.Contains(i.ItemId)
            )
            .ToDictionaryAsync(i => i.ItemId, ct);

        // Shared wardrobe: pieces may come from bag, from this Robo's removed slots, or from the
        // owner's currently worn avatar equipment. Client wardrobe UI treats all three as owned.
        var avatarEquipment = await db
            .CharacterEquipments.Include(e => e.Item)
            .Where(e => e.CharacterId == characterId)
            .ToListAsync(ct);

        var availableByItemId = inventoryByItemId.ToDictionary(x => x.Key, x => x.Value.Quantity);
        foreach (var change in removed)
            availableByItemId[change.ItemId] =
                availableByItemId.GetValueOrDefault(change.ItemId) + 1;
        foreach (var row in avatarEquipment.Where(e => e.ItemId > 0))
            availableByItemId[row.ItemId] = availableByItemId.GetValueOrDefault(row.ItemId) + 1;

        var requiredByItemId = pendingAdds
            .GroupBy(x => (int)x.Equip.ItemId)
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var (itemId, required) in requiredByItemId)
        {
            if (availableByItemId.GetValueOrDefault(itemId) < required)
                throw new InvalidOperationException(
                    $"Character {characterId} does not own required quantity of item {itemId} for Robo {roboId}."
                );
        }

        foreach (var change in removed)
        {
            if (inventoryByItemId.TryGetValue(change.ItemId, out var existingInventory))
            {
                existingInventory.Quantity += 1;
            }
            else
            {
                existingInventory = new CharacterInventory
                {
                    CharacterId = characterId,
                    ItemId = change.ItemId,
                    Quantity = 1,
                };
                db.CharacterInventories.Add(existingInventory);
                inventoryByItemId[change.ItemId] = existingInventory;
            }
        }

        var avatarRemoved = new List<EquippedItemChange>();
        foreach (var (itemId, required) in requiredByItemId)
        {
            var stillNeeded = required;
            if (inventoryByItemId.TryGetValue(itemId, out var inventory))
            {
                var take = Math.Min(inventory.Quantity, stillNeeded);
                inventory.Quantity -= take;
                stillNeeded -= take;
                if (inventory.Quantity <= 0)
                {
                    db.CharacterInventories.Remove(inventory);
                    inventoryByItemId.Remove(itemId);
                }
            }

            while (stillNeeded > 0)
            {
                var avatarRow = avatarEquipment.FirstOrDefault(e => e.ItemId == itemId);
                if (avatarRow is null)
                    throw new InvalidOperationException(
                        $"Character {characterId} does not own required quantity of item {itemId} for Robo {roboId}."
                    );

                avatarRemoved.Add(
                    new EquippedItemChange(
                        avatarRow.ItemId,
                        avatarRow.Item?.Name,
                        ItemEntityMapper.ResolveBodyspot(
                            avatarRow.ItemId,
                            storedSocket: avatarRow.Item?.Socket ?? 0,
                            name: avatarRow.Item?.Name
                        )
                    )
                );
                db.CharacterEquipments.Remove(avatarRow);
                avatarEquipment.Remove(avatarRow);
                stillNeeded--;
            }
        }

        foreach (var row in entity.Equipment)
        {
            if (newBySlot.TryGetValue(row.SlotIndex, out var equip))
            {
                row.ItemId = equip.ItemId;
                row.Socket = equip.SocketBit;
            }
            else
            {
                row.ItemId = 0;
                row.Socket = 0;
            }
        }

        entity.UpdatedAt = DateTime.UtcNow;
        if (!await CharacterInventoryRepository.TrySaveChangesAsync(db, ct))
            return null;

        var countsByItemId = await db
            .CharacterInventories.Where(i =>
                i.CharacterId == characterId && changedItemIds.Contains(i.ItemId)
            )
            .ToDictionaryAsync(i => i.ItemId, i => i.Quantity, ct);

        foreach (var itemId in changedItemIds)
        {
            if (!countsByItemId.ContainsKey(itemId))
                countsByItemId[itemId] = 0;
        }

        return new RoboEquipReplaceResult(
            ToRoboData(entity),
            new EquipReplaceResult(removed, added, countsByItemId),
            avatarRemoved
        );
    }

    public async Task<bool> ReplaceDistributedStatusPointsAsync(
        int characterId,
        uint roboId,
        IReadOnlyList<uint> values,
        CancellationToken ct = default
    )
    {
        if (values.Count != RoboData.DistributedStatusPointCount)
            throw new ArgumentException(
                $"Exactly {RoboData.DistributedStatusPointCount} distributed status-point values are required.",
                nameof(values)
            );

        var entity = await db
            .Robos.Include(x => x.DistributedStatusPoints)
            .SingleOrDefaultAsync(x => x.CharacterId == characterId && x.RoboId == roboId, ct);
        if (entity is null)
            return false;

        var previouslyDistributed = entity.DistributedStatusPoints.Aggregate(
            0UL,
            (total, point) => total + point.Value
        );
        var newlyDistributed = values.Aggregate(0UL, (total, value) => total + value);
        var totalBudget = (ulong)entity.AvailableStatusPoints + previouslyDistributed;
        if (newlyDistributed > totalBudget)
            return false;

        entity.AvailableStatusPoints = checked((uint)(totalBudget - newlyDistributed));
        for (byte index = 0; index < RoboData.DistributedStatusPointCount; index++)
        {
            var row = entity.DistributedStatusPoints.Single(x => x.StatusIndex == index);
            row.Value = values[index];
        }

        entity.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task UpsertAsync(int characterId, RoboData robo, CancellationToken ct = default)
    {
        Validate(characterId, robo);

        var entity = await WithDetails(db.Robos)
            .SingleOrDefaultAsync(x => x.CharacterId == characterId && x.RoboId == robo.RoboId, ct);
        var now = DateTime.UtcNow;
        if (entity is null)
        {
            entity = new Robo
            {
                CharacterId = characterId,
                RoboId = robo.RoboId,
                CreatedAt = now,
                TpsBattleData = new RoboTpsBattleData
                {
                    CharacterId = characterId,
                    RoboId = robo.RoboId,
                },
            };
            db.Robos.Add(entity);
        }

        CopyScalarData(entity, robo);
        SynchronizeEquipment(entity, robo.Character.Equips);
        SynchronizeItemUseEffects(entity, robo.ItemUseEffects);
        SynchronizeBattleAbilities(entity.TpsBattleData, robo.Character.Battle);
        SynchronizeDistributedStatusPoints(entity, robo.DistributedStatusPoints);
        entity.UpdatedAt = now;

        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> ResetEquipmentAndRenameAsync(
        int characterId,
        uint roboId,
        string name,
        CharadollPersonality personality,
        CancellationToken ct = default
    )
    {
        if (personality is not (CharadollPersonality.Active or CharadollPersonality.Quiet))
            throw new ArgumentOutOfRangeException(
                nameof(personality),
                personality,
                "Portal doll reset requires Active or Quiet personality."
            );

        var entity = await WithDetails(db.Robos)
            .Include(x => x.Character)
            .SingleOrDefaultAsync(x => x.CharacterId == characterId && x.RoboId == roboId, ct);
        if (entity is null)
            return false;

        var unequippedItemIds = entity
            .Equipment.Where(row => row.ItemId != 0)
            .Select(row => (int)row.ItemId)
            .ToList();

        var inventoryByItemId = await db
            .CharacterInventories.Where(i =>
                i.CharacterId == characterId && unequippedItemIds.Contains(i.ItemId)
            )
            .ToDictionaryAsync(i => i.ItemId, ct);

        foreach (var itemId in unequippedItemIds)
        {
            if (inventoryByItemId.TryGetValue(itemId, out var existingInventory))
            {
                existingInventory.Quantity += 1;
            }
            else
            {
                existingInventory = new CharacterInventory
                {
                    CharacterId = characterId,
                    ItemId = itemId,
                    Quantity = 1,
                };
                db.CharacterInventories.Add(existingInventory);
                inventoryByItemId[itemId] = existingInventory;
            }
        }

        SynchronizeEquipment(
            entity,
            DefaultClothingItems.Female.Select(itemId => new ItemSlotInfo((uint)itemId, 0)).ToList()
        );

        var appearance = CharadollAppearance.Resolve(entity.Character.HomeIslandId, personality);
        entity.Name = name;
        entity.ModelId = appearance.ModelId;
        entity.Hairstyle = appearance.Hairstyle;
        entity.Character.CharadollPersonality = personality;
        entity.UpdatedAt = DateTime.UtcNow;

        if (!await CharacterInventoryRepository.TrySaveChangesAsync(db, ct))
            return false;

        return true;
    }

    private static IQueryable<Robo> WithDetails(IQueryable<Robo> query)
    {
        return query
            .Include(x => x.TpsBattleData)
                .ThenInclude(x => x.BattleAbilities)
            .Include(x => x.Equipment)
            .Include(x => x.ItemUseEffects)
            .Include(x => x.DistributedStatusPoints);
    }

    private static void Validate(int characterId, RoboData robo)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(characterId);
        if (robo.Character.Equips.Count > CharaData.EquipmentSlotCount)
            throw new InvalidOperationException(
                $"RoboData cannot contain more than {CharaData.EquipmentSlotCount} equipment slots."
            );
        if (robo.ItemUseEffects.Length != RoboData.ItemUseEffectCount)
            throw new InvalidOperationException(
                $"RoboData must contain exactly {RoboData.ItemUseEffectCount} item-use effects."
            );
        if (robo.ItemUseEffects.Any(x => x.Parameters.Length != ItemUseEffectData.ParameterCount))
            throw new InvalidOperationException(
                $"Each ItemUseEffectData must contain exactly {ItemUseEffectData.ParameterCount} parameters."
            );
        if (robo.DistributedStatusPoints.Length != RoboData.DistributedStatusPointCount)
            throw new InvalidOperationException(
                $"RoboData must contain exactly {RoboData.DistributedStatusPointCount} distributed status-point values."
            );

        ValidateAbilityValues(robo.Character.Battle.BaseAbilities);
        ValidateAbilityValues(robo.Character.Battle.AbilityModifierType0);
        ValidateAbilityValues(robo.Character.Battle.AbilityModifierType1);
        ValidateAbilityValues(robo.Character.Battle.AbilityModifierType2);
    }

    private static void ValidateAbilityValues(BattleAbilityValues abilities)
    {
        if (abilities.Values.Length != BattleAbilityValues.Count)
            throw new InvalidOperationException(
                $"BattleAbilityValues must contain exactly {BattleAbilityValues.Count} values."
            );
    }

    private static void CopyScalarData(Robo entity, RoboData source)
    {
        var character = source.Character;
        var visual = character.Visual;
        var battle = character.Battle;
        var hitPoints = battle.HitPoints;
        var stamina = battle.Stamina;
        var tank = battle.Tank;
        var cosplay = battle.Cosplay;
        var progress = character.Progress;
        var tpsBattleData = entity.TpsBattleData;

        entity.State = source.State;
        entity.AiScriptId = source.AiScriptId;

        entity.ModelId = character.ModelId;
        entity.Name = character.Name;
        entity.BloodType = visual.BloodType;
        entity.BirthMonth = visual.Month;
        entity.BirthDay = visual.Day;
        entity.Gender = visual.Gender;
        entity.Face = visual.Face;
        entity.Hairstyle = visual.Hairstyle;
        entity.ParameterId = character.CharacterParameterId;

        entity.NamePlate = character.NamePlate;

        tpsBattleData.ActionReferenceX = character.TpsActionReferenceX;
        tpsBattleData.ActionReferenceY = character.TpsActionReferenceY;
        tpsBattleData.ActionProfileId = character.TpsActionProfileId;
        tpsBattleData.CollisionRadius = character.CollisionRadius;
        tpsBattleData.ActionVerticalRange = character.TpsActionVerticalRange;

        tpsBattleData.HitPointsCurrent = hitPoints.Current;
        tpsBattleData.HitPointsBaseMaximum = hitPoints.BaseMaximum;
        tpsBattleData.HitPointsMaximumBonus = hitPoints.MaximumBonus;
        tpsBattleData.HitPointsMaximumPenalty = hitPoints.MaximumPenalty;
        tpsBattleData.CurrentHearts = hitPoints.CurrentHearts;
        tpsBattleData.MaximumHearts = hitPoints.MaximumHearts;
        tpsBattleData.StaminaCurrent = stamina.Current;
        tpsBattleData.StaminaRecoveryRate = stamina.RecoveryRate;
        tpsBattleData.StaminaCostReductionBonus = stamina.CostReductionBonus;
        tpsBattleData.StaminaCostReductionPenalty = stamina.CostReductionPenalty;
        tpsBattleData.TankCurrent = tank.Current;
        tpsBattleData.TankBaseMaximum = tank.BaseMaximum;
        tpsBattleData.TankMaximumBonus = tank.MaximumBonus;
        tpsBattleData.TankMaximumPenalty = tank.MaximumPenalty;
        tpsBattleData.StatusEffectFlags = battle.StatusEffectFlags;
        tpsBattleData.ActionFlags = battle.ActionFlags;
        tpsBattleData.ActiveSkillId = battle.ActiveSkillId;

        tpsBattleData.CosplayId = cosplay.CosplayId;
        tpsBattleData.CosplayLevel = cosplay.Progress.Level;
        tpsBattleData.CosplayStatusPoints = cosplay.Progress.StatusPoints;
        tpsBattleData.CosplayExperience = cosplay.Progress.Experience;
        tpsBattleData.CosplayExperienceToNextLevel = cosplay.Progress.ExperienceToNextLevel;

        entity.Level = progress.Level;
        entity.StatusPoints = progress.StatusPoints;
        entity.Experience = progress.Experience;
        entity.ExperienceToNextLevel = progress.ExperienceToNextLevel;

        entity.AvailableStatusPoints = source.AvailableStatusPoints;
        entity.UserStatusText = source.UserStatus.StatusText;
        entity.UserStatusIconId = source.UserStatus.StatusIconId;
    }

    private static void SynchronizeEquipment(Robo entity, IReadOnlyList<ItemSlotInfo> source)
    {
        for (byte slotIndex = 0; slotIndex < CharaData.EquipmentSlotCount; slotIndex++)
        {
            var item = slotIndex < source.Count ? source[slotIndex] : new ItemSlotInfo(0, 0);
            var row = entity.Equipment.SingleOrDefault(x => x.SlotIndex == slotIndex);
            if (row is null)
            {
                row = new RoboEquipment
                {
                    CharacterId = entity.CharacterId,
                    RoboId = entity.RoboId,
                    SlotIndex = slotIndex,
                };
                entity.Equipment.Add(row);
            }

            row.ItemId = item.ItemId;
            row.Socket = item.Socket;
        }
    }

    private static void SynchronizeItemUseEffects(
        Robo entity,
        IReadOnlyList<ItemUseEffectData> source
    )
    {
        for (byte slotIndex = 0; slotIndex < RoboData.ItemUseEffectCount; slotIndex++)
        {
            var effect = source[slotIndex];
            var row = entity.ItemUseEffects.SingleOrDefault(x => x.SlotIndex == slotIndex);
            if (row is null)
            {
                row = new RoboItemUseEffect
                {
                    CharacterId = entity.CharacterId,
                    RoboId = entity.RoboId,
                    SlotIndex = slotIndex,
                };
                entity.ItemUseEffects.Add(row);
            }

            row.ItemSerialId = effect.ItemSerialId;
            row.Enabled = effect.Enabled;
            row.ItemDefinitionId = effect.ItemDefinitionId;
            row.EffectType = effect.EffectType;
            row.Parameter0 = effect.Parameters[0];
            row.Parameter1 = effect.Parameters[1];
            row.Parameter2 = effect.Parameters[2];
            row.Parameter3 = effect.Parameters[3];
            row.Parameter4 = effect.Parameters[4];
            row.OverwriteExisting = effect.OverwriteExisting;
        }
    }

    private static void SynchronizeBattleAbilities(
        RoboTpsBattleData tpsBattleData,
        TpsBattleData battle
    )
    {
        SynchronizeBattleAbilitySet(
            tpsBattleData,
            RoboBattleAbilitySet.Base,
            battle.BaseAbilities.Values
        );
        SynchronizeBattleAbilitySet(
            tpsBattleData,
            RoboBattleAbilitySet.ModifierType0,
            battle.AbilityModifierType0.Values
        );
        SynchronizeBattleAbilitySet(
            tpsBattleData,
            RoboBattleAbilitySet.ModifierType1,
            battle.AbilityModifierType1.Values
        );
        SynchronizeBattleAbilitySet(
            tpsBattleData,
            RoboBattleAbilitySet.ModifierType2,
            battle.AbilityModifierType2.Values
        );
    }

    private static void SynchronizeBattleAbilitySet(
        RoboTpsBattleData tpsBattleData,
        RoboBattleAbilitySet abilitySet,
        IReadOnlyList<uint> source
    )
    {
        for (byte abilityIndex = 0; abilityIndex < BattleAbilityValues.Count; abilityIndex++)
        {
            var row = tpsBattleData.BattleAbilities.SingleOrDefault(x =>
                x.AbilitySet == abilitySet && x.AbilityIndex == abilityIndex
            );
            if (row is null)
            {
                row = new RoboBattleAbility
                {
                    CharacterId = tpsBattleData.CharacterId,
                    RoboId = tpsBattleData.RoboId,
                    AbilitySet = abilitySet,
                    AbilityIndex = abilityIndex,
                };
                tpsBattleData.BattleAbilities.Add(row);
            }

            row.Value = source[abilityIndex];
        }
    }

    private static void SynchronizeDistributedStatusPoints(Robo entity, IReadOnlyList<uint> source)
    {
        for (
            byte statusIndex = 0;
            statusIndex < RoboData.DistributedStatusPointCount;
            statusIndex++
        )
        {
            var row = entity.DistributedStatusPoints.SingleOrDefault(x =>
                x.StatusIndex == statusIndex
            );
            if (row is null)
            {
                row = new RoboDistributedStatusPoint
                {
                    CharacterId = entity.CharacterId,
                    RoboId = entity.RoboId,
                    StatusIndex = statusIndex,
                };
                entity.DistributedStatusPoints.Add(row);
            }

            row.Value = source[statusIndex];
        }
    }

    private static RoboData ToRoboData(Robo entity)
    {
        ValidateStoredCollections(entity);
        var tpsBattleData = entity.TpsBattleData;
        var objectId = GetObjectId(checked((uint)entity.CharacterId), entity.RoboId);

        var character = new CharaData(objectId, entity.ModelId, entity.Name)
        {
            Visual = new CharaVisual(
                entity.BloodType,
                entity.BirthMonth,
                entity.BirthDay,
                entity.Gender,
                objectId,
                entity.Face,
                entity.Hairstyle
            ),
            CharacterParameterId = entity.ParameterId,
            TpsActionReferenceX = tpsBattleData.ActionReferenceX,
            TpsActionReferenceY = tpsBattleData.ActionReferenceY,
            NamePlate = entity.NamePlate,
            TpsActionProfileId = tpsBattleData.ActionProfileId,
            CollisionRadius = tpsBattleData.CollisionRadius,
            TpsActionVerticalRange = tpsBattleData.ActionVerticalRange,
            Battle = new TpsBattleData
            {
                HitPoints = new HitPointData
                {
                    Current = tpsBattleData.HitPointsCurrent,
                    BaseMaximum = tpsBattleData.HitPointsBaseMaximum,
                    MaximumBonus = tpsBattleData.HitPointsMaximumBonus,
                    MaximumPenalty = tpsBattleData.HitPointsMaximumPenalty,
                    CurrentHearts = tpsBattleData.CurrentHearts,
                    MaximumHearts = tpsBattleData.MaximumHearts,
                },
                Stamina = new StaminaData
                {
                    Current = tpsBattleData.StaminaCurrent,
                    RecoveryRate = tpsBattleData.StaminaRecoveryRate,
                    CostReductionBonus = tpsBattleData.StaminaCostReductionBonus,
                    CostReductionPenalty = tpsBattleData.StaminaCostReductionPenalty,
                },
                Tank = new TankData
                {
                    Current = tpsBattleData.TankCurrent,
                    BaseMaximum = tpsBattleData.TankBaseMaximum,
                    MaximumBonus = tpsBattleData.TankMaximumBonus,
                    MaximumPenalty = tpsBattleData.TankMaximumPenalty,
                },
                BaseAbilities = ToBattleAbilityValues(tpsBattleData, RoboBattleAbilitySet.Base),
                AbilityModifierType0 = ToBattleAbilityValues(
                    tpsBattleData,
                    RoboBattleAbilitySet.ModifierType0
                ),
                AbilityModifierType1 = ToBattleAbilityValues(
                    tpsBattleData,
                    RoboBattleAbilitySet.ModifierType1
                ),
                AbilityModifierType2 = ToBattleAbilityValues(
                    tpsBattleData,
                    RoboBattleAbilitySet.ModifierType2
                ),
                StatusEffectFlags = tpsBattleData.StatusEffectFlags,
                ActionFlags = tpsBattleData.ActionFlags,
                ActiveSkillId = tpsBattleData.ActiveSkillId,
                Cosplay = new CosplayProgressData
                {
                    CosplayId = tpsBattleData.CosplayId,
                    Progress = new LevelProgressData
                    {
                        Level = tpsBattleData.CosplayLevel,
                        StatusPoints = tpsBattleData.CosplayStatusPoints,
                        Experience = tpsBattleData.CosplayExperience,
                        ExperienceToNextLevel = tpsBattleData.CosplayExperienceToNextLevel,
                    },
                },
            },
            Progress = new LevelProgressData
            {
                Level = entity.Level,
                StatusPoints = entity.StatusPoints,
                Experience = entity.Experience,
                ExperienceToNextLevel = entity.ExperienceToNextLevel,
            },
        };

        foreach (var equipment in entity.Equipment.OrderBy(x => x.SlotIndex))
            character.Equips.Add(
                new ItemSlotInfo(
                    equipment.ItemId,
                    AdvertisedSocket(equipment.ItemId, equipment.Socket)
                )
            );

        var itemUseEffects = entity
            .ItemUseEffects.OrderBy(x => x.SlotIndex)
            .Select(x => new ItemUseEffectData
            {
                ItemSerialId = x.ItemSerialId,
                Enabled = x.Enabled,
                ItemDefinitionId = x.ItemDefinitionId,
                EffectType = x.EffectType,
                Parameters = [x.Parameter0, x.Parameter1, x.Parameter2, x.Parameter3, x.Parameter4],
                OverwriteExisting = x.OverwriteExisting,
            })
            .ToArray();

        return new RoboData(entity.RoboId, character, entity.State)
        {
            OwnerAvatarId = checked((uint)entity.CharacterId),
            AiScriptId = entity.AiScriptId,
            ItemUseEffects = itemUseEffects,
            AvailableStatusPoints = entity.AvailableStatusPoints,
            DistributedStatusPoints = entity
                .DistributedStatusPoints.OrderBy(x => x.StatusIndex)
                .Select(x => x.Value)
                .ToArray(),
            UserStatus = new UserStatusData
            {
                StatusText = entity.UserStatusText,
                StatusIconId = entity.UserStatusIconId,
            },
        };
    }

    /// <summary>
    /// Dolls saved before handheld items used the visible hand bit still store the old
    /// shoulder or weapon mask. Advertise the hand bit without rewriting other gear.
    /// </summary>
    private static uint AdvertisedSocket(uint itemId, uint storedSocket)
    {
        if (itemId / 100_000 is not (122 or 123 or 124 or 422))
            return storedSocket;

        var resolved = ItemEntityMapper.ResolveBodyspot(
            (int)itemId,
            storedSocket: (int)storedSocket
        );
        return resolved == 0 ? storedSocket : resolved;
    }

    private static BattleAbilityValues ToBattleAbilityValues(
        RoboTpsBattleData tpsBattleData,
        RoboBattleAbilitySet abilitySet
    )
    {
        return new BattleAbilityValues
        {
            Values = tpsBattleData
                .BattleAbilities.Where(x => x.AbilitySet == abilitySet)
                .OrderBy(x => x.AbilityIndex)
                .Select(x => x.Value)
                .ToArray(),
        };
    }

    private static void ValidateStoredCollections(Robo entity)
    {
        if (
            entity.Equipment.Count != CharaData.EquipmentSlotCount
            || entity.Equipment.Any(x => x.SlotIndex >= CharaData.EquipmentSlotCount)
        )
            throw InvalidStoredData(entity, $"{entity.Equipment.Count} equipment rows");
        if (
            entity.ItemUseEffects.Count != RoboData.ItemUseEffectCount
            || entity.ItemUseEffects.Any(x => x.SlotIndex >= RoboData.ItemUseEffectCount)
        )
            throw InvalidStoredData(entity, $"{entity.ItemUseEffects.Count} item-use effect rows");
        if (
            entity.DistributedStatusPoints.Count != RoboData.DistributedStatusPointCount
            || entity.DistributedStatusPoints.Any(x =>
                x.StatusIndex >= RoboData.DistributedStatusPointCount
            )
        )
            throw InvalidStoredData(
                entity,
                $"{entity.DistributedStatusPoints.Count} distributed status-point rows"
            );
        if (entity.TpsBattleData is null)
            throw InvalidStoredData(entity, "no TPS battle-data row");

        var validSets = Enum.GetValues<RoboBattleAbilitySet>();
        var expectedAbilityCount = validSets.Length * BattleAbilityValues.Count;
        if (
            entity.TpsBattleData.BattleAbilities.Count != expectedAbilityCount
            || entity.TpsBattleData.BattleAbilities.Any(x =>
                !validSets.Contains(x.AbilitySet) || x.AbilityIndex >= BattleAbilityValues.Count
            )
        )
            throw InvalidStoredData(
                entity,
                $"{entity.TpsBattleData.BattleAbilities.Count} battle-ability rows"
            );
    }

    private static InvalidDataException InvalidStoredData(Robo entity, string detail)
    {
        return new InvalidDataException(
            $"Stored Robo {entity.RoboId} for character {entity.CharacterId} has an invalid fixed collection: {detail}."
        );
    }
}
