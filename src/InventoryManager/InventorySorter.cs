using Vintagestory.API.Common;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace InventoryManager;

/// <summary>
/// Handles sorting inventory contents alphabetically using CanHold-aware planning.
/// Respects slot type restrictions (e.g., quiver slots only accept arrows) while
/// treating all compatible slots as one pool for cross-bag sorting.
/// </summary>
public class InventorySorter
{
    private readonly ICoreClientAPI capi;

    public InventorySorter(ICoreClientAPI capi)
    {
        this.capi = capi;
    }

    /// <summary>
    /// Sort an inventory alphabetically A-Z using proper network operations.
    /// Uses CanHold-aware planning to respect slot type restrictions.
    /// </summary>
    public void SortInventory(IInventory inventory, int firstSlot = 0)
    {
        if (inventory == null) return;

        // Check for special inventory types that shouldn't be sorted
        if (inventory.GetType().Name.Contains("Smelting")) return;
        if (inventory.GetType().Name.Contains("Trader")) return;
        if (inventory.PutLocked || inventory.TakeLocked) return;

        var log = InventoryManagerMod.DebugLog;
        log.Log($"[Sort] Starting sort on '{inventory.InventoryID}' (type={inventory.GetType().Name}), firstSlot={firstSlot}, count={inventory.Count}");

        // Step 1: Collect valid slots
        var validSlots = CollectValidSlots(inventory, firstSlot);
        log.Log($"[Sort] Collected {validSlots.Count} valid slots");
        if (validSlots.Count == 0) return;

        // Step 2: Merge partial stacks of same items
        bool merged = MergeStacks(inventory, validSlots, log);
        if (merged)
        {
            validSlots = CollectValidSlots(inventory, firstSlot);
            log.Log($"[Sort] After merge: {validSlots.Count} valid slots");
        }

        // Step 3: Collect all items with positions, sort alphabetically
        var sortedItems = CollectAndSortItems(validSlots, log);
        if (sortedItems.Count == 0) return;

        // Step 4: Plan assignment — for each slot, find first compatible sorted item via CanHold
        int[] plan = PlanAssignment(validSlots, sortedItems, log);

        // Step 5: Execute plan using tracked swaps
        ExecutePlan(inventory, validSlots, sortedItems, plan, log);

        log.Log("[Sort] Sort complete");
    }

    /// <summary>
    /// Collect items from valid slots and sort them alphabetically by display name.
    /// Returns list of (sortKey, validSlotIndex) tuples.
    /// </summary>
    private List<(string key, int validSlotIdx)> CollectAndSortItems(List<ItemSlot> validSlots, ModDebugLog log)
    {
        var items = new List<(string key, int validSlotIdx)>();

        for (int i = 0; i < validSlots.Count; i++)
        {
            var slot = validSlots[i];
            if (slot.Itemstack != null)
            {
                string key = $"{slot.Itemstack.GetName()}_{slot.Itemstack.Collectible.Id}";
                items.Add((key, i));
            }
        }

        items.Sort((a, b) => string.Compare(a.key, b.key, StringComparison.OrdinalIgnoreCase));

        log.Log($"[Sort] {items.Count} items to place (sorted):");
        foreach (var (key, idx) in items)
        {
            string slotType = validSlots[idx].GetType().Name;
            log.Log($"[Sort]   '{key}' currently at validIdx={idx} ({slotType})");
        }

        return items;
    }

