using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Client;
using Vintagestory.API.Server;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace InventoryManager;

/// <summary>
/// Network message for push/pull container operations.
/// Sent from client to server to request server-side container scanning.
/// </summary>
[ProtoContract]
public class ContainerOpRequest
{
    [ProtoMember(1)]
    public bool IsPush { get; set; }
    
    [ProtoMember(2)]
    public int Radius { get; set; }
    
    [ProtoMember(3)]
    public List<string> StockBlacklist { get; set; } = new();
    
    [ProtoMember(4)]
    public List<string> RestockBlacklist { get; set; } = new();
    
    [ProtoMember(5)]
    public Dictionary<string, int> FavoriteItems { get; set; } = new();
}

/// <summary>
/// Server response with operation results.
/// </summary>
[ProtoContract]
public class ContainerOpResponse
{
    [ProtoMember(1)]
    public int ItemsMoved { get; set; }

    [ProtoMember(2)]
    public string Message { get; set; } = "";
}

/// <summary>
/// Request to delete an item from a specific inventory slot (server-side).
/// </summary>
[ProtoContract]
public class ItemDeleteRequest
{
    [ProtoMember(1)]
    public string InventoryId { get; set; } = "";

    [ProtoMember(2)]
    public int SlotId { get; set; }
}

/// <summary>
/// Client → Server: Request to restore the trashcan item to player inventory.
/// </summary>
[ProtoContract]
public class TrashcanRestoreRequest { }

/// <summary>
/// Server → Client: Current trashcan state after any change.
/// </summary>
[ProtoContract]
public class TrashcanUpdateResponse
{
    [ProtoMember(1)]
    public byte[]? ItemData { get; set; }
    
    [ProtoMember(2)]
    public bool HasItem { get; set; }
}

/// <summary>
/// Server → Client: Handshake response confirming mod is active on the server.
/// Sent when a player finishes loading. If ModEnabled is false, the client
/// must disable ALL features (server admin kill-switch).
/// </summary>
[ProtoContract]
public class ModActiveResponse
{
    [ProtoMember(1)]
    public bool ModEnabled { get; set; }
}

/// <summary>
/// Handles pushing/pulling items to/from containers.
/// Uses server-side network channel for nearby closed containers.
/// Also supports opened containers via client-side operations.
/// </summary>
public class ContainerManager
{
    private readonly ICoreClientAPI capi;
    private readonly InventoryManagerConfig config;

    public ContainerManager(ICoreClientAPI capi, InventoryManagerConfig config)
    {
        this.capi = capi;
        this.config = config;
    }

    public void PushToContainers() => SendContainerOp(isPush: true);
    public void PullFromContainers() => SendContainerOp(isPush: false);

    private void SendContainerOp(bool isPush)
    {
        capi.Network.GetChannel("inventorymanager")?.SendPacket(new ContainerOpRequest
        {
            IsPush = isPush,
            Radius = config.ContainerSearchRadius,
            StockBlacklist = new List<string>(config.StockBlacklistedItemCodes),
            RestockBlacklist = new List<string>(config.RestockBlacklistedItemCodes),
            FavoriteItems = new Dictionary<string, int>(config.FavoriteItems)
        });
    }

