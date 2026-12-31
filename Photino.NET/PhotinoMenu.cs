using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Photino.NET;

/// <summary>
/// Defines an application menu. Install it from the main window's WindowCreated handler on macOS.
/// Use the UI thread for changes to an installed menu.
/// </summary>
public sealed class PhotinoMenu
{
    private static readonly MenuAction _dispatch = Dispatch;
    private static PhotinoMenu _installed;
    private JsonArray _items;

    /// <summary>
    /// Each menu has an id, title and items array. Commands omit items. A separator is {"separator":true}.
    /// </summary>
    public PhotinoMenu(string json)
    {
        _items = JsonNode.Parse(json) as JsonArray ?? throw new JsonException("Expected an array of menus.");
        Validate(_items, [], true);
    }

    /// <summary>Raised on the UI thread with the selected command ID.</summary>
    public event Action<string> Command;

    /// <summary>Returns the current menu definition, including runtime changes.</summary>
    public string ToJson() => _items.ToJsonString();

    /// <summary>Replaces the application's custom menus while preserving the standard macOS menu.</summary>
    public void Install()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Native application menus require macOS.");
        Apply(_items);
        _installed = this;
    }

    /// <summary>Removes this menu's entries and releases its command handlers from the application.</summary>
    public void Uninstall()
    {
        if (_installed != this) return;
        Apply([]);
        _installed = null;
    }

    /// <summary>Appends an item to a submenu. Pass null as the parent ID to add a top-level menu.</summary>
    public void Add(string parentId, string itemJson)
    {
        var updated = _items.DeepClone().AsArray();
        var target = parentId == null ? updated : Find(updated, parentId)["items"] as JsonArray;
        if (target == null) throw new InvalidOperationException("A command cannot contain other items.");
        target.Add(JsonNode.Parse(itemJson));
        Commit(updated);
    }

    /// <summary>Removes an item and its descendants.</summary>
    public void Remove(string id)
    {
        var updated = _items.DeepClone().AsArray();
        var item = Find(updated, id);
        item.Parent.AsArray().Remove(item);
        Commit(updated);
    }

    /// <summary>Enables or disables a menu item.</summary>
    public void SetEnabled(string id, bool enabled)
    {
        var updated = _items.DeepClone().AsArray();
        Find(updated, id)["enabled"] = enabled;
        Commit(updated);
    }

    private void Commit(JsonArray updated)
    {
        Validate(updated, [], true);
        if (_installed == this) Apply(updated);
        _items = updated;
    }

    private static void Validate(JsonArray items, HashSet<string> ids, bool root)
    {
        foreach (var node in items)
        {
            if (node is not JsonObject item) throw new JsonException("Expected a menu item object.");
            if (item["separator"]?.GetValue<bool>() == true)
            {
                if (root || item.Count != 1) throw new JsonException("Separators must stand alone inside a menu.");
                continue;
            }

            var id = item["id"]?.GetValue<string>();
            var title = item["title"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(id) || id.Contains('\0') || !ids.Add(id)) throw new JsonException("Menu IDs must be nonempty and unique.");
            if (string.IsNullOrWhiteSpace(title)) throw new JsonException("Menu items require a title.");
            if (item.ContainsKey("enabled") && item["enabled"]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                throw new JsonException("Enabled must be a Boolean.");

            if (item["items"] is JsonArray children)
                Validate(children, ids, false);
            else if (root || item.ContainsKey("items"))
                throw new JsonException("Expected a menu with an items array.");
        }
    }

    private static JsonObject Find(JsonArray items, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var pending = new Stack<JsonArray>();
        pending.Push(items);
        while (pending.TryPop(out var group))
            foreach (var item in group)
            {
                if (item["id"]?.GetValue<string>() == id) return item.AsObject();
                if (item["items"] is JsonArray children) pending.Push(children);
            }
        throw new KeyNotFoundException($"Unknown menu ID '{id}'.");
    }

    private static void Apply(JsonArray items)
    {
        if (Photino_SetMenu_mac(items.ToJsonString(), _dispatch) == 0)
            throw new InvalidOperationException("Install a valid menu on the macOS main thread after window creation.");
    }

    private static void Dispatch(string id)
    {
        try
        {
            _installed?.Command?.Invoke(id);
        }
        catch (Exception ex)
        {
            // Managed exceptions cannot unwind through AppKit's target-action callback.
            Console.Error.WriteLine(ex);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void MenuAction([MarshalAs(UnmanagedType.LPUTF8Str)] string id);

    [DllImport("Photino.Native", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Photino_SetMenu_mac([MarshalAs(UnmanagedType.LPUTF8Str)] string json, MenuAction callback);
}
