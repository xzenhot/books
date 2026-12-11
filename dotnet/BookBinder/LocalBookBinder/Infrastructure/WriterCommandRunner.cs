using System.IO;

namespace LocalBookBinder.Infrastructure;

/// <summary>
/// Locates the writer command line (<c>writer\book.ps1</c>) for a book folder, so the application
/// never reimplements a workflow step and the repository does not have to be configured anywhere.
/// </summary>
internal static class WriterCommandRunner
{
    /// <summary>
    /// The folder holding <c>book.ps1</c>: the start folder itself, one of its parents, or the
    /// <c>writer</c> folder below one of them. Null when the folder is outside the repository.
    /// </summary>
    public static string? FindRoot(string? startFolder)
    {
        var folder = Directory.Exists(startFolder)
            ? Path.GetFullPath(startFolder!)
            : Path.GetDirectoryName(startFolder ?? string.Empty);

        while (!string.IsNullOrWhiteSpace(folder))
        {
            if (File.Exists(Path.Combine(folder, "book.ps1")))
            {
                return folder;
            }

            var nested = Path.Combine(folder, "writer");
            if (File.Exists(Path.Combine(nested, "book.ps1")))
            {
                return nested;
            }

            folder = Path.GetDirectoryName(folder);
        }

        return null;
    }
}