    /// <summary>
    /// Server-side: handle push request. Scans nearby containers and transfers items.
    /// Push logic: move items from player's backpack/hotbar INTO containers that already
    /// contain the same item type.
    /// Respects the Stock blacklist - items on the Stock blacklist will not be pushed.
    /// Respects Favorites - keeps at least the desired count of each favorite item.
    /// </summary>
    public static void HandlePushServer(ICoreServerAPI sapi, IServerPlayer player, int radius,
        List<string> stockBlacklist, Dictionary<string, int> favoriteItems)
    {
        var backpack = player.InventoryManager.GetOwnInventory(GlobalConstants.backpackInvClassName);
        var hotbar = player.InventoryManager.GetOwnInventory(GlobalConstants.hotBarInvClassName);
        var playerPos = player.Entity.Pos.AsBlockPos;
        int totalMoved = 0;

        // Build a lookup: collectible code → how many the player currently has
        // and how many they must keep (from favorites)
        var itemCounts = new Dictionary<string, int>();
        var keepCounts = new Dictionary<string, int>();

        // Tally player inventory
        void TallyInventory(IInventory? inv, int startSlot = 0)
        {
            if (inv == null) return;
            for (int i = startSlot; i < inv.Count; i++)
            {
                var s = inv[i];
                if (s?.Itemstack == null) continue;
                string code = s.Itemstack.Collectible.Code.ToString();
                itemCounts.TryGetValue(code, out int cur);
                itemCounts[code] = cur + s.Itemstack.StackSize;
            }
        }

        TallyInventory(hotbar);
        TallyInventory(backpack, 4);

        // Determine how many of each item to keep based on favorites
        foreach (var (code, desired) in favoriteItems)
        {
            if (desired > 0)
                keepCounts[code] = desired;
        }

        // Track how many of each item we've already pushed (to enforce keep limits)
        var pushedCounts = new Dictionary<string, int>();

        int GetPushableAmount(string itemCode, int slotSize)
        {
            if (!keepCounts.TryGetValue(itemCode, out int mustKeep))
                return slotSize; // Not a favorite — push everything

            itemCounts.TryGetValue(itemCode, out int totalHave);
            pushedCounts.TryGetValue(itemCode, out int alreadyPushed);

            int remaining = totalHave - alreadyPushed;
            int canPush = remaining - mustKeep;
            return Math.Max(0, Math.Min(slotSize, canPush));
        }

        void RecordPushed(string itemCode, int amount)
        {
            pushedCounts.TryGetValue(itemCode, out int cur);
            pushedCounts[itemCode] = cur + amount;
        }

        // Find all container block entities within radius
        var containers = FindNearbyContainers(sapi, playerPos, radius);

        foreach (var (inv, pos) in containers)
        {
            // Build set of collectible IDs already present in this container
            var itemsInContainer = new HashSet<int>();
            foreach (var slot in inv)
            {
                if (slot?.Itemstack != null)
                {
                    itemsInContainer.Add(slot.Itemstack.Collectible.Id);
                }
            }

            if (itemsInContainer.Count == 0) continue;

            // Push from player inventories (backpack skips slots 0-3 = bag gear)
            void PushFromInventory(IInventory? playerInv, int startSlot)
            {
                if (playerInv == null) return;
                for (int i = startSlot; i < playerInv.Count; i++)
                {
                    var slot = playerInv[i];
                    if (slot?.Itemstack == null) continue;
                    
                    string itemCode = slot.Itemstack.Collectible.Code.ToString();
                    if (stockBlacklist.Contains(itemCode)) continue;
                    if (!itemsInContainer.Contains(slot.Itemstack.Collectible.Id)) continue;

                    int pushable = GetPushableAmount(itemCode, slot.StackSize);
                    if (pushable <= 0) continue;

                    int moved = TransferToContainerServerCapped(sapi, slot, inv, pushable);
                    if (moved > 0)
                    {
                        totalMoved += moved;
                        RecordPushed(itemCode, moved);
                    }
                }
            }

            PushFromInventory(backpack, 4);
            PushFromInventory(hotbar, 0);
        }

        // Send response
        string msg = totalMoved > 0 
            ? Lang.Get("inventorymanager:msg-pushed", totalMoved)
            : Lang.Get("inventorymanager:msg-no-push");

        InventoryManagerMod.DebugLog.Log("Push", $"Player {player.PlayerName}: pushed {totalMoved} items to {containers.Count} containers (radius={radius})");
        if (totalMoved == 0)
            InventoryManagerMod.DebugLog.LogWarning("Push", $"No items pushed. Containers found: {containers.Count}. Blacklist items: {stockBlacklist.Count}. Favorites: {favoriteItems.Count}");

        var channel = sapi.Network.GetChannel("inventorymanager");
        channel.SendPacket(new ContainerOpResponse { ItemsMoved = totalMoved, Message = msg }, player);
    }

