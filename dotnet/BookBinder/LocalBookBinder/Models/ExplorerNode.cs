using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace LocalBookBinder.Models;

public sealed class ExplorerNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _childrenLoaded;

    public ExplorerNode(string fullPath, bool isDirectory)
    {
        FullPath = fullPath;
        IsDirectory = isDirectory;
        Name = isDirectory ? new DirectoryInfo(fullPath).Name : Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(Name))
            Name = fullPath;
    }

    public string Name { get; }

    public override string ToString() => Name;
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public ObservableCollection<ExplorerNode> Children { get; } = new();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Glyph));
        }
    }

    public string Glyph => IsDirectory
        ? (IsExpanded ? "\uE838" : "\uE8B7")
        : FileGlyphs.For(FullPath);

    public void EnsureChildren()
    {
        if (!IsDirectory) return;

        // A folder that was empty when it was first read stays childless forever otherwise: the tree
        // draws no expander for it, so nothing would ever ask for its children again.
        if (_childrenLoaded && Children.Count > 0) return;
        _childrenLoaded = true;

        try
        {
            var entries = new DirectoryInfo(FullPath)
                .EnumerateFileSystemInfos()
                .Where(e => (e.Attributes & FileAttributes.Hidden) == 0)
                .OrderByDescending(e => e is DirectoryInfo)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var entry in entries)
                Children.Add(new ExplorerNode(entry.FullName, entry is DirectoryInfo));
        }
        catch (UnauthorizedAccessException)
        {
            // Folders such as System Volume Information cannot be enumerated.
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// Reads this folder and every folder below it, so the whole tree is listed at once and every
    /// folder shows its expander - the tree draws one only for a node that already holds items.
    /// <paramref name="budget"/> is a runaway guard for a folder such as a whole drive, not a limit
    /// the workspace is expected to reach. Returns the number of nodes listed.
    /// </summary>
    public int LoadTree(int budget)
    {
        if (!IsDirectory || budget <= 0)
            return 0;

        EnsureChildren();

        var listed = 1;
        foreach (var child in Children)
        {
            if (listed >= budget)
                break;

            listed += child.IsDirectory ? child.LoadTree(budget - listed) : 1;
        }

        return listed;
    }

    /// <summary>
    /// Reads again the folder that holds <paramref name="path"/> - the deepest listed folder on the
    /// way to it - so a change costs one folder instead of the whole tree. False when the path is
    /// outside this tree, so the caller can read everything instead.
    /// </summary>
    public bool RefreshPath(string path)
    {
        if (!IsDirectory || !Holds(path))
            return false;

        foreach (var child in Children)
        {
            if (child.IsDirectory && child.Holds(path) && child.RefreshPath(path))
                return true;
        }

        Refresh();
        return true;
    }

    /// <summary>True when <paramref name="path"/> lies below this folder.</summary>
    private bool Holds(string path) =>
        path.Length > FullPath.Length
        && path.StartsWith(FullPath, StringComparison.OrdinalIgnoreCase)
        && (path[FullPath.Length] == Path.DirectorySeparatorChar
            || path[FullPath.Length] == Path.AltDirectorySeparatorChar);

    public void Refresh()
    {
        if (!IsDirectory) return;

        // Which folders are open is collected before the children are rebuilt: the new nodes start
        // collapsed, so a later pass would only ever see the first level and drop everything below it.
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpanded(this, expanded);

        Reload(expanded);
    }

    private static void CollectExpanded(ExplorerNode node, HashSet<string> expanded)
    {
        foreach (var child in node.Children)
        {
            if (!child.IsDirectory)
                continue;

            if (child.IsExpanded)
                expanded.Add(child.FullPath);

            CollectExpanded(child, expanded);
        }
    }

    /// <summary>
    /// Reads the folder and every folder below it again and reopens the folders in
    /// <paramref name="expanded"/>. Everything the reader could see before the refresh is listed
    /// again - the whole tree, not only the part that happens to be open - so a refresh never hides a
    /// folder or a file that was visible, and a collapsed folder still shows its expander.
    /// </summary>
    private void Reload(HashSet<string> expanded)
    {
        Children.Clear();
        _childrenLoaded = false;
        EnsureChildren();

        foreach (var child in Children)
        {
            if (!child.IsDirectory)
                continue;

            if (expanded.Contains(child.FullPath))
                child.IsExpanded = true;

            child.Reload(expanded);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal static class FileGlyphs
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "\uEA90",
        [".cs"] = "\uE943",
        [".xaml"] = "\uE943",
        [".json"] = "\uE9D5",
        [".xml"] = "\uE9D5",
        [".props"] = "\uE9D5",
        [".targets"] = "\uE9D5",
        [".csproj"] = "\uE9D5",
        [".sln"] = "\uE9D5",
        [".md"] = "\uE8A5",
        [".txt"] = "\uE8A5",
        [".png"] = "\uEB9F",
        [".jpg"] = "\uEB9F",
        [".jpeg"] = "\uEB9F",
        [".gif"] = "\uEB9F",
    };

    public static string For(string path)
        => Map.TryGetValue(Path.GetExtension(path), out var glyph) ? glyph : "\uE7C3";
}
