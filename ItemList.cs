using System.Text.Json;

namespace FileLocker;

/// <summary>The "My locked items" list, kept in %APPDATA%\FileLocker\items.json.</summary>
public sealed class ItemList
{
    public sealed record Item(string Path, Guid ItemId, bool IsFolder, DateTime LockedAt);

    static readonly string FilePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileLocker", "items.json");

    readonly List<Item> _items = new();

    public IReadOnlyList<Item> Items => _items;

    public static ItemList Load()
    {
        var list = new ItemList();
        try
        {
            if (File.Exists(FilePath))
                list._items.AddRange(JsonSerializer.Deserialize<List<Item>>(File.ReadAllText(FilePath)) ?? new());
        }
        catch { /* a damaged list is rebuilt as items are locked again */ }
        return list;
    }

    public void Add(string path, Guid id, bool isFolder)
    {
        Remove(path);
        _items.Add(new Item(System.IO.Path.GetFullPath(path), id, isFolder, DateTime.Now));
        Save();
    }

    public void Remove(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        if (_items.RemoveAll(i => string.Equals(i.Path, full, StringComparison.OrdinalIgnoreCase)) > 0) Save();
    }

    void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
    }
}