    /// <summary>
    /// Server-side: handle pull/restock request.
    /// 1) Tops up partial stacks from nearby containers.
    /// 2) Then handles favorites: ensures the player has the desired count of each
    ///    favorite item, pulling from containers and creating new stacks as needed.
    /// Respects the Restock blacklist - items on the Restock blacklist will not be restocked.
    /// </summary>
    public static void HandlePullServer(ICoreServerAPI sapi, IServerPlayer player, int radius,
        List<string> restockBlacklist, Dictionary<string, int> favoriteItems)
    {
        var backpack = player.InventoryManager.GetOwnInventory(GlobalConstants.backpackInvClassName);
        var hotbar = player.InventoryManager.GetOwnInventory(GlobalConstants.hotBarInvClassName);
        var playerPos = player.Entity.Pos.AsBlockPos;
        int totalRestocked = 0;

        var containers = FindNearbyContainers(sapi, playerPos, radius);

        // ── Phase 1: Top up existing partial stacks (non-favorite items only) ──
        var partialSlots = new List<ItemSlot>();

        void CollectPartialSlots(IInventory? inv, int startSlot)
        {
            if (inv == null) return;
            for (int i = startSlot; i < inv.Count; i++)
            {
                var s = inv[i];
                if (s?.Itemstack == null || s.Itemstack.StackSize >= s.Itemstack.Collectible.MaxStackSize) continue;
                string itemCode = s.Itemstack.Collectible.Code.ToString();
                if (restockBlacklist.Contains(itemCode)) continue;
                if (favoriteItems != null && favoriteItems.ContainsKey(itemCode)) continue;
                partialSlots.Add(s);
            }
        }

        CollectPartialSlots(hotbar, 0);
        CollectPartialSlots(backpack, 4);

        foreach (var playerSlot in partialSlots)
        {
            if (playerSlot.Itemstack == null) continue;
            int targetId = playerSlot.Itemstack.Collectible.Id;
            int maxStack = playerSlot.Itemstack.Collectible.MaxStackSize;

            foreach (var (inv, pos) in containers)
            {
                if (playerSlot.Itemstack == null) break;
                if (playerSlot.Itemstack.StackSize >= maxStack) break;

                foreach (var containerSlot in inv)
                {
                    if (containerSlot?.Itemstack == null) continue;
                    if (containerSlot.Itemstack.Collectible.Id != targetId) continue;

                    int spaceLeft = maxStack - (playerSlot.Itemstack?.StackSize ?? 0);
                    if (spaceLeft <= 0) break;

                    int amount = Math.Min(spaceLeft, containerSlot.Itemstack.StackSize);
                    int moved = containerSlot.TryPutInto(sapi.World, playerSlot, amount);
                    if (moved > 0)
                    {
                        totalRestocked += moved;
                        containerSlot.MarkDirty();
                        playerSlot.MarkDirty();
                    }

                    if (playerSlot.Itemstack != null && playerSlot.Itemstack.StackSize >= maxStack) break;
                }
            }
        }

        // ── Phase 2: Favorites restock ──
        // For each favorite, ensure the player has at least the desired count.
        // Pull from containers to fill any deficit.
        if (favoriteItems != null && favoriteItems.Count > 0)
        {
            foreach (var (itemCode, desiredCount) in favoriteItems)
            {
                if (desiredCount <= 0) continue;

                CollectibleObject? collectible = sapi.World.FindCollectible(itemCode);
                if (collectible == null) continue;

                int collectibleId = collectible.Id;

                // Count how many the player currently has (after phase 1)
                int currentCount = CountItemInInventory(hotbar, collectibleId) +
                                   CountItemInInventory(backpack, collectibleId, startSlot: 4);

                int deficit = desiredCount - currentCount;
                if (deficit <= 0) continue;

                foreach (var (inv, pos) in containers)
                {
                    if (deficit <= 0) break;

                    foreach (var containerSlot in inv)
                    {
                        if (deficit <= 0) break;
                        if (containerSlot?.Itemstack == null) continue;
                        if (containerSlot.Itemstack.Collectible.Id != collectibleId) continue;

                        int amountToTake = Math.Min(deficit, containerSlot.Itemstack.StackSize);

                        int moved = TransferToPlayerSlots(sapi, containerSlot, hotbar, backpack, amountToTake, collectibleId, mergeOnly: true);
                        if (moved > 0)
                        {
                            totalRestocked += moved;
                            deficit -= moved;
                        }

                        if (deficit > 0 && containerSlot.Itemstack != null)
                        {
                            int emptyMoved = TransferToPlayerSlots(sapi, containerSlot, hotbar, backpack, Math.Min(deficit, containerSlot.StackSize), collectibleId, mergeOnly: false);
                            totalRestocked += emptyMoved;
                            deficit -= emptyMoved;
                        }
                    }
                }
            }
        }

        string msg = totalRestocked > 0
            ? Lang.Get("inventorymanager:msg-restocked", totalRestocked)
            : Lang.Get("inventorymanager:msg-no-restock");

        InventoryManagerMod.DebugLog.Log("Restock", $"Player {player.PlayerName}: restocked {totalRestocked} items from {containers.Count} containers (radius={radius})");
        if (totalRestocked == 0)
            InventoryManagerMod.DebugLog.LogWarning("Restock", $"No items restocked. Containers found: {containers.Count}. Blacklist items: {restockBlacklist.Count}. Favorites: {favoriteItems?.Count ?? 0}");

        var channel = sapi.Network.GetChannel("inventorymanager");
        channel.SendPacket(new ContainerOpResponse { ItemsMoved = totalRestocked, Message = msg }, player);
    }

