using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace InventoryManager;

/// <summary>
/// GUI Dialog for managing inventory blacklists - displays items in a scrollable visual grid.
/// Click an item to remove it from the blacklist.
/// Uses the canonical VS scrollable inventory pattern (BeginClip + scrollbar).
/// Supports 3 tabs: Loot Filter, Stock Filter, Restock Filter
/// </summary>
public class BlacklistDialog : GuiDialog
{
    private readonly InventoryManagerConfig config;
    private readonly Action saveConfigAction;
    private DummyInventory? displayInv;
    private const int gridColumns = 8;
    private const int maxVisibleRows = 4;
    private string currentTab = "loot"; // "loot", "stock", "restock"

    public BlacklistDialog(ICoreClientAPI capi, InventoryManagerConfig config, Action saveConfigAction) : base(capi)
    {
        this.config = config;
        this.saveConfigAction = saveConfigAction;
    }

    public override string ToggleKeyCombinationCode => "inventorymanager.toggleblacklist";

    public override bool TryOpen()
    {
        if (base.TryOpen())
        {
            ComposeDialog();
            return true;
        }
        return false;
    }

    public override void OnGuiOpened()
    {
        base.OnGuiOpened();
        ComposeDialog();
    }

    private void ComposeDialog()
    {
        // Get current blacklist based on active tab
        var currentBlacklist = config.GetBlacklistByType(currentTab);
        
        // Build the display inventory from blacklisted item codes
        int itemCount = currentBlacklist.Count;
        int totalRows = Math.Max((int)Math.Ceiling(itemCount / (float)gridColumns), 1);
        int slotCount = totalRows * gridColumns;

        displayInv = new DummyInventory(capi, slotCount);
        
        int slotIdx = 0;
        for (int i = 0; i < currentBlacklist.Count; i++)
        {
            string code = currentBlacklist[i];
            var collectible = capi.World.FindCollectible(code);
            if (collectible != null)
            {
                displayInv[slotIdx].Itemstack = new ItemStack(collectible, 1);
                slotIdx++;
            }
        }

        // Calculate sizes
        double slotSize = GuiElementPassiveItemSlot.unscaledSlotSize;
        double pad = GuiElementItemSlotGridBase.unscaledSlotPadding;
        double gridWidth = gridColumns * (slotSize + pad) + pad;
        int visibleRows = Math.Min(totalRows, maxVisibleRows);
        double visibleHeight = visibleRows * (slotSize + pad) + pad;
        double fullHeight = totalRows * (slotSize + pad) + pad;
        double elemToDlgPad = GuiStyle.ElementToDialogPadding;
        double insetPad = 6;
        bool needsScrollbar = totalRows > maxVisibleRows;

        // Layout from top to bottom
        double yPos = 35; // after title bar

        // 0) Tab buttons — measure text to handle long translations
        string lootTabText = Lang.Get("inventorymanager:tab-loot-filter");
        string stockTabText = Lang.Get("inventorymanager:tab-stock-filter");
        string restockTabText = Lang.Get("inventorymanager:tab-restock-filter");

        double MeasureTab(string text)
        {
            try
            {
                double w = CairoFont.SmallButtonText().GetTextExtents(text).Width;
                return Math.Max(60, w / GuiElement.scaled(1) + 16);
            }
            catch { return Math.Max(60, text.Length * 12.0 + 20); }
        }

        double lootW = MeasureTab(lootTabText);
        double stockW = MeasureTab(stockTabText);
        double restockW = MeasureTab(restockTabText);
        // Use consistent width: max of all tabs and grid-third
        double tabWidth = Math.Max(gridWidth / 3.0, Math.Max(lootW, Math.Max(stockW, restockW)));

        var lootTabBounds = ElementBounds.Fixed(0, yPos, tabWidth, 25);
        var stockTabBounds = ElementBounds.Fixed(tabWidth, yPos, tabWidth, 25);
        var restockTabBounds = ElementBounds.Fixed(tabWidth * 2, yPos, tabWidth, 25);
        yPos += 30;

        // 1) Label
        var labelBounds = ElementBounds.Fixed(0, yPos, gridWidth, 20);
        yPos += 25;

        // 2) Inset (visual border around the grid area) - sized to visible area only
        double insetY = yPos;
        var insetBounds = ElementBounds.Fixed(0, insetY, gridWidth + insetPad * 2, visibleHeight + insetPad * 2);
        
        // 3) Clipping bounds inside the inset (constrains grid rendering)
        var clippingBounds = ElementBounds.Fixed(insetPad, insetY + insetPad, gridWidth, visibleHeight);
        
        // 4) Full grid bounds (positioned at 0,0 relative to clip - scrollbar shifts it)
        var fullGridBounds = ElementBounds.Fixed(0, 0, gridWidth, fullHeight);

        // 5) Scrollbar bounds - to the right of the inset
        var scrollbarBounds = ElementBounds.Fixed(gridWidth + insetPad * 2 + 3, insetY, 10, visibleHeight + insetPad * 2);

        yPos = insetY + visibleHeight + insetPad * 2 + 10;

        // 6) Help text
        var helpBounds = ElementBounds.Fixed(0, yPos, gridWidth, 18);
        yPos += 22;

        // 7) Add button
        var addBtnBounds = ElementBounds.Fixed(0, yPos, gridWidth, 30);

        // Background
        var bgBounds = ElementBounds.Fill.WithFixedPadding(elemToDlgPad);
        bgBounds.BothSizing = ElementSizing.FitToChildren;
        bgBounds.WithChildren(lootTabBounds, stockTabBounds, restockTabBounds, labelBounds, insetBounds, helpBounds, addBtnBounds);

        var dialogBounds = ElementStdBounds
            .AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle);