    /// <summary>
    /// Assign sorted items to slots respecting CanHold restrictions.
    /// For each slot (in order), find the first unassigned sorted item
    /// that the slot can hold. This ensures restricted slots (quivers, seed bags)
    /// only receive compatible items, while unrestricted slots get everything else.
    /// Returns plan[slotIdx] = sortedItemIdx, or -1 if slot should be empty.
    /// </summary>
    private int[] PlanAssignment(List<ItemSlot> validSlots,
        List<(string key, int validSlotIdx)> sortedItems, ModDebugLog log)
    {
        int[] plan = new int[validSlots.Count];
        Array.Fill(plan, -1);
        bool[] used = new bool[sortedItems.Count];

        for (int s = 0; s < validSlots.Count; s++)
        {
            for (int i = 0; i < sortedItems.Count; i++)
            {
                if (used[i]) continue;

                // Test: can this target slot hold this item?
                // Use the actual source slot (item is still in original position during planning)
                var sourceSlot = validSlots[sortedItems[i].validSlotIdx];
                if (sourceSlot.Itemstack == null) continue; // Guard: item was consumed by merge

                if (validSlots[s].CanHold(sourceSlot))
                {
                    plan[s] = i;
                    used[i] = true;
                    break;
                }
            }
        }

        // Log the plan
        for (int s = 0; s < plan.Length; s++)
        {
            string planned = plan[s] >= 0 ? sortedItems[plan[s]].key : "(empty)";
            var currentStack = validSlots[s].Itemstack;
            string current = currentStack != null
                ? $"{currentStack.GetName()} x{validSlots[s].StackSize}"
                : "(empty)";
            string slotType = validSlots[s].GetType().Name;

            if (plan[s] >= 0 || validSlots[s].Itemstack != null)
            {
                bool noChange = plan[s] >= 0 && sortedItems[plan[s]].validSlotIdx == s;
                log.Log($"[Sort] Plan [{s}] ({slotType}): '{current}' → '{planned}'{(noChange ? " (no move)" : "")}");
            }
        }

        // Check for unplaced items (items that couldn't be assigned to any slot)
        for (int i = 0; i < sortedItems.Count; i++)
        {
            if (!used[i])
            {
                log.Log($"[Sort] WARNING: item '{sortedItems[i].key}' could not be assigned to any slot!");
            }
        }

        return plan;
    }

    /// <summary>
    /// Execute the assignment plan using TryFlipItems with position tracking.
    /// Processes each slot in order, swapping the planned item into position.
    /// After each swap, updates position tracking so subsequent operations
    /// find items at their new locations.
    /// </summary>
    private void ExecutePlan(IInventory inventory, List<ItemSlot> validSlots,
        List<(string key, int validSlotIdx)> sortedItems, int[] plan, ModDebugLog log)
    {
        // Track current position of each sorted item (may change as swaps happen)
        int[] currentPos = new int[sortedItems.Count];
        for (int i = 0; i < sortedItems.Count; i++)
            currentPos[i] = sortedItems[i].validSlotIdx;

        int moveCount = 0;

        for (int targetIdx = 0; targetIdx < validSlots.Count; targetIdx++)
        {
            int plannedItem = plan[targetIdx];
            if (plannedItem == -1) continue; // Slot should be empty

            int sourceIdx = currentPos[plannedItem];
            if (sourceIdx == targetIdx)
            {
                continue; // Already in correct position
            }

            int destInvSlotId = inventory.GetSlotId(validSlots[targetIdx]);
            int srcInvSlotId = inventory.GetSlotId(validSlots[sourceIdx]);

            log.Log($"[Sort] Move '{sortedItems[plannedItem].key}': invSlot {srcInvSlotId} → {destInvSlotId}");

            object? packet = inventory.TryFlipItems(destInvSlotId, validSlots[sourceIdx]);
            if (packet != null)
            {
                capi.Network.SendPacketClient(packet);
                moveCount++;

                // Update position tracking: whatever was at targetIdx is now at sourceIdx
                for (int k = 0; k < currentPos.Length; k++)
                {
                    if (k != plannedItem && currentPos[k] == targetIdx)
                    {
                        currentPos[k] = sourceIdx;
                        break;
                    }
                }
                currentPos[plannedItem] = targetIdx;
            }
            else
            {
                log.Log($"[Sort]   TryFlipItems FAILED — target slot may reject the swap");

                // Fallback: if target is empty, try TryTransferTo (one-way move)
                if (validSlots[targetIdx].Itemstack == null)
                {
                    var moveOp = new ItemStackMoveOperation(capi.World, EnumMouseButton.Left, 0,
                        EnumMergePriority.DirectMerge, validSlots[sourceIdx].StackSize);
                    object? movePacket = capi.World.Player.InventoryManager
                        .TryTransferTo(validSlots[sourceIdx], validSlots[targetIdx], ref moveOp);
                    if (movePacket != null && moveOp.MovedQuantity > 0)
                    {
                        capi.Network.SendPacketClient(movePacket);
                        currentPos[plannedItem] = targetIdx;
                        moveCount++;
                        log.Log($"[Sort]   Fallback TryTransferTo OK ({moveOp.MovedQuantity} moved)");
                    }
                    else
                    {
                        log.Log($"[Sort]   Fallback TryTransferTo also FAILED — skipping");
                    }
                }
            }
        }

        log.Log($"[Sort] Executed {moveCount} moves");
    }

