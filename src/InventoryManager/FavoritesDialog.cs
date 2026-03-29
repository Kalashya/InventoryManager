using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace InventoryManager;

/// <summary>
/// Standalone dialog for entering a desired item count.
/// Opened as a proper GuiDialog so VS handles z-order correctly (renders on top of everything).
/// </summary>
public class AmountInputDialog : GuiDialog
{
    private readonly string itemName;
    private readonly int defaultAmount;
    private readonly Action<int> onConfirm;

    public override string ToggleKeyCombinationCode => "inventorymanager.amountinput";

    // Render on top of FavoritesDialog (which uses default 0.1)
    public override double DrawOrder => 0.5;

    // Process keyboard input before FavoritesDialog
    public override double InputOrder => 0.1;

    public AmountInputDialog(ICoreClientAPI capi, string itemName, int defaultAmount, Action<int> onConfirm) : base(capi)
    {
        this.itemName = itemName;
        this.defaultAmount = defaultAmount;
        this.onConfirm = onConfirm;
    }

    public override bool TryOpen()
    {
        if (base.TryOpen())
        {
            ComposeDialog();
            return true;
        }
        return false;
    }

    private void ComposeDialog()
    {
        double dlgW = 280;

        var bgBounds = ElementBounds.Fixed(0, 0, dlgW, 100).WithFixedPadding(GuiStyle.ElementToDialogPadding);
        bgBounds.BothSizing = ElementSizing.FitToChildren;

        var dialogBounds = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle);

        double yPos = 35;
        var nameLabelBounds = ElementBounds.Fixed(0, yPos, dlgW, 20);
        yPos += 24;
        var hintBounds = ElementBounds.Fixed(0, yPos, dlgW, 16);
        yPos += 22;
        var inputBounds = ElementBounds.Fixed(0, yPos, 100, 25);
        var okBtnBounds = ElementBounds.Fixed(110, yPos, 60, 25);
        var cancelBtnBounds = ElementBounds.Fixed(175, yPos, 60, 25);

        bgBounds.WithChildren(nameLabelBounds, hintBounds, inputBounds, okBtnBounds, cancelBtnBounds);

        SingleComposer = capi.Gui
            .CreateCompo("inventorymanager-amountinput", dialogBounds)
            .AddShadedDialogBG(bgBounds)
            .AddDialogTitleBar(Lang.Get("inventorymanager:gui-title-setamount"), () => TryClose())
            .BeginChildElements(bgBounds)
            .AddStaticText(itemName, CairoFont.WhiteSmallText(), nameLabelBounds)
            .AddStaticText(Lang.Get("inventorymanager:favorites-amount-hint"), CairoFont.WhiteSmallText().WithFontSize(12), hintBounds)
            .AddTextInput(inputBounds, _ => { }, CairoFont.WhiteSmallText(), "amountinput")
            .AddSmallButton(Lang.Get("inventorymanager:btn-ok"), OnConfirmClicked, okBtnBounds, EnumButtonStyle.Normal)
            .AddSmallButton(Lang.Get("inventorymanager:btn-cancel"), () => { TryClose(); return true; }, cancelBtnBounds, EnumButtonStyle.Normal)
            .EndChildElements()
            .Compose();

        SingleComposer.GetTextInput("amountinput")?.SetValue(defaultAmount.ToString());
    }

    private bool OnConfirmClicked()
    {
        string rawText = SingleComposer?.GetTextInput("amountinput")?.GetText() ?? "1";
        if (!int.TryParse(rawText, out int amount) || amount < 1)
        {
            amount = 1;
        }
        onConfirm(amount);
        TryClose();
        return true;
    }

    public override void OnKeyDown(KeyEvent args)
    {
        if (args.KeyCode == (int)GlKeys.Enter || args.KeyCode == (int)GlKeys.KeypadEnter)
        {
            OnConfirmClicked();
            args.Handled = true;
            return;
        }
        if (args.KeyCode == (int)GlKeys.Escape)
        {
            TryClose();
            args.Handled = true;
            return;
        }
        base.OnKeyDown(args);
    }
}

/// <summary>
/// GUI Dialog for managing favorite items with desired restock counts.
/// Players add items by dragging onto the grid or pressing "Add Held Item".
/// Both methods open an amount-input dialog.
/// Click to edit amount, right-click to remove.
/// </summary>
public class FavoritesDialog : GuiDialog
{
    private readonly InventoryManagerConfig config;
    private readonly Action saveConfigAction;

    private DummyInventory? favoritesInv;
    private List<(string code, CollectibleObject collectible, int desiredCount)> favoritesList = new();

    // Reference to the currently open amount-input dialog (if any)
    private AmountInputDialog? amountDialog;

    private const int gridColumns = 8;
    private const int maxFavRows = 4;

