using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace InventoryManager;

/// <summary>
/// Harmony patch to prevent collection of blacklisted items
/// </summary>
[HarmonyPatch(typeof(EntityBehaviorCollectEntities))]
public static class LootFilterPatch
{
    [HarmonyPatch("OnFoundCollectible")]
    [HarmonyPrefix]
    public static bool OnFoundCollectiblePrefix(Entity foundEntity, Entity __instance, ref bool __result)
    {
        // If server hasn't confirmed mod is active, don't intercept anything
        if (!InventoryManagerMod.ServerConfirmed) return true;
        
        var config = InventoryManagerMod.ApiInstance?.ModLoader.GetModSystem<InventoryManagerMod>()?.Config;
        if (config == null) return true;

        if (foundEntity is EntityItem entityItem)
        {
            string itemCode = entityItem.Itemstack.Collectible.Code.ToString();
            string itemName = entityItem.Itemstack.GetName();

            // Check if item is blacklisted
            if (config.BlacklistedItemCodes.Contains(itemCode) ||
                config.BlacklistedKeywords.Exists(keyword => 
                    itemName.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            {
                InventoryManagerMod.DebugLog.Log("LootFilter", $"Blocked pickup: {itemCode} ({itemName})");
                __result = false;
                return false; // Prevent collection
            }

            return true;
        }

        return true;
    }
}
