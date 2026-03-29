using System.Reflection;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace InventoryManager;

/// <summary>
/// Overlay GUI shown when player inventory is open.
/// Buttons: Sort Inventory, Sort Container, Stock, Restock, Filters, Trashcan.
/// Free-floating, movable dialog with saved position and close button.
/// Renders behind other dialogs (low DrawOrder).
/// </summary>
public class InventoryOverlayGui : GuiDialog
{
    private readonly InventoryManagerConfig config;
    private readonly Action onSortClicked;
    private readonly Action onSortContainerClicked;
    private readonly Action onPushClicked;
    private readonly Action onRestockClicked;
    private readonly Action onRestoreTrashcanClicked;
    private readonly Action onLootfilterClicked;
    private readonly Action onFavoritesClicked;
    private readonly Func<bool> hasTrashcanItem;
    private readonly Func<ItemStack?> getTrashcanItem;
    private readonly Func<bool> isTrashcanEnabled;
    private readonly Action saveConfigAction;
    private DummyInventory? trashInv;
    private ItemStack? placeholderStack;
    private int openedContainers = 0;
    
    // Render behind player inventory and other dialogs
    public override double DrawOrder => 0.05;
    
    // Don't grab the mouse — behave like a HUD overlay
    public override bool PrefersUngrabbedMouse => false;
    
    public override string ToggleKeyCombinationCode => "";
    
    public override EnumDialogType DialogType => EnumDialogType.HUD;
    
    public InventoryOverlayGui(ICoreClientAPI capi, 
        InventoryManagerConfig config,
        Action onSort, 
        Action onSortContainer,
        Action onPush, 
        Action onRestock,
        Action onRestoreTrashcan,
        Action onLootfilter,
        Action onFavorites,
        Func<bool> hasTrashcanItem,
        Func<ItemStack?> getTrashcanItem,
        Func<bool> isTrashcanEnabled,
        Action saveConfigAction) : base(capi)
    {
        this.config = config;
        this.onSortClicked = onSort;
        this.onSortContainerClicked = onSortContainer;
        this.onPushClicked = onPush;
        this.onRestockClicked = onRestock;
        this.onRestoreTrashcanClicked = onRestoreTrashcan;
        this.onLootfilterClicked = onLootfilter;
        this.onFavoritesClicked = onFavorites;
        this.hasTrashcanItem = hasTrashcanItem;
        this.getTrashcanItem = getTrashcanItem;
        this.isTrashcanEnabled = isTrashcanEnabled;
        this.saveConfigAction = saveConfigAction;
        
        Setup();
    }

    /// <summary>
    /// Measure actual text width using Cairo for proper i18n support.
    /// CairoFont.GetTextExtents creates a temp surface internally.
    /// </summary>
    private double BtnW(string text)
    {
        try
        {
            double measured = CairoFont.SmallButtonText().GetTextExtents(text).Width;
            // GetTextExtents returns scaled pixels; convert back to unscaled for bounds
            return Math.Max(60, measured / GuiElement.scaled(1) + 14);
        }
        catch
        {
            // Fallback: generous character estimate for non-Latin scripts
            return Math.Max(60, text.Length * 12.0 + 18);
        }
    }
    
    private void Setup()
    {
        // Resolve localized button labels
        string lblSort = Lang.Get("inventorymanager:btn-sort-inventory");
        string lblStock = Lang.Get("inventorymanager:btn-stock");
        string lblSortCtn = Lang.Get("inventorymanager:btn-sort-container");
        string lblRestock = Lang.Get("inventorymanager:btn-restock");
        string lblRestore = Lang.Get("inventorymanager:btn-restore-item");
        string lblFavorites = Lang.Get("inventorymanager:btn-favorites");
        string lblFilters = Lang.Get("inventorymanager:btn-filters");

        trashInv = new DummyInventory(capi, 1);
        RefreshTrashcanSlot();

        var dialogBounds = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.None);
        
        // Use saved position or default to left-top
        if (config.OverlayPosX >= 0 && config.OverlayPosY >= 0)
        {
            dialogBounds.fixedX = config.OverlayPosX;
            dialogBounds.fixedY = config.OverlayPosY;
        }
        else
        {
            dialogBounds.fixedX = 10;
            dialogBounds.fixedY = 200;
        }
        
