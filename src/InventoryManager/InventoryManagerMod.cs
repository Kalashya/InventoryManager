using System.IO;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Client;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace InventoryManager;

public class InventoryManagerMod : ModSystem
{
    private InventoryManagerConfig config = new();
    private BlacklistDialog? blacklistDialog;
    private FavoritesDialog? favoritesDialog;
    private TrashcanSystem? trashcanSystem;
    private InventorySorter? inventorySorter;
    private ContainerManager? containerManager;
    private InventoryOverlayGui? overlayGui;
    private Harmony? harmony;
    
    public static ICoreAPI? ApiInstance { get; private set; }
    public static ModDebugLog DebugLog { get; } = new();
    public InventoryManagerConfig Config => config;
    
    /// <summary>
    /// True only after the server confirms it has the mod active and enabled.
    /// All client-side features (Harmony patches, hotkeys, GUI, sorting, etc.)
    /// are gated behind this flag. If the server doesn't have the mod or has
    /// DisableForClients=true, this stays false and the mod does nothing on the client.
    /// </summary>
    public static bool ServerConfirmed { get; private set; }

    public override void Start(ICoreAPI api)
    {
        base.Start(api);
        ApiInstance = api;
        ServerConfirmed = false;

        var loaded = api.LoadModConfig<InventoryManagerConfig>("inventorymanager.json");
        if (loaded != null)
        {
            config = loaded;
        }
        else
        {
            config = new InventoryManagerConfig();
            api.StoreModConfig(config, "inventorymanager.json");
        }

        // Do NOT apply Harmony patches here — they are applied:
        // - Server side: always in StartServerSide (server needs patches too)
        // - Client side: only after server confirms mod is active via handshake

        DebugLog.Initialize(api, config.EnableDebugLogging);
        DebugLog.Log("Init", $"Mod initialized on {api.Side} side");

        api.Network.RegisterChannel("inventorymanager")
            .RegisterMessageType<ContainerOpRequest>()
            .RegisterMessageType<ContainerOpResponse>()
            .RegisterMessageType<ItemDeleteRequest>()
            .RegisterMessageType<TrashcanRestoreRequest>()
            .RegisterMessageType<TrashcanUpdateResponse>()
            .RegisterMessageType<ModActiveResponse>();

        api.Logger.Notification("[InventoryManager] Initialized");
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        base.StartServerSide(api);

        // Apply Harmony patches on server side (always needed for server-side logic)
        harmony = new Harmony("inventorymanager.mod");
        harmony.PatchAll();

        api.Network.GetChannel("inventorymanager")
            .SetMessageHandler<ContainerOpRequest>((player, msg) =>
            {
                if (config.DisableForClients) return; // Kill switch
                if (msg.IsPush)
                    ContainerManager.HandlePushServer(api, player, msg.Radius, msg.StockBlacklist, msg.FavoriteItems);
                else
                    ContainerManager.HandlePullServer(api, player, msg.Radius, msg.RestockBlacklist, msg.FavoriteItems);
            })
            .SetMessageHandler<ItemDeleteRequest>((player, msg) =>
            {
                if (config.DisableForClients) return; // Kill switch
                var inv = player.InventoryManager.GetInventory(msg.InventoryId);
                if (inv != null && msg.SlotId >= 0 && msg.SlotId < inv.Count)
                {
                    var slot = inv[msg.SlotId];
                    if (slot?.Itemstack != null)
                    {
                        // Store in server-side trashcan before deleting
                        StoreTrashcanItem(player, slot.Itemstack.Clone());
                        slot.Itemstack = null;
                        slot.MarkDirty();
                        SendTrashcanUpdate(api, player);
                    }
                }
            })
            .SetMessageHandler<TrashcanRestoreRequest>((player, msg) =>
            {
                if (config.DisableForClients) return; // Kill switch
                var item = GetTrashcanItem(api, player);
                if (item == null) return;
                
                if (player.InventoryManager.TryGiveItemstack(item, true))
                {
                    ClearTrashcanItem(player);
                }
                // If inventory full, item stays in trashcan
                SendTrashcanUpdate(api, player);
            });

        // Send handshake + trashcan state when player finishes loading
        api.Event.PlayerNowPlaying += (player) =>
        {
            // Send mod-active handshake: tells the client whether features are enabled
            bool modEnabled = !config.DisableForClients;
            api.Network.GetChannel("inventorymanager").SendPacket(new ModActiveResponse
            {
                ModEnabled = modEnabled
            }, player);
            DebugLog.Log("Server", $"Sent handshake to {player.PlayerName}: ModEnabled={modEnabled}");

            if (modEnabled)
            {
                SendTrashcanUpdate(api, player);
            }
        };
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        base.StartClientSide(api);

        trashcanSystem = new TrashcanSystem(api);
        inventorySorter = new InventorySorter(api);
        containerManager = new ContainerManager(api, config);
        blacklistDialog = new BlacklistDialog(api, config, SaveConfig);
        favoritesDialog = new FavoritesDialog(api, config, SaveConfig);

        api.Network.GetChannel("inventorymanager")
            .SetMessageHandler<ModActiveResponse>(response =>
            {
                if (response.ModEnabled)
                {
                    ServerConfirmed = true;
                    // NOW apply Harmony patches — server confirmed mod is active
                    harmony = new Harmony("inventorymanager.mod");
                    harmony.PatchAll();
                    DebugLog.Log("Client", "Server confirmed mod active — Harmony patches applied, all features enabled");
                    api.Logger.Notification("[InventoryManager] Server confirmed — mod features enabled");
                }
                else
                {
                    ServerConfirmed = false;
                    DebugLog.Log("Client", "Server has mod but DisableForClients=true — all features disabled");
                    api.Logger.Notification("[InventoryManager] Server disabled mod for clients — all features off");
                }
            })
            .SetMessageHandler<TrashcanUpdateResponse>(response =>
            {
                if (!ServerConfirmed) return;
                trashcanSystem?.UpdateFromServer(response.ItemData, response.HasItem);
                overlayGui?.RefreshTrashcanDisplay();
            });

        if (config.EnableOverlayGui)
        {
            overlayGui = new InventoryOverlayGui(
                api,
                config,
                OnSortClicked,
                OnSortContainerClicked,
                OnPushClicked,
                OnRestockClicked,
                OnTrashcanClicked,
                OnLootfilterClicked,
                OnFavoritesClicked,
                HasItemInTrashcan,
                GetTrashcanItem,
                IsTrashcanEnabled,
                SaveConfig
            );
            
            // Hook into inventory dialog open/close
            GuiDialog? invDialog = null;
            foreach (GuiDialog dialog in api.Gui.LoadedGuis)
            {
                if (dialog.GetType().Name == "GuiDialogInventory")
                {
                    invDialog = dialog;
                    break;
                }
            }
            
            if (invDialog != null)
            {
                invDialog.OnOpened += () =>
                    overlayGui.OnInventoryOpened(invDialog?.Composers["maininventory"]?.Bounds);
                invDialog.OnClosed += () =>
                    overlayGui.OnInventoryClosed();
                DebugLog.Log("GUI", "Hooked into GuiDialogInventory open/close events");
            }
            else
            {
                api.Logger.Error("[InventoryManager] Could not find GuiDialogInventory");
                DebugLog.LogError("GUI", "Could not find GuiDialogInventory — overlay will not auto-show");
            }
        }
        else
        {
            DebugLog.Log("GUI", "Overlay GUI disabled by config");
        }

        RegisterHotkeys(api);
        DebugLog.Log("Init", $"Client initialized. OverlayGUI={config.EnableOverlayGui}, DebugLog={config.EnableDebugLogging}");
        api.Logger.Notification("[InventoryManager] Client initialized");
    }

