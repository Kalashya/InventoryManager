using System.IO;
using Vintagestory.API.Common;
using Vintagestory.API.Client;

namespace InventoryManager;

/// <summary>
/// Client-side trashcan display state.
/// Receives updates from the server — no local item storage.
/// The server is the single source of truth for trashcan contents.
/// </summary>
public class TrashcanSystem
{
    private ItemStack? itemInTrashcan;
    private readonly ICoreClientAPI capi;

    public TrashcanSystem(ICoreClientAPI capi)
    {
        this.capi = capi;
    }

    public ItemStack? ItemInTrashcan => itemInTrashcan;

    public bool HasItem => itemInTrashcan != null;

    /// <summary>
    /// Called when the server sends a trashcan state update.
    /// Deserializes the ItemStack from raw bytes.
    /// </summary>
    public void UpdateFromServer(byte[]? itemData, bool hasItem)
    {
        if (hasItem && itemData != null && itemData.Length > 0)
        {
            try
            {
                using var ms = new MemoryStream(itemData);
                using var br = new BinaryReader(ms);
                itemInTrashcan = new ItemStack();
                itemInTrashcan.FromBytes(br);
                itemInTrashcan.ResolveBlockOrItem(capi.World);
            }
            catch
            {
                itemInTrashcan = null;
            }
        }
        else
        {
            itemInTrashcan = null;
        }
    }
}