        double inset = 10; // inner margin from background edges
        double yPos = GuiStyle.TitleBarHeight + inset;
        double btnH = 30;
        double gap = 5;

        // Dynamic widths per button
        double sortW = BtnW(lblSort);
        double stockW = BtnW(lblStock);
        double sortCtnW = BtnW(lblSortCtn);
        double restockW = BtnW(lblRestock);
        double restoreW = BtnW(lblRestore);
        double favoritesW = BtnW(lblFavorites);
        double filtersW = BtnW(lblFilters);
        
        // Collect visible buttons for row layout
        var row1Buttons = new List<(string label, double width, string key, ActionConsumable handler)>();
        var row2Buttons = new List<(string label, double width, string key, ActionConsumable handler)>();
        
        if (config.Buttons.EnableSortButton) row1Buttons.Add((lblSort, sortW, "sort", OnSortButton));
        if (config.Buttons.EnableStockButton) row1Buttons.Add((lblStock, stockW, "push", OnPushButton));
        if (config.Buttons.EnableFavoritesButton) row1Buttons.Add((lblFavorites, favoritesW, "favorites", OnFavoritesButton));
        
        if (config.Buttons.EnableSortContainerButton) row2Buttons.Add((lblSortCtn, sortCtnW, "sortctn", OnSortContainerButton));
        if (config.Buttons.EnableRestockButton) row2Buttons.Add((lblRestock, restockW, "restock", OnRestockButton));
        if (config.Buttons.EnableFiltersButton) row2Buttons.Add((lblFilters, filtersW, "lootfilter", OnLootfilterButton));
        
        var bgBounds = ElementBounds.Fill.WithFixedPadding(5);
        bgBounds.BothSizing = ElementSizing.FitToChildren;
        
        var childBounds = new List<ElementBounds>();
        
        var composer = capi.Gui
            .CreateCompo("inventorymanager-overlay", dialogBounds)
            .AddDialogBG(bgBounds, true)
            .AddDialogTitleBar(Lang.Get("inventorymanager:gui-title-inventorytools"), OnCloseClicked);
        
        // Row 1
        double xPos = inset;
        foreach (var (label, width, key, handler) in row1Buttons)
        {
            var bounds = ElementBounds.Fixed(xPos, yPos, width, btnH);
            childBounds.Add(bounds);
            composer.AddSmallButton(label, handler, bounds, EnumButtonStyle.Normal, key);
            xPos += width + gap;
        }
        
        // Row 2
        double row2Y = yPos + btnH + gap;
        xPos = inset;
        foreach (var (label, width, key, handler) in row2Buttons)
        {
            var bounds = ElementBounds.Fixed(xPos, row2Y, width, btnH);
            childBounds.Add(bounds);
            composer.AddSmallButton(label, handler, bounds, EnumButtonStyle.Normal, key);
            xPos += width + gap;
        }
        
        // Row 3: Trashcan (if enabled)
        if (isTrashcanEnabled() && config.EnableTrashcan)
        {
            double row3Y = row2Y + btnH + gap;
            double slotSize = GuiElementPassiveItemSlot.unscaledSlotSize;
            
            var trashSlotBounds = ElementBounds.Fixed(inset, row3Y, slotSize, slotSize);
            childBounds.Add(trashSlotBounds);
            composer.AddInset(trashSlotBounds, 2);
            AddPassiveItemSlotCompat(composer, trashSlotBounds, trashInv!, trashInv![0]);
            
            if (config.Buttons.EnableRestoreButton)
            {
                double slotCenterY = row3Y + (slotSize - btnH) / 2;
                var trashRestoreBounds = ElementBounds.Fixed(inset + slotSize + gap, slotCenterY, restoreW, btnH);
                childBounds.Add(trashRestoreBounds);
                composer.AddSmallButton(lblRestore, OnRestoreButton, trashRestoreBounds, EnumButtonStyle.Normal, "restore");
            }
        }
        
        bgBounds.WithChildren(childBounds.ToArray());
        