        string tabTitle = currentTab switch
        {
            "stock" => Lang.Get("inventorymanager:label-stock-blacklist", currentBlacklist.Count),
            "restock" => Lang.Get("inventorymanager:label-restock-blacklist", currentBlacklist.Count),
            _ => Lang.Get("inventorymanager:label-loot-blacklist", currentBlacklist.Count)
        };

        string tabButtonText = Lang.Get("inventorymanager:btn-blacklist-held");

        var composer = capi.Gui
            .CreateCompo("inventorymanager-blacklist", dialogBounds)
            .AddShadedDialogBG(bgBounds)
            .AddDialogTitleBar(Lang.Get("inventorymanager:gui-title-itemfilters"), () => TryClose())
            .BeginChildElements(bgBounds)
            .AddSmallButton(lootTabText, () => SwitchTab("loot"), lootTabBounds, currentTab == "loot" ? EnumButtonStyle.MainMenu : EnumButtonStyle.Normal, "loottab")
            .AddSmallButton(stockTabText, () => SwitchTab("stock"), stockTabBounds, currentTab == "stock" ? EnumButtonStyle.MainMenu : EnumButtonStyle.Normal, "stocktab")
            .AddSmallButton(restockTabText, () => SwitchTab("restock"), restockTabBounds, currentTab == "restock" ? EnumButtonStyle.MainMenu : EnumButtonStyle.Normal, "restocktab")
            .AddStaticText(tabTitle, CairoFont.WhiteSmallText(), labelBounds)
            .AddInset(insetBounds, 3);

        if (needsScrollbar)
        {
            composer
                .AddVerticalScrollbar(OnNewScrollbarValue, scrollbarBounds, "scrollbar")
                .BeginClip(clippingBounds)
                    .AddItemSlotGrid(displayInv, OnSlotClick, gridColumns, fullGridBounds, "blacklistgrid")
                .EndClip();
        }
        else
        {
            var gridBounds = ElementBounds.Fixed(insetPad, insetY + insetPad, gridWidth, visibleHeight);
            composer.AddItemSlotGrid(displayInv, OnSlotClick, gridColumns, gridBounds, "blacklistgrid");
        }

