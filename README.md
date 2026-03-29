# Inventory Manager for Vintage Story

A quality-of-life mod for managing your inventory efficiently. Sort items, push/pull to nearby containers (including crates), filter loot, and safely delete items — all with hotkeys and GUI buttons.

## How to Use

### GUI Toolbar
Open your inventory (default: **E**). An **Inventory Tools** toolbar appears. The toolbar is **free-floating** — drag it anywhere on screen. Its position is saved between sessions. Close it with the **X** button on the title bar. The toolbar also shows a **Trashcan** slot displaying the last deleted item — click **Restore >>** to get it back.

### Hotkeys
All hotkeys are remappable in **Settings → Controls** (search for "IM:"). Each hotkey can be independently disabled in config.

| Default | Action |
|---------|--------|
| **Alt+S** | Sort your inventory A-Z |
| **Alt+D** | Sort the currently open container A-Z |
| **Alt+P** | Push items to nearby containers |
| **Alt+R** | Restock partial stacks from nearby containers |
| **Alt+Q** | Delete the item under your cursor (goes to trashcan first) |
| **Alt+B** | Open/close the Loot Filter blacklist GUI |
| **Alt+F** | Open/close the Favorites GUI |

### Sorting
Sorts items alphabetically, merging partial stacks first. Works on your backpack and on open containers (chests, crates, etc.). Skips special inventories like furnaces and traders.

### Push to Containers
Moves items from your inventory into nearby containers (20-block radius, configurable). Only pushes items that **already exist** in the target container — it won't dump random items into empty chests. Works with chests, barrels, crates, and baskets. Works in multiplayer.

### Restock from Containers
Tops up partial stacks in your inventory from nearby containers (including crates). If you have 12 sticks, it finds sticks in nearby chests/crates and fills your stack. Only affects items already in your inventory.

### Safe Item Deletion (Trashcan)
Hover over an item and press **Alt+Q** to delete it. The item goes to a **trashcan** first — visible in the toolbar. Deleting another item permanently removes the previous one. Click **Restore >>** or the trashcan slot to recover the last deleted item.

### Loot Filter (Blacklist)
Press **Alt+B** to open the blacklist GUI. Hold an item and click **Add Held Item** to prevent it from being auto-collected. Click any item in the blacklist grid to remove it. Supports keyword-based filtering. Blacklist is saved to config and persists across sessions.

### Favorites
Press **Alt+F** to open the favorites GUI. Add items you always want in your inventory with desired counts. Restock will prioritize filling favorites from nearby containers.

## Configuration

Config file: `VintagestoryData/ModConfig/inventorymanager.json`

### Core Settings
- **ContainerSearchRadius** — How far Push/Restock scans for containers (default: 20 blocks)
- **EnableTrashcan** — Enable/disable trashcan functionality (default: true)
- **EnableCrateSupport** — Include crate blocks in push/restock operations (default: true)

### GUI Visibility (Modular)
Each button on the Inventory Tools toolbar can be shown/hidden independently:
- **EnableOverlayGui** — Master toggle for the entire toolbar (default: true)
- **EnableSortButton** — Sort Inventory button (default: true)
- **EnableSortContainerButton** — Sort Container button (default: true)
- **EnableStockButton** — Stock/Push button (default: true)
- **EnableRestockButton** — Restock/Pull button (default: true)
- **EnableFiltersButton** — Filters button (default: true)
- **EnableFavoritesButton** — Favorites button (default: true)
- **EnableRestoreButton** — Restore Item button (default: true)

### Hotkey Enable/Disable (Independent from GUI)
Each hotkey can be disabled separately from its GUI button:
- **EnableSortHotkey** — Alt+S (default: true)
- **EnableSortContainerHotkey** — Alt+D (default: true)
- **EnableStockHotkey** — Alt+P (default: true)
- **EnableRestockHotkey** — Alt+R (default: true)
- **EnableDeleteHotkey** — Alt+Q (default: true)
- **EnableBlacklistHotkey** — Alt+B (default: true)
- **EnableFavoritesHotkey** — Alt+F (default: true)

### Debug Logging
- **EnableDebugLogging** — When true, detailed diagnostic logs are buffered during the session and written to `VintagestoryData/Logs/inventorymanager-debug.log` when the session ends (default: false)

### Saved Position
- **OverlayPosX / OverlayPosY** — Saved toolbar position (auto-managed, do not edit manually)

### Blacklists & Favorites
- **BlacklistedItemCodes** — Loot filter blacklist
- **BlacklistedKeywords** — Keyword-based loot filter
- **StockBlacklistedItemCodes** — Items excluded from push operations
- **RestockBlacklistedItemCodes** — Items excluded from restock operations
- **FavoriteItems** — Item code → desired count mapping

## Installation

1. Download or build the mod
2. Place `InventoryManager.zip` in `%APPDATA%\VintagestoryData\Mods\`
3. Launch Vintage Story

### Building from Source

```
set VINTAGE_STORY=D:\Vintagestory
build.bat
```

Requires .NET 8.0 SDK. The build script compiles, packages, and deploys automatically.
- Check game logs for any errors

### Sorting Not Working
- Make sure the inventory is open
- Some special inventories (furnaces, traders) are intentionally skipped
- Locked containers won't be sorted

### GUI Buttons Not Visible
- GUI buttons only appear when inventory is open
- Check if `EnableOverlayGui` is set to `false` in config
- Check if "Immersive Mouse Mode" is enabled (buttons disabled in this mode)

### Crates Not Working with Push/Restock
- Ensure `EnableCrateSupport` is `true` in config (default)
- Crates must contain at least one item for push to target them

### Debug Logging
Set `EnableDebugLogging` to `true` in config. Play a session, then check `VintagestoryData/Logs/inventorymanager-debug.log` after exiting. The log contains detailed info about hotkey triggers, container scanning, loot filter blocks, and errors.

## Version History

- **v1.3** — Added Alt+F favorites hotkey, modular GUI/hotkey config, debug logging, close button on toolbar, free-floating movable toolbar with saved position, z-order fix (toolbar behind other GUIs), crate support for push/restock
- **v1.2** (Feb 13, 2026) - Fixed sorting bug, added GUI button overlay, added trashcan restore functionality, fixed blacklist GUI
- **v1.1** - Added network synchronization, special inventory protection, improved container handling
- **v1.0** - Initial release with hotkeys

## License

Free to use and modify.

## Credits

Created by KalashYa