    /// <summary>
    /// Merge partial stacks of the same item to consolidate inventory space.
    /// Only merges within compatible slots (respects CanHold via TryTransferTo).
    /// </summary>
    private bool MergeStacks(IInventory inventory, List<ItemSlot> validSlots, ModDebugLog log)
    {
        bool merged = false;

        // Group slots by item key
        var groups = new Dictionary<string, List<ItemSlot>>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in validSlots)
        {
            if (slot.Itemstack == null) continue;
            string key = $"{slot.Itemstack.GetName()}_{slot.Itemstack.Collectible.Id}";
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<ItemSlot>();
                groups[key] = list;
            }
            list.Add(slot);
        }

        foreach (var kvp in groups)
        {
            var slotList = kvp.Value;
            ItemSlot? notFull = null;

            foreach (var slot in slotList)
            {
                if (slot.Itemstack == null) continue; // May have been emptied by earlier merge
                if (slot.StackSize >= slot.Itemstack.Collectible.MaxStackSize) continue;

                if (notFull == null)
                {
                    notFull = slot;
                    continue;
                }

                var op = new ItemStackMoveOperation(capi.World, EnumMouseButton.Left, 0,
                    EnumMergePriority.DirectMerge, slot.StackSize);
                object? packet = capi.World.Player.InventoryManager.TryTransferTo(slot, notFull, ref op);
                if (packet != null && op.MovedQuantity > 0)
                {
                    capi.Network.SendPacketClient(packet);
                    merged = true;
                    log.Log($"[Sort] Merged {op.MovedQuantity}x '{kvp.Key}'");
                }

                if (notFull.Itemstack != null &&
                    notFull.StackSize >= notFull.Itemstack.Collectible.MaxStackSize)
                    notFull = null;

                if (slot.Itemstack == null)
                    continue; // Fully merged into notFull

                notFull ??= slot;
            }
        }

        return merged;
    }

    /// <summary>
    /// Collect valid sortable slots from an inventory, skipping
    /// bag holder slots, offhand, and liquid-only slots.
    /// </summary>
    private static List<ItemSlot> CollectValidSlots(IInventory inventory, int firstSlot)
    {
        var validSlots = new List<ItemSlot>();
        int counter = -1;

        foreach (var slot in inventory)
        {
            counter++;
            if (counter < firstSlot) continue;
            if (slot is ItemSlotLiquidOnly) continue;
            if (slot?.GetType().Name.Contains("Offhand") == true) continue;
            if (slot is ItemSlotBackpack) continue;

            if (slot != null) validSlots.Add(slot);
        }

        return validSlots;
    }

    /// <summary>
    /// Sort player's main inventory (backpack contents, slots 4+).
    /// </summary>
    public void SortPlayerInventory()
    {
        var backpackInv = capi.World.Player?.InventoryManager?.GetOwnInventory(GlobalConstants.backpackInvClassName);
        if (backpackInv != null && backpackInv.Count > 4)
            SortInventory(backpackInv, 4);
    }
}