        SingleComposer = composer
            .AddStaticText(Lang.Get("inventorymanager:blacklist-help"), CairoFont.WhiteSmallText().WithFontSize(12), helpBounds)
            .AddSmallButton(tabButtonText, OnAddHeldItem, addBtnBounds)
            .EndChildElements()
            .Compose();

        if (needsScrollbar)
        {
            SingleComposer.GetScrollbar("scrollbar").SetHeights((float)visibleHeight, (float)fullHeight);
        }
    }
    
    private bool SwitchTab(string newTab)
    {
        currentTab = newTab;
        ComposeDialog();
        return true;
    }

    private void OnNewScrollbarValue(float value)
    {
        var gridElement = SingleComposer.GetSlotGrid("blacklistgrid");
        if (gridElement != null)
        {
            gridElement.Bounds.fixedY = 0 - GuiElementItemSlotGridBase.unscaledSlotPadding - value;
            gridElement.Bounds.CalcWorldBounds();
        }
    }

    private void OnSlotClick(object packet)
    {
        // VS inventory system already processed the click (pick up / place / swap)
        // before this callback fires. We must examine both slots to determine intent.
        var mouseSlot = capi.World.Player.InventoryManager.MouseItemSlot;
        var hoveredSlot = capi.World.Player.InventoryManager.CurrentHoveredSlot;

        // Snapshot & clean up both slots
        ItemStack? fromMouse = mouseSlot?.Itemstack?.Clone();
        ItemStack? fromSlot = null;

        if (hoveredSlot?.Inventory == displayInv && hoveredSlot?.Itemstack != null)
        {
            fromSlot = hoveredSlot.Itemstack.Clone();
            hoveredSlot.Itemstack = null;
            hoveredSlot.MarkDirty();
        }
        if (mouseSlot?.Itemstack != null)
        {
            mouseSlot.Itemstack = null;
            mouseSlot.MarkDirty();
        }

        var blacklist = config.GetBlacklistByType(currentTab);

        if (fromSlot != null)
        {
            // Swap or Place: cursor item ended up in slot → ADD to filter, restore to cursor.
            string playerCode = fromSlot.Collectible.Code.ToString();
            config.AddBlacklistedItem(playerCode, currentTab);
            saveConfigAction?.Invoke();
            if (mouseSlot != null) { mouseSlot.Itemstack = fromSlot; mouseSlot.MarkDirty(); }
        }
        else if (fromMouse != null)
        {
            // Pick up: display item was picked up to cursor (cursor was empty).
            // Intent: REMOVE display item from filter.
            string displayCode = fromMouse.Collectible.Code.ToString();
            if (blacklist.Contains(displayCode))
            {
                config.RemoveBlacklistedItem(displayCode, currentTab);
                saveConfigAction?.Invoke();
            }
        }
        else
        {
            return; // Empty slot clicked with empty cursor — no-op
        }

        ComposeDialog();
    }

    private bool OnAddHeldItem()
    {
        var player = capi.World.Player;
        var heldSlot = player?.InventoryManager?.ActiveHotbarSlot;
        
        if (heldSlot?.Itemstack != null)
        {
            string itemCode = heldSlot.Itemstack.Collectible.Code.ToString();
            config.AddBlacklistedItem(itemCode, currentTab);
            saveConfigAction?.Invoke();
            ComposeDialog();
        }
        return true;
    }

    /// <summary>
    /// Only handle mouse wheel when the cursor is inside the dialog bounds.
    /// Prevents the blacklist dialog from stealing scroll focus from the game.
    /// </summary>
    public override void OnMouseWheel(MouseWheelEventArgs args)
    {
        if (SingleComposer != null && SingleComposer.Bounds != null)
        {
            double mouseX = capi.Input.MouseX;
            double mouseY = capi.Input.MouseY;
            var bounds = SingleComposer.Bounds;
            
            if (mouseX >= bounds.renderX && mouseX <= bounds.renderX + bounds.OuterWidth
                && mouseY >= bounds.renderY && mouseY <= bounds.renderY + bounds.OuterHeight)
            {
                base.OnMouseWheel(args);
                return;
            }
        }
        // Don't consume the event — let it pass through to the game
    }
}