    /// <summary>
    /// Count total items of a given collectible ID in an inventory.
    /// </summary>
    private static int CountItemInInventory(IInventory? inv, int collectibleId, int startSlot = 0)
    {
        if (inv == null) return 0;
        int count = 0;
        for (int i = startSlot; i < inv.Count; i++)
        {
            var slot = inv[i];
            if (slot?.Itemstack != null && slot.Itemstack.Collectible.Id == collectibleId)
            {
                count += slot.Itemstack.StackSize;
            }
        }
        return count;
    }

    /// <summary>
    /// Transfer items from a container slot into player inventories (hotbar then backpack).
    /// When mergeOnly=true, only fills existing partial stacks of the matching collectible.
    /// When mergeOnly=false, fills empty slots.
    /// </summary>
    private static int TransferToPlayerSlots(ICoreServerAPI sapi, ItemSlot sourceSlot,
        IInventory? hotbar, IInventory? backpack, int maxAmount, int collectibleId, bool mergeOnly)
    {
        int totalMoved = 0;

        void TryInventory(IInventory? inv, int startSlot)
        {
            if (inv == null) return;
            for (int i = startSlot; i < inv.Count && maxAmount > 0 && sourceSlot.Itemstack != null; i++)
            {
                var destSlot = inv[i];
                if (destSlot == null) continue;

                if (mergeOnly)
                {
                    if (destSlot.Itemstack == null) continue;
                    if (destSlot.Itemstack.Collectible.Id != collectibleId) continue;
                    if (destSlot.Itemstack.StackSize >= destSlot.Itemstack.Collectible.MaxStackSize) continue;
                    int space = destSlot.Itemstack.Collectible.MaxStackSize - destSlot.Itemstack.StackSize;
                    int amount = Math.Min(Math.Min(space, maxAmount), sourceSlot.StackSize);
                    int moved = sourceSlot.TryPutInto(sapi.World, destSlot, amount);
                    if (moved > 0) { totalMoved += moved; maxAmount -= moved; sourceSlot.MarkDirty(); destSlot.MarkDirty(); }
                }
                else
                {
                    if (destSlot.Itemstack != null) continue;
                    int amount = Math.Min(maxAmount, sourceSlot.StackSize);
                    int moved = sourceSlot.TryPutInto(sapi.World, destSlot, amount);
                    if (moved > 0) { totalMoved += moved; maxAmount -= moved; sourceSlot.MarkDirty(); destSlot.MarkDirty(); }
                }
            }
        }

        TryInventory(hotbar, 0);
        TryInventory(backpack, 4); // Skip bag gear slots 0-3
        return totalMoved;
    }