    public FavoritesDialog(ICoreClientAPI capi, InventoryManagerConfig config, Action saveConfigAction) : base(capi)
    {
        this.config = config;
        this.saveConfigAction = saveConfigAction;
    }

    public override string ToggleKeyCombinationCode => "inventorymanager.togglefavorites";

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

    private void BuildFavoritesList()
    {
        favoritesList.Clear();
        foreach (var (code, count) in config.FavoriteItems)
        {
            var collectible = capi.World.FindCollectible(code);
            if (collectible != null)
            {
                favoritesList.Add((code, collectible, count));
            }
        }
    }

    /// <summary>
    /// Create a locked DummyInventory whose slots reject all player transfers.
    /// </summary>
    private DummyInventory CreateLockedInventory(int slotCount)
    {
        var inv = new DummyInventory(capi, slotCount);
        inv.TakeLocked = true;
        inv.PutLocked = true;
        return inv;
    }

    private void ComposeDialog()
    {
        BuildFavoritesList();

        // --- Favorites grid ---
        int favCount = favoritesList.Count;
        int favTotalRows = Math.Max((int)Math.Ceiling(favCount / (float)gridColumns), 1);
        int favSlotCount = favTotalRows * gridColumns;
        favoritesInv = CreateLockedInventory(favSlotCount);
        for (int i = 0; i < favoritesList.Count && i < favSlotCount; i++)
        {
            favoritesInv[i].Itemstack = new ItemStack(favoritesList[i].collectible, favoritesList[i].desiredCount);
        }

        // Layout calculations
        double slotSize = GuiElementPassiveItemSlot.unscaledSlotSize;
        double pad = GuiElementItemSlotGridBase.unscaledSlotPadding;
        double gridWidth = gridColumns * (slotSize + pad) + pad;
        double elemToDlgPad = GuiStyle.ElementToDialogPadding;
        double insetPad = 6;

        int favVisRows = Math.Min(favTotalRows, maxFavRows);
        double favVisH = favVisRows * (slotSize + pad) + pad;
        double favFullH = favTotalRows * (slotSize + pad) + pad;
        bool favNeedsScroll = favTotalRows > maxFavRows;

        double yPos = 35; // after title bar

        // Add Held Item button
        var addBtnBounds = ElementBounds.Fixed(0, yPos, gridWidth, 30);
        yPos += 35;

        // Favorites label
        var favLabelBounds = ElementBounds.Fixed(0, yPos, gridWidth, 20);
        yPos += 22;

        // Favorites inset
        double favInsetY = yPos;
        var favInsetBounds = ElementBounds.Fixed(0, favInsetY, gridWidth + insetPad * 2, favVisH + insetPad * 2);
        var favClipBounds = ElementBounds.Fixed(insetPad, favInsetY + insetPad, gridWidth, favVisH);
        var favGridBounds = ElementBounds.Fixed(0, 0, gridWidth, favFullH);
        var favScrollBounds = ElementBounds.Fixed(gridWidth + insetPad * 2 + 3, favInsetY, 10, favVisH + insetPad * 2);
        yPos = favInsetY + favVisH + insetPad * 2 + 5;

        var favHelpBounds = ElementBounds.Fixed(0, yPos, gridWidth, 16);
        yPos += 20;

        // Info row
        var countLabelBounds = ElementBounds.Fixed(0, yPos, gridWidth, 18);
        yPos += 22;

        // Background
        var bgBounds = ElementBounds.Fill.WithFixedPadding(elemToDlgPad);
        bgBounds.BothSizing = ElementSizing.FitToChildren;
        bgBounds.WithChildren(addBtnBounds, favLabelBounds, favInsetBounds, favHelpBounds, countLabelBounds);

        var dialogBounds = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle);

        var composer = capi.Gui
            .CreateCompo("inventorymanager-favorites", dialogBounds)
            .AddShadedDialogBG(bgBounds)
            .AddDialogTitleBar(Lang.Get("inventorymanager:gui-title-favorites"), () => TryClose())
            .BeginChildElements(bgBounds)
            .AddSmallButton(Lang.Get("inventorymanager:btn-add-held-to-favorites"), OnAddHeldItem, addBtnBounds)
            .AddStaticText(Lang.Get("inventorymanager:favorites-count", favoritesList.Count), CairoFont.WhiteSmallText(), favLabelBounds)
            .AddInset(favInsetBounds, 3);

        if (favNeedsScroll)
        {
            composer
                .AddVerticalScrollbar(OnFavScrollValue, favScrollBounds, "favscroll")
                .BeginClip(favClipBounds)
                    .AddItemSlotGrid(favoritesInv, OnFavSlotClick, gridColumns, favGridBounds, "favgrid")
                .EndClip();
        }
        else
        {
            var noScrollFavGridBounds = ElementBounds.Fixed(insetPad, favInsetY + insetPad, gridWidth, favVisH);
            composer.AddItemSlotGrid(favoritesInv, OnFavSlotClick, gridColumns, noScrollFavGridBounds, "favgrid");
        }