    private void RegisterHotkeys(ICoreClientAPI api)
    {
        api.Input.RegisterHotKey("inventorymanager.delete", "IM: Delete Item (to trashcan)", 
            GlKeys.Q, HotkeyType.GUIOrOtherControls, altPressed: true);
        api.Input.SetHotKeyHandler("inventorymanager.delete", comb =>
        {
            if (!ServerConfirmed) return false;
            if (!config.Hotkeys.EnableDeleteHotkey)
            {
                DebugLog.Log("Hotkey", "Delete hotkey disabled by config");
                return false;
            }
            return OnDeleteKeyPressed(comb);
        });

        api.Input.RegisterHotKey("inventorymanager.toggleblacklist", "IM: Toggle Blacklist GUI", 
            GlKeys.B, HotkeyType.GUIOrOtherControls, altPressed: true);
        api.Input.SetHotKeyHandler("inventorymanager.toggleblacklist", _ =>
        {
            if (!ServerConfirmed) return false;
            if (!config.Hotkeys.EnableBlacklistHotkey)
            {
                DebugLog.Log("Hotkey", "Blacklist hotkey disabled by config");
                return false;
            }
            blacklistDialog?.Toggle();
            DebugLog.Log("Hotkey", "Blacklist toggled");
            return true;
        });

        api.Input.RegisterHotKey("inventorymanager.sort", "IM: Sort Inventory A-Z", 
            GlKeys.S, HotkeyType.GUIOrOtherControls, altPressed: true);
        api.Input.SetHotKeyHandler("inventorymanager.sort", _ =>
        {
            if (!ServerConfirmed) return false;
            if (!config.Hotkeys.EnableSortHotkey)
            {
                DebugLog.Log("Hotkey", "Sort hotkey disabled by config");
                return false;
            }
            OnSortClicked();
            DebugLog.Log("Hotkey", "Sort inventory triggered");
            return true;
        });

        api.Input.RegisterHotKey("inventorymanager.sortcontainer", "IM: Sort Open Container", 
            GlKeys.D, HotkeyType.GUIOrOtherControls, altPressed: true);
        api.Input.SetHotKeyHandler("inventorymanager.sortcontainer", _ =>
        {
            if (!ServerConfirmed) return false;
            if (!config.Hotkeys.EnableSortContainerHotkey)
            {
                DebugLog.Log("Hotkey", "Sort container hotkey disabled by config");
                return false;
            }
            OnSortContainerClicked();
            DebugLog.Log("Hotkey", "Sort container triggered");
            return true;
        });

        api.Input.RegisterHotKey("inventorymanager.push", "IM: Push Items to Containers", 
            GlKeys.P, HotkeyType.GUIOrOtherControls, altPressed: true);
        api.Input.SetHotKeyHandler("inventorymanager.push", _ =>
        {
            if (!ServerConfirmed) return false;
            if (!config.Hotkeys.EnableStockHotkey)
            {
                DebugLog.Log("Hotkey", "Stock/push hotkey disabled by config");
                return false;
            }
            containerManager?.PushToContainers();
            DebugLog.Log("Hotkey", "Push to containers triggered");
            return true;
        });

        api.Input.RegisterHotKey("inventorymanager.restock", "IM: Restock from Containers", 
            GlKeys.R, HotkeyType.GUIOrOtherControls, altPressed: true);
        api.Input.SetHotKeyHandler("inventorymanager.restock", _ =>
        {
            if (!ServerConfirmed) return false;
            if (!config.Hotkeys.EnableRestockHotkey)
            {
                DebugLog.Log("Hotkey", "Restock hotkey disabled by config");
                return false;
            }
            OnRestockClicked();
            DebugLog.Log("Hotkey", "Restock triggered");
            return true;
        });

        api.Input.RegisterHotKey("inventorymanager.favorites", "IM: Toggle Favorites GUI", 
            GlKeys.F, HotkeyType.GUIOrOtherControls, altPressed: true);
        api.Input.SetHotKeyHandler("inventorymanager.favorites", _ =>
        {
            if (!ServerConfirmed) return false;
            if (!config.Hotkeys.EnableFavoritesHotkey)
            {
                DebugLog.Log("Hotkey", "Favorites hotkey disabled by config");
                return false;
            }
            favoritesDialog?.Toggle();
            DebugLog.Log("Hotkey", "Favorites toggled");
            return true;
        });
    }