    /// <summary>
    /// Find all container block entities within radius, sorted by distance.
    /// Uses GetBlockEntity which only returns block-placed containers (chests, barrels, etc.)
    /// and never player entities, so other players' inventories/equipment are never included.
    /// Supports crates (which store quantitySlots inside properties[type]) when enabled.
    /// </summary>
    private static List<(IInventory inv, BlockPos pos)> FindNearbyContainers(
        ICoreServerAPI sapi, BlockPos center, int radius)
    {
        var result = new List<(IInventory inv, BlockPos pos, double dist)>();
        var ba = sapi.World.BlockAccessor;

        var config = InventoryManagerMod.ApiInstance?.ModLoader.GetModSystem<InventoryManagerMod>()?.Config;
        bool cratesEnabled = config?.EnableCrateSupport ?? true;

        // Allowlist of inventory class names that are valid storage containers
        var validContainers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chest", "basket", "barrel", "hopper"
        };
        if (cratesEnabled)
        {
            validContainers.Add("crate");
        }

        int totalBEs = 0;
        int totalLocked = 0;
        int totalSkipped = 0;

        for (int dx = -radius; dx <= radius; dx++)
        for (int dy = -radius; dy <= radius; dy++)
        for (int dz = -radius; dz <= radius; dz++)
        {
            var checkPos = center.AddCopy(dx, dy, dz);
            var be = ba.GetBlockEntity(checkPos);
            if (be is IBlockEntityContainer container)
            {
                totalBEs++;
                var inv = container.Inventory;
                if (inv == null) continue;
                if (inv.PutLocked && inv.TakeLocked) { totalLocked++; continue; }

                // Check if the inventory class is in our allowlist
                string invClassName = container.InventoryClassName ?? "";
                
                // Also allow containers that have quantitySlots at top level (standard chests)
                var block = ba.GetBlock(checkPos);
                bool hasTopLevelQSlots = block?.Attributes?["quantitySlots"] != null && block.Attributes["quantitySlots"].Exists;
                
                if (!validContainers.Contains(invClassName) && !hasTopLevelQSlots)
                {
                    totalSkipped++;
                    continue;
                }

                double dist = center.DistanceTo(checkPos);
                result.Add((inv, checkPos, dist));
            }
        }

        InventoryManagerMod.DebugLog.Log("Containers", 
            $"Scanned radius={radius}: found={totalBEs} BEs, locked={totalLocked}, skipped={totalSkipped}, valid={result.Count}" +
            (cratesEnabled ? " (crates enabled)" : " (crates disabled)"));

        // Sort by distance (closest first)
        result.Sort((a, b) => a.dist.CompareTo(b.dist));
        return result.Select(r => (r.inv, r.pos)).ToList();
    }

    /// <summary>
    /// Server-side transfer from a player slot into a container, moving at most maxTransfer items.
    /// </summary>
    private static int TransferToContainerServerCapped(ICoreServerAPI sapi, ItemSlot sourceSlot, IInventory container, int maxTransfer)
    {
        int moved = 0;
        int maxAttempts = container.Count;
        int attempts = 0;

        while (sourceSlot.StackSize > 0 && moved < maxTransfer && attempts < maxAttempts)
        {
            attempts++;
            int remaining = maxTransfer - moved;

            // First try to merge into existing stacks of the same type
            bool foundSlot = false;
            for (int i = 0; i < container.Count; i++)
            {
                var destSlot = container[i];
                if (destSlot?.Itemstack == null) continue;
                if (destSlot.Itemstack.Collectible.Id != sourceSlot.Itemstack!.Collectible.Id) continue;
                if (destSlot.Itemstack.StackSize >= destSlot.Itemstack.Collectible.MaxStackSize) continue;

                int qty = sourceSlot.TryPutInto(sapi.World, destSlot, Math.Min(sourceSlot.StackSize, remaining));
                if (qty > 0)
                {
                    moved += qty;
                    sourceSlot.MarkDirty();
                    destSlot.MarkDirty();
                    foundSlot = true;
                    break;
                }
            }

            if (!foundSlot)
            {
                // Try empty slots
                for (int i = 0; i < container.Count; i++)
                {
                    var destSlot = container[i];
                    if (destSlot?.Itemstack != null) continue;
                    if (destSlot == null) continue;

                    int qty = sourceSlot.TryPutInto(sapi.World, destSlot, Math.Min(sourceSlot.StackSize, remaining));
                    if (qty > 0)
                    {
                        moved += qty;
                        sourceSlot.MarkDirty();
                        destSlot.MarkDirty();
                        foundSlot = true;
                        break;
                    }
                }
            }

            if (!foundSlot) break;
        }

        return moved;
    }
}
