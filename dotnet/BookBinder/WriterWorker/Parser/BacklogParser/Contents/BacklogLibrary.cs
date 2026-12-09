using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using WriterWorker.Parser.PipelineParser.Contents;

namespace WriterWorker.Parser.BacklogParser.Contents
{
    /// <summary>
    /// Finds the backlog book folders below a backlog root (for example
    /// <c>...\writer\workspaces\backlog</c>). A backlog book only exists as a plan: it holds
    /// <c>book.json</c>, <c>progress.json</c> and the seed documents, but no chapter text yet, so
    /// the list page can show what is queued for writing before any of it is drafted.
    /// </summary>
    internal static class BacklogLibrary
    {
        /// <summary>Folders checked below a selected folder to locate the backlog root.</summary>
        private static readonly string[] RootCandidates =
        [
            "backlog",
            Path.Combine("workspaces", "backlog"),
            Path.Combine("writer", "workspaces", "backlog"),
        ];

        /// <summary>
        /// Turns any selected folder into the folder that holds backlog books: the folder itself,
        /// the parent of a selected book, a sibling <c>backlog</c> folder of a pipeline/published
        /// folder, or a known backlog folder below it.
        /// </summary>
        public static string? ResolveRoot(string? folder)
        {
            var full = ToExistingDirectory(folder);
            if (full is null)
            {
                return null;
            }

            // A single backlog book was selected: list its siblings.
            if (IsBacklogBook(full))
            {
                return Directory.GetParent(full)?.FullName ?? full;
            }

            // A pipeline book was selected: the backlog is a sibling of its pipeline root.
            if (BookLibrary.IsPipelineBook(full))
            {
                full = Directory.GetParent(full)?.FullName ?? full;
            }

            if (ContainsBooks(full))
            {
                return full;
            }

            // The backlog sits next to the other workspace trees, so selecting
            // ...\workspaces\pipeline (or one of its books) still finds ...\workspaces\backlog.
            var parent = Directory.GetParent(full)?.FullName;
            if (parent is not null)
            {
                var sibling = Path.Combine(parent, "backlog");
                if (Directory.Exists(sibling) && ContainsBooks(sibling))
                {
                    return sibling;
                }
            }

            foreach (var candidate in RootCandidates)
            {
                var path = Path.Combine(full, candidate);
                if (Directory.Exists(path) && ContainsBooks(path))
                {
                    return path;
                }
            }

            return full;
        }

        /// <summary>Locates the backlog folder without user input, walking up from the app and working directory.</summary>
        public static string? FindDefaultRoot()
        {
            var fromEnvironment = ResolveRoot(Environment.GetEnvironmentVariable("BOOKBINDER_BACKLOG"));
            if (fromEnvironment is not null && ContainsBooks(fromEnvironment))
            {
                return fromEnvironment;
            }

            foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            {
                for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                {
                    foreach (var candidate in RootCandidates)
                    {
                        var path = Path.Combine(directory.FullName, candidate);
                        if (Directory.Exists(path) && ContainsBooks(path))
                        {
                            return path;
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>A backlog book is a book folder whose parent chain contains a folder named <c>backlog</c>.</summary>
        public static bool IsBacklogBook(string folder) =>
            BookLibrary.IsBookFolder(folder) && IsBelowBacklog(folder);

        public static bool ContainsBooks(string folder) =>
            Directory.Exists(folder) && EnumerateBookFolders(folder).Any();

        /// <summary>
        /// Reads every backlog book of the root folder. The plan and the chapter counts are read by
        /// <see cref="BookLibrary"/>, so a backlog row and a pipeline row are built the same way and
        /// only differ in the tree they came from.
        /// </summary>
        public static IReadOnlyList<BookEntry> Scan(string? rootFolder) => BookLibrary.Scan(rootFolder);

        private static IEnumerable<string> EnumerateBookFolders(string folder)
        {
            IEnumerable<string> directories;
            try
            {
                directories = Directory.GetDirectories(folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return [];
            }

            return directories
                .Where(IsVisibleDirectory)
                .Where(IsBacklogBook)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsVisibleDirectory(string directory)
        {
            try
            {
                return (File.GetAttributes(directory) & FileAttributes.Hidden) == 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool IsBelowBacklog(string folder)
        {
            string full;
            try
            {
                full = Path.GetFullPath(folder);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                return false;
            }

            for (var parent = Directory.GetParent(full); parent is not null; parent = parent.Parent)
            {
                if (string.Equals(parent.Name, "backlog", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? ToExistingDirectory(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return null;
            }

            try
            {
                var full = Path.GetFullPath(folder);
                if (File.Exists(full))
                {
                    full = Path.GetDirectoryName(full) ?? full;
                }

                return Directory.Exists(full) ? full : null;
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
                return null;
            }
        }
    }
}