    private bool OnDeleteKeyPressed(KeyCombination comb)
    {
        if (!ServerConfirmed) return false;
        var capi = ApiInstance as ICoreClientAPI;
        if (capi == null) return false;

        var hoveredSlot = capi.World.Player.InventoryManager.CurrentHoveredSlot;
        if (hoveredSlot?.Itemstack == null) return false;

        // Server handles deletion + trashcan storage + sends update
        capi.Network.GetChannel("inventorymanager")?.SendPacket(new ItemDeleteRequest
        {
            InventoryId = hoveredSlot.Inventory.InventoryID,
            SlotId = hoveredSlot.Inventory.GetSlotId(hoveredSlot)
        });
        
        return true;
    }

    public void OnSortClicked()
    {
        if (!ServerConfirmed) return;
        inventorySorter?.SortPlayerInventory();
    }

    public void OnSortContainerClicked()
    {
        if (!ServerConfirmed) return;
        var capi = ApiInstance as ICoreClientAPI;
        if (capi == null || inventorySorter == null) return;

        var openedInvs = capi.World.Player.InventoryManager.OpenedInventories;
        if (openedInvs != null)
        {
            foreach (var inv in openedInvs)
            {
                if (inv is InventoryBasePlayer) continue;
                inventorySorter.SortInventory(inv);
                return;
            }
        }

    }

