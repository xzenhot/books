using System;
using System.IO;
using System.Linq;

using WriterWorker.Parser.PublishedParser.Contents;

namespace WriterWorker.Controller
{
    /// <summary>
    /// Layout of the writer workspace: every book keeps all of its stages in one project folder,
    /// <c>workspaces/projects/{book}</c>, and the stages are the folders inside it -
    /// <c>backlog</c>, <c>pipeline</c>, <c>published</c>, <c>printer</c> and <c>promotion</c>.
    /// <para>
    /// The older trees - <c>workspaces/pipeline/{book}</c>, <c>workspaces/backlog/{book}</c> and
    /// <c>workspaces/published/{book}/version{n}</c> - are still understood, so a workspace that has
    /// not been rearranged keeps working. The difference the callers have to absorb is that a book
    /// of the new layout is named after its project (<c>projects/behula</c>) while the folder they
    /// read is the stage folder of that project (<c>projects/behula/pipeline</c>).
    /// </para>
    /// </summary>
    public static class BookProjects
    {
        /// <summary>Folder that holds one folder per book.</summary>
        public const string Projects = "projects";

        /// <summary>Stage of a book that only exists as a plan.</summary>
        public const string Backlog = "backlog";

        /// <summary>Stage of a book that is being written.</summary>
        public const string Pipeline = "pipeline";

        /// <summary>Stage that holds the editions the publish step cut.</summary>
        public const string Published = "published";

        /// <summary>Stage that holds the print profile and the pages built for the printer.</summary>
        public const string Printer = "printer";

        /// <summary>Stage of the material that announces the book.</summary>
        public const string Promotion = "promotion";

        /// <summary>Folders checked below a selected folder to locate the projects root.</summary>
        public static readonly string[] RootCandidates =
        [
            Projects,
            Path.Combine("workspaces", Projects),
            Path.Combine("writer", "workspaces", Projects),
        ];

        /// <summary>Every stage a project folder keeps, in the order the workspace lists them.</summary>
        public static readonly string[] StageNames = [Backlog, Pipeline, Published, Printer, Promotion];

        /// <summary>
        /// True when the name is one a project folder uses for a stage. Such a folder never holds a
        /// book of its own: the book is the project folder above it.
        /// </summary>
        public static bool IsStageName(string? name) =>
            name is { Length: > 0 } && StageNames.Any(stage => Same(stage, name));

        /// <summary>True when the folder is itself the stage folder <paramref name="stage"/> of a project.</summary>
        public static bool IsStageFolder(string? folder, string stage) => Same(NameOf(folder), stage);

        /// <summary>
        /// Name of the stage folder of its project that holds the folder - the folder itself when it is
        /// a stage folder, the stage folder above it when it is inside one. Null when the folder is the
        /// project itself or belongs to an older workspace tree.
        /// </summary>
        public static string? StageNameOf(string? folder)
        {
            var full = ToExistingDirectory(folder);
            if (full is null || ProjectFolderOf(full) is not { } project)
            {
                return null;
            }

            for (var directory = new DirectoryInfo(full); directory is not null; directory = directory.Parent)
            {
                if (string.Equals(directory.FullName, project, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                if (directory.Parent is { } parent
                    && string.Equals(parent.FullName, project, StringComparison.OrdinalIgnoreCase)
                    && IsStageName(directory.Name))
                {
                    return directory.Name;
                }
            }

            return null;
        }

        /// <summary>
        /// The project folder a folder belongs to: the nearest folder above it - itself included -
        /// that keeps a stage folder. Null when the folder belongs to an older workspace tree.
        /// </summary>
        public static string? ProjectFolderOf(string? folder)
        {
            var full = ToExistingDirectory(folder);
            if (full is null)
            {
                return null;
            }

            for (var directory = new DirectoryInfo(full); directory is not null; directory = directory.Parent)
            {
                // A stage folder is never the project, even when a book is named after another stage.
                if (IsStageName(directory.Name))
                {
                    continue;
                }

                if (HasStageFolder(directory.FullName))
                {
                    return directory.FullName;
                }
            }

            return null;
        }

        /// <summary>True when the folder is itself a project folder: one that keeps a stage folder.</summary>
        public static bool IsProjectFolder(string? folder)
        {
            var full = ToExistingDirectory(folder);
            return full is not null && HasStageFolder(full);
        }

        /// <summary>
        /// The folder of stage <paramref name="stage"/> the folder belongs to: the folder itself when
        /// it already is that stage folder, or the stage folder of its project. Null when the project
        /// has none.
        /// </summary>
        public static string? StageFolderOf(string? folder, string stage)
        {
            var full = ToExistingDirectory(folder);
            if (full is null)
            {
                return null;
            }

            if (IsStageFolder(full, stage))
            {
                return full;
            }

            var nested = Path.Combine(full, stage);
            return Directory.Exists(nested) ? nested : null;
        }

        /// <summary>The backlog stage folder of the project the folder belongs to, or null when it has none.</summary>
        public static string? BacklogFolderOf(string? folder) => StageFolderOf(ProjectFolderOf(folder), Backlog);

        /// <summary>The pipeline stage folder of the project the folder belongs to, or null when it has none.</summary>
        public static string? PipelineFolderOf(string? folder) => StageFolderOf(ProjectFolderOf(folder), Pipeline);

        /// <summary>The published stage folder of the project the folder belongs to, or null when it has none.</summary>
        public static string? PublishedFolderOf(string? folder) => StageFolderOf(ProjectFolderOf(folder), Published);

        /// <summary>The printer workspace of the project the folder belongs to, or null when it has none.</summary>
        public static string? PrinterFolderOf(string? folder) => StageFolderOf(ProjectFolderOf(folder), Printer);

        /// <summary>The projects root that holds the folder, for example <c>...\writer\workspaces\projects</c>.</summary>
        public static string? ProjectsRootOf(string? folder)
        {
            var project = ProjectFolderOf(folder);
            return project is null ? null : Directory.GetParent(project)?.FullName;
        }

        /// <summary>
        /// Name of the book a folder belongs to: the name of its project folder, the name of the book
        /// folder of an older tree, or the name of the book folder a version folder belongs to.
        /// </summary>
        public static string BookNameOf(string? folder)
        {
            var full = ToExistingDirectory(folder);
            if (full is null)
            {
                return NameOf(folder) ?? string.Empty;
            }

            if (ProjectFolderOf(full) is { } project)
            {
                return NameOf(project) ?? string.Empty;
            }

            // A published version folder stands for the book folder that holds it.
            if (PublishedVersion.IsVersionFolder(full) && Directory.GetParent(full) is { } book)
            {
                return NameOf(book.FullName) ?? NameOf(full) ?? string.Empty;
            }

            return NameOf(full) ?? string.Empty;
        }

        /// <summary>Number of the newest published edition of the project the folder belongs to; 0 when it has none.</summary>
        public static int LatestPublishedVersionOf(string? folder)
        {
            var published = PublishedFolderOf(folder);
            if (published is null)
            {
                return 0;
            }

            try
            {
                return Directory.GetDirectories(published)
                    .Select(directory => PublishedVersion.ParseNumber(Path.GetFileName(directory)))
                    .DefaultIfEmpty(0)
                    .Max();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }

        /// <summary>True when the folder keeps a stage folder of a project.</summary>
        private static bool HasStageFolder(string folder) => StageNames.Any(stage => Directory.Exists(Path.Combine(folder, stage)));

        private static string? NameOf(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return null;
            }

            try
            {
                var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var name = Path.GetFileName(full);
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
                return null;
            }
        }

        private static bool Same(string? left, string right) =>
            left is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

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