        SingleComposer = composer.Compose();
    }

    /// <summary>
    /// Call AddPassiveItemSlot via reflection so the compiled IL does not
    /// hard-reference either the 5-param (pre1/pre2) or 6-param (pre3+)
    /// overload. Works on any 1.22 pre-release.
    /// </summary>
    private static void AddPassiveItemSlotCompat(GuiComposer composer, ElementBounds bounds, IInventory inventory, ItemSlot slot)
    {
        var method = typeof(GuiComposerHelpers)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == "AddPassiveItemSlot");

        if (method == null) return;

        var parameters = method.GetParameters();
        if (parameters.Length == 6) // pre3+: composer, bounds, inventory, slot, drawBackground, key
            method.Invoke(null, new object?[] { composer, bounds, inventory, slot, true, null });
        else if (parameters.Length == 5) // pre1/pre2: composer, bounds, inventory, slot, drawBackground
            method.Invoke(null, new object[] { composer, bounds, inventory, slot, true });
    }

    private void OnCloseClicked()
    {
        // Save position before closing
        SavePosition();
        TryClose();
    }
    
    private void SavePosition()
    {
        if (SingleComposer?.Bounds == null) return;
        config.OverlayPosX = SingleComposer.Bounds.fixedX;
        config.OverlayPosY = SingleComposer.Bounds.fixedY;
        saveConfigAction?.Invoke();
        InventoryManagerMod.DebugLog.Log("GUI", $"Overlay position saved: ({config.OverlayPosX:F0}, {config.OverlayPosY:F0})");
    }

    private ItemStack? GetPlaceholderStack()
    {
        if (placeholderStack == null)
        {
            var item = capi.World?.GetItem(new AssetLocation("inventorymanager", "trashcanplaceholder"));
            if (item != null)
            {
                placeholderStack = new ItemStack(item, 1);
            }
        }
        return placeholderStack;
    }
    
    private void RefreshTrashcanSlot()
    {
        if (trashInv == null) return;
        var trashItem = getTrashcanItem();
        if (trashItem != null)
        {
            trashInv[0].Itemstack = trashItem.Clone();
        }
        else
        {
            // Show placeholder icon when trashcan is empty
            trashInv[0].Itemstack = GetPlaceholderStack()?.Clone();
        }
        trashInv[0].MarkDirty();
    }

    public void RefreshTrashcanDisplay()
    {
        RefreshTrashcanSlot();
        SingleComposer?.ReCompose();
    }

    public void OpenDialog(ElementBounds? parent)
    {
        RefreshTrashcanSlot();
        
        // If we have a saved position, use it (free-floating)
        if (config.OverlayPosX >= 0 && config.OverlayPosY >= 0)
        {
            SingleComposer.Bounds.WithAlignment(EnumDialogArea.None);
            SingleComposer.Bounds.fixedX = config.OverlayPosX;
            SingleComposer.Bounds.fixedY = config.OverlayPosY;
        }
        else if (parent != null)
        {
            // First open: position below inventory, then save
            SingleComposer.Bounds.WithAlignment(EnumDialogArea.None);
            double x = parent.renderX / GuiElement.scaled(1);
            double y = (parent.renderY + parent.OuterHeight + 10) / GuiElement.scaled(1);
            SingleComposer.Bounds.fixedX = x;
            SingleComposer.Bounds.fixedY = y;
        }
        
        SingleComposer.ReCompose();
        TryOpen();
    }
    
    public void OnInventoryOpened(ElementBounds? parent)
    {
        // Don't show overlay if server hasn't confirmed mod is active
        if (!InventoryManagerMod.ServerConfirmed) return;
        openedContainers++;
        if (openedContainers == 1) OpenDialog(parent);
    }
    
    public void OnInventoryClosed()
    {
        openedContainers--;
        if (openedContainers <= 0)
        {
            SavePosition();
            TryClose();
        }
    }
    
    // Don't close on Escape — it's a HUD element
    public override bool OnEscapePressed() => false;

    private bool OnSortButton() { onSortClicked?.Invoke(); return true; }
    private bool OnSortContainerButton() { onSortContainerClicked?.Invoke(); return true; }
    private bool OnPushButton() { onPushClicked?.Invoke(); return true; }
    private bool OnRestockButton() { onRestockClicked?.Invoke(); return true; }
    private bool OnLootfilterButton() { onLootfilterClicked?.Invoke(); return true; }
    private bool OnFavoritesButton() { onFavoritesClicked?.Invoke(); return true; }

    private bool OnRestoreButton()
    {
        if (hasTrashcanItem())
        {
            onRestoreTrashcanClicked?.Invoke();
            // Server will send TrashcanUpdateResponse, triggering RefreshTrashcanDisplay()
        }
        return true;
    }
}