        composer.AddStaticText(Lang.Get("inventorymanager:favorites-drag-help"), CairoFont.WhiteSmallText().WithFontSize(12), favHelpBounds);
        composer.AddStaticText(Lang.Get("inventorymanager:favorites-info"), CairoFont.WhiteSmallText().WithFontSize(12), countLabelBounds);

        SingleComposer = composer
            .EndChildElements()
            .Compose();

        // Set scrollbar heights
        if (favNeedsScroll)
        {
            SingleComposer.GetScrollbar("favscroll")?.SetHeights((float)favVisH, (float)favFullH);
        }
    }

    private void OnFavScrollValue(float value)
    {
        var grid = SingleComposer?.GetSlotGrid("favgrid");
        if (grid != null)
        {
            grid.Bounds.fixedY = 0 - GuiElementItemSlotGridBase.unscaledSlotPadding - value;
            grid.Bounds.CalcWorldBounds();
        }
    }

    // ────────────────────────────────────────────────────────────────
    //  Amount-input (proper GuiDialog for correct z-order)
    // ────────────────────────────────────────────────────────────────

    private void ShowAmountInput(CollectibleObject collectible, string itemCode, int currentAmount)
    {
        // Close any existing amount dialog
        amountDialog?.TryClose();

        string itemName = new ItemStack(collectible, 1).GetName();

        amountDialog = new AmountInputDialog(capi, itemName, currentAmount, (amount) =>
        {
            config.FavoriteItems[itemCode] = amount;
            saveConfigAction?.Invoke();
            ComposeDialog();
        });

        amountDialog.TryOpen();
    }

    // ────────────────────────────────────────────────────────────────
    //  Slot click handlers
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Clicked on the favorites grid.
    /// If cursor has an item → add to favorites (opens amount input), item stays on cursor.
    /// Left-click on existing favorite → edit amount.
    /// Right-click on existing favorite → remove.
    /// </summary>
    private void OnFavSlotClick(object packet)
    {
        // Check if player has an item on their cursor (drag-to-add)
        var mouseSlot = capi.World.Player.InventoryManager.MouseItemSlot;
        if (mouseSlot?.Itemstack != null)
        {
            // Player dragged an item onto the favorites grid → add to favorites
            var collectible = mouseSlot.Itemstack.Collectible;
            string code = collectible.Code.ToString();
            int defaultAmount = config.FavoriteItems.ContainsKey(code)
                ? config.FavoriteItems[code]
                : collectible.MaxStackSize;
            ShowAmountInput(collectible, code, defaultAmount);
            return;
        }

        // No cursor item — player clicked on a displayed favorite
        ClearMouseSlot();

        var hoveredSlot = capi.World.Player.InventoryManager.CurrentHoveredSlot;
        CollectibleObject? clickedFav = hoveredSlot?.Itemstack?.Collectible;
        if (clickedFav == null) return;

        string favCode = clickedFav.Code.ToString();
        if (!config.FavoriteItems.ContainsKey(favCode)) return;

        bool isRightClick = capi.Input.MouseButton.Right;

        if (isRightClick)
        {
            config.FavoriteItems.Remove(favCode);
            saveConfigAction?.Invoke();
            ComposeDialog();
        }
        else
        {
            ShowAmountInput(clickedFav, favCode, config.FavoriteItems[favCode]);
        }
    }

    /// <summary>
    /// "Add Held Item" button — takes the active hotbar item and opens amount input.
    /// </summary>
    private bool OnAddHeldItem()
    {
        var player = capi.World.Player;
        var heldSlot = player?.InventoryManager?.ActiveHotbarSlot;

        if (heldSlot?.Itemstack != null)
        {
            string itemCode = heldSlot.Itemstack.Collectible.Code.ToString();
            int defaultAmount = config.FavoriteItems.ContainsKey(itemCode)
                ? config.FavoriteItems[itemCode]
                : heldSlot.Itemstack.Collectible.MaxStackSize;
            ShowAmountInput(heldSlot.Itemstack.Collectible, itemCode, defaultAmount);
        }
        return true;
    }

    private void ClearMouseSlot()
    {
        var mouse = capi.World.Player.InventoryManager.MouseItemSlot;
        if (mouse?.Itemstack != null)
        {
            mouse.Itemstack = null;
            mouse.MarkDirty();
        }
    }

    public override void OnMouseWheel(MouseWheelEventArgs args)
    {
        if (SingleComposer?.Bounds != null)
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
    }

    public override bool TryClose()
    {
        amountDialog?.TryClose();
        amountDialog = null;
        return base.TryClose();
    }
}
