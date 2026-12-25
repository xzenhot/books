using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using WriterWorker.Controller;
using WriterWorker.Parser.PipelineParser.Contents;

namespace WriterWorker.Parser.BacklogParser.Contents
{
    /// <summary>
    /// Finds the backlog book folders below a backlog root (for example
    /// <c>...\workspaces\projects\{book}\backlog</c>, or the older <c>...\workspaces\backlog</c> tree whose books keep a
    /// <c>backlog</c> stage). A backlog book only exists as a plan: it holds <c>book.json</c>,
    /// <c>progress.json</c> and the seed documents, but no chapter text yet, so the list page can
    /// show what is queued for writing before any of it is drafted.
    /// </summary>
    internal static class BacklogLibrary
    {
        /// <summary>Folders checked below a selected folder to locate the backlog root.</summary>
        private static readonly string[] RootCandidates =
        [
            "backlog",
            Path.Combine("workspaces", "backlog"),
            Path.Combine("writer", "workspaces", "backlog"),
            .. BookProjects.RootCandidates,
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

            // A folder of a project - its stage folder, the project itself, or anything inside them -
            // stands for the books of the projects root.
            if (BookProjects.ProjectFolderOf(full) is { } project)
            {
                return Directory.GetParent(project)?.FullName ?? project;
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

        /// <summary>
        /// A backlog book is a backlog stage folder (<c>...\projects\nouka\backlog</c>), a book folder
        /// whose parent chain contains a folder named <c>backlog</c> (<c>...\workspaces\backlog\nouka</c>),
        /// or a project folder that keeps a backlog and has not been moved into the pipeline yet.
        /// </summary>
        public static bool IsBacklogBook(string folder)
        {
            var full = ToExistingDirectory(folder);
            if (full is null)
            {
                return false;
            }

            if (BookProjects.IsStageFolder(full, BookProjects.Backlog))
            {
                return BookLibrary.IsBookFolder(full);
            }

            if (IsBelowBacklog(full))
            {
                return BookLibrary.IsBookFolder(full);
            }

            // A project folder is a backlog book only while the writing has not started; once it has
            // a pipeline stage the book belongs to the pipeline tab instead.
            return BookProjects.BacklogFolderOf(full) is { } stage
                && BookLibrary.IsBookFolder(stage)
                && BookProjects.PipelineFolderOf(full) is null;
        }

        /// <summary>
        /// The backlog folder of the book: the folder itself, or the <c>backlog</c> stage folder of the
        /// project folder it belongs to.
        /// </summary>
        public static string? BookFolderOf(string? folder)
        {
            var full = ToExistingDirectory(folder);
            if (full is null)
            {
                return null;
            }

            return BookProjects.IsStageFolder(full, BookProjects.Backlog)
                ? full
                : BookProjects.BacklogFolderOf(full) ?? full;
        }

        public static bool ContainsBooks(string folder) =>
            Directory.Exists(folder) && EnumerateBookFolders(folder).Any();

        /// <summary>
        /// Reads every backlog book of the root folder. The plan and the chapter counts are read by
        /// <see cref="BookLibrary"/>, so a backlog row and a pipeline row are built the same way and
        /// only differ in the tree they came from.
        /// </summary>
        public static IReadOnlyList<BookEntry> Scan(string? rootFolder)
        {
            var root = ToExistingDirectory(rootFolder);
            if (root is null)
            {
                return [];
            }

            return EnumerateBookFolders(root).Select(BookLibrary.Read).ToList();
        }

        /// <summary>
        /// The backlog book folders of a root: the books of a backlog folder, or the <c>backlog</c>
        /// stage folder of every project that is still waiting to be written.
        /// </summary>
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

            var books = new List<string>();
            foreach (var directory in directories.Where(IsVisibleDirectory))
            {
                if (BookLibrary.IsBookFolder(directory) && IsBacklogBook(directory))
                {
                    books.Add(directory);
                }
                else if (IsBacklogBook(directory) && BookProjects.BacklogFolderOf(directory) is { } stage)
                {
                    books.Add(stage);
                }
            }

            return books.OrderBy(BookProjects.BookNameOf, StringComparer.OrdinalIgnoreCase);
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