    public void OnPushClicked() { if (ServerConfirmed) containerManager?.PushToContainers(); }
    public void OnRestockClicked() { if (ServerConfirmed) containerManager?.PullFromContainers(); }
    public void OnLootfilterClicked() { if (ServerConfirmed) blacklistDialog?.TryOpen(); }
    public void OnFavoritesClicked() { if (ServerConfirmed) favoritesDialog?.TryOpen(); }

    public void OnTrashcanClicked()
    {
        if (!ServerConfirmed) return;
        if (trashcanSystem == null || !trashcanSystem.HasItem) return;
        var capi = ApiInstance as ICoreClientAPI;
        if (capi == null) return;

        // Server handles restore + sends update
        capi.Network.GetChannel("inventorymanager")?.SendPacket(new TrashcanRestoreRequest());
    }

    public bool HasItemInTrashcan() => trashcanSystem?.HasItem ?? false;
    public ItemStack? GetTrashcanItem() => trashcanSystem?.ItemInTrashcan;
    public bool IsTrashcanEnabled() => config.EnableTrashcan;

    #region Server-side trashcan storage

    private static void StoreTrashcanItem(IServerPlayer player, ItemStack item)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        item.ToBytes(bw);
        player.Entity.Attributes.SetBytes("inventorymanager:trashcan", ms.ToArray());
    }

    private static ItemStack? GetTrashcanItem(ICoreServerAPI api, IServerPlayer player)
    {
        var bytes = player.Entity.Attributes.GetBytes("inventorymanager:trashcan");
        if (bytes == null || bytes.Length == 0) return null;
        
        try
        {
            using var ms = new MemoryStream(bytes);
            using var br = new BinaryReader(ms);
            var item = new ItemStack();
            item.FromBytes(br);
            item.ResolveBlockOrItem(api.World);
            return item;
        }
        catch
        {
            return null;
        }
    }

    private static void ClearTrashcanItem(IServerPlayer player)
    {
        player.Entity.Attributes.RemoveAttribute("inventorymanager:trashcan");
    }

    private static void SendTrashcanUpdate(ICoreServerAPI api, IServerPlayer player)
    {
        var bytes = player.Entity.Attributes.GetBytes("inventorymanager:trashcan");
        bool hasItem = bytes != null && bytes.Length > 0;
        
        api.Network.GetChannel("inventorymanager").SendPacket(new TrashcanUpdateResponse
        {
            ItemData = hasItem ? bytes : null,
            HasItem = hasItem
        }, player);
    }

    #endregion

    private void SaveConfig()
    {
        if (ApiInstance == null) return;
        try
        {
            ApiInstance.StoreModConfig(config, "inventorymanager.json");
        }
        catch (Exception ex)
        {
            ApiInstance.Logger.Error($"[InventoryManager] Config save failed: {ex.Message}");
        }
    }

    public override void Dispose()
    {
        if (trashcanSystem != null) SaveConfig(); // Only save on client side
        
        // Unpatch Harmony to avoid stale patches on mod reload/disconnect
        harmony?.UnpatchAll("inventorymanager.mod");
        harmony = null;
        ServerConfirmed = false;
        
        DebugLog.Log("Init", "Mod disposing — Harmony unpatched, flushing debug log");
        DebugLog.Flush();
        base.Dispose();
    }
}
