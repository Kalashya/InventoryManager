using System.Text;
using Vintagestory.API.Common;

namespace InventoryManager;

/// <summary>
/// Shared utility extensions used across the mod.
/// </summary>
public static class ModUtils
{
    /// <summary>
    /// Find a collectible (block or item) by its string code.
    /// </summary>
    public static CollectibleObject? FindCollectible(this IWorldAccessor world, string code)
    {
        foreach (var block in world.Blocks)
        {
            if (block?.Code?.ToString() == code) return block;
        }
        foreach (var item in world.Items)
        {
            if (item?.Code?.ToString() == code) return item;
        }
        return null;
    }
}

public class InventoryManagerConfig
{
    // Blacklist for Auto-looting / Auto-Collection
    public List<string> BlacklistedItemCodes { get; set; } = new();
    public List<string> BlacklistedKeywords { get; set; } = new();
    
    // Blacklist for Stocking (push into containers)
    public List<string> StockBlacklistedItemCodes { get; set; } = new();
    
    // Blacklist for Restocking (pull from containers)
    public List<string> RestockBlacklistedItemCodes { get; set; } = new();
    
    // Favorite items: item code → desired total count in player inventory
    public Dictionary<string, int> FavoriteItems { get; set; } = new();
    
    public int ContainerSearchRadius { get; set; } = 20;
    public bool EnableTrashcan { get; set; } = true;
    public bool EnableOverlayGui { get; set; } = true;
    public bool EnableCrateSupport { get; set; } = true;
    public bool EnableDebugLogging { get; set; } = false;
    
    /// <summary>
    /// Server-side kill switch. When true, the server tells all connecting clients
    /// to disable all mod features (loot filter, sorting, GUI, hotkeys, etc.).
    /// Clients with the mod installed will load it but it will do nothing.
    /// </summary>
    public bool DisableForClients { get; set; } = false;
    
    // ── GUI Buttons (show/hide individually) ──
    public ButtonConfig Buttons { get; set; } = new();
    
    // ── Hotkeys (enable/disable independently from GUI buttons) ──
    public HotkeyConfig Hotkeys { get; set; } = new();
    
    // ── Saved GUI Position (auto-managed) ──
    public double OverlayPosX { get; set; } = -1;
    public double OverlayPosY { get; set; } = -1;

    public void AddBlacklistedItem(string itemCode, string listType = "loot")
    {
        var list = GetBlacklistByType(listType);
        if (!list.Contains(itemCode))
            list.Add(itemCode);
    }

    public void RemoveBlacklistedItem(string itemCode, string listType = "loot")
    {
        var list = GetBlacklistByType(listType);
        list.Remove(itemCode);
    }
    
    public List<string> GetBlacklistByType(string listType)
    {
        return listType switch
        {
            "stock" => StockBlacklistedItemCodes,
            "restock" => RestockBlacklistedItemCodes,
            _ => BlacklistedItemCodes
        };
    }

}

/// <summary>
/// Config section for GUI button visibility on the Inventory Tools toolbar.
/// </summary>
public class ButtonConfig
{
    public bool EnableSortButton { get; set; } = true;
    public bool EnableSortContainerButton { get; set; } = true;
    public bool EnableStockButton { get; set; } = true;
    public bool EnableRestockButton { get; set; } = true;
    public bool EnableFiltersButton { get; set; } = true;
    public bool EnableFavoritesButton { get; set; } = true;
    public bool EnableRestoreButton { get; set; } = true;
}

/// <summary>
/// Config section for hotkey enable/disable (independent from GUI buttons).
/// </summary>
public class HotkeyConfig
{
    public bool EnableSortHotkey { get; set; } = true;
    public bool EnableSortContainerHotkey { get; set; } = true;
    public bool EnableStockHotkey { get; set; } = true;
    public bool EnableRestockHotkey { get; set; } = true;
    public bool EnableDeleteHotkey { get; set; } = true;
    public bool EnableBlacklistHotkey { get; set; } = true;
    public bool EnableFavoritesHotkey { get; set; } = true;
}

/// <summary>
/// Buffered debug logger that collects entries during a game session
/// and flushes them to a separate log file when the session ends.
/// Only active when EnableDebugLogging is true in config.
/// </summary>
public class ModDebugLog
{
    private readonly List<string> buffer = new();
    private readonly object lockObj = new();
    private bool enabled;
    private string? logFilePath;
    
    public bool IsEnabled => enabled;
    
    public void Initialize(ICoreAPI api, bool debugEnabled)
    {
        enabled = debugEnabled;
        if (!enabled) return;
        
        string logsDir = Path.Combine(api.DataBasePath, "Logs");
        Directory.CreateDirectory(logsDir);
        logFilePath = Path.Combine(logsDir, "inventorymanager-debug.log");
        
        Log("=== InventoryManager Debug Session Started ===");
        Log($"Game version: {api.Side}");
        Log($"Config: ContainerSearchRadius={api.ModLoader.GetModSystem<InventoryManagerMod>()?.Config.ContainerSearchRadius}");
    }
    
    public void Log(string message)
    {
        if (!enabled) return;
        lock (lockObj)
        {
            buffer.Add($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}");
        }
    }
    
    public void Log(string category, string message)
    {
        if (!enabled) return;
        Log($"[{category}] {message}");
    }
    
    public void LogWarning(string category, string message)
    {
        if (!enabled) return;
        Log($"[{category}] WARNING: {message}");
    }
    
    public void LogError(string category, string message, Exception? ex = null)
    {
        if (!enabled) return;
        string msg = $"[{category}] ERROR: {message}";
        if (ex != null) msg += $"\n  Exception: {ex.GetType().Name}: {ex.Message}\n  Stack: {ex.StackTrace}";
        Log(msg);
    }
    
    /// <summary>
    /// Flush all buffered log entries to the log file. Called on session end / mod dispose.
    /// </summary>
    public void Flush()
    {
        if (!enabled || logFilePath == null) return;
        
        lock (lockObj)
        {
            if (buffer.Count == 0) return;
            
            try
            {
                var sb = new StringBuilder();
                foreach (var line in buffer)
                    sb.AppendLine(line);
                sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] === Session Ended — {buffer.Count} entries ===");
                sb.AppendLine();
                
                File.AppendText(logFilePath).Use(writer => writer.Write(sb.ToString()));
            }
            catch
            {
                // Silently fail — we're shutting down
            }
            finally
            {
                buffer.Clear();
            }
        }
    }
}

/// <summary>
/// Extension to use StreamWriter with a disposable pattern inline.
/// </summary>
internal static class StreamWriterExtensions
{
    public static void Use(this StreamWriter writer, Action<StreamWriter> action)
    {
        using (writer) { action(writer); }
    }
}
