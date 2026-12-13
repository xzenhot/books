using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using WriterWorker.Models;

namespace WriterWorker.Controller
{
    /// <summary>
    /// Reads a segment folder again and copies what the workspace holds now into the
    /// <see cref="Segment"/> a page already shows, so a refresh button does not have to know the
    /// folder layout. The segment keeps its identity, which means the chapter list and the segment
    /// page that hold it see the refreshed texts, snapshots and metadata together.
    /// </summary>
    public static class SegmentReloader
    {
        /// <summary>
        /// Refreshes <paramref name="segment"/> from its folder. Returns false when the segment has
        /// no folder or the folder is gone, leaving the segment untouched; a folder that is there but
        /// cannot be read throws, so the page can show why.
        /// </summary>
        public static bool Reload(Segment segment)
        {
            ArgumentNullException.ThrowIfNull(segment);

            if (segment.FolderPath is not { Length: > 0 } folder || !Directory.Exists(folder))
            {
                return false;
            }

            if (ReadBook(folder) is not { } book || Find(book, folder) is not { } refreshed)
            {
                return false;
            }

            Copy(refreshed, segment);
            return true;
        }

        /// <summary>
        /// Refreshes several segments of the same book at once, reading the book only once. Returns
        /// how many segments were found again; the others are left untouched.
        /// </summary>
        public static int Reload(IEnumerable<Segment> segments)
        {
            ArgumentNullException.ThrowIfNull(segments);

            var targets = segments
                .Where(segment => segment.FolderPath is { Length: > 0 } folder && Directory.Exists(folder))
                .ToList();

            if (targets.Count == 0 || ReadBook(targets[0].FolderPath!) is not { } book)
            {
                return 0;
            }

            var refreshed = 0;
            foreach (var target in targets)
            {
                if (Find(book, target.FolderPath!) is { } source)
                {
                    Copy(source, target);
                    refreshed++;
                }
            }

            return refreshed;
        }

        /// <summary>
        /// The book a folder inside it belongs to, as the parser of that book reads it now. Walking
        /// up from the segment folder finds the book in every tree the application understands: the
        /// pipeline stage of a project, a published version folder, or a book folder of an older
        /// workspace.
        /// </summary>
        private static Book? ReadBook(string folder)
        {
            var parsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var directory = new DirectoryInfo(folder); directory is not null; directory = directory.Parent)
            {
                foreach (var parser in BookParsers.All)
                {
                    if (!parser.CanParse(directory.FullName)
                        || parser.Resolve(directory.FullName) is not { Length: > 0 } resolved
                        || !parsed.Add(resolved))
                    {
                        continue;
                    }

                    var book = parser.Parse(resolved);
                    if (Find(book, folder) is not null)
                    {
                        return book;
                    }
                }
            }

            return null;
        }

        private static Segment? Find(Book book, string folder) =>
            book.Chapters
                .SelectMany(chapter => chapter.Segments)
                .FirstOrDefault(segment => SameFolder(segment.FolderPath, folder));

        private static bool SameFolder(string? left, string right) =>
            left is { Length: > 0 }
            && string.Equals(Trim(left), Trim(right), StringComparison.OrdinalIgnoreCase);

        private static string Trim(string folder) =>
            Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        /// <summary>Copies everything a refresh can change; the folder and the position stay as they are.</summary>
        private static void Copy(Segment source, Segment target)
        {
            target.Name = source.Name;
            target.Title = source.Title;
            target.Body = source.Body;
            target.WordCount = source.WordCount;
            target.WordTarget = source.WordTarget;
            target.State = source.State;
            target.Summary = source.Summary;
            target.CreatedBy = source.CreatedBy;
            target.CreatedOn = source.CreatedOn;
            target.TextSource = source.TextSource;
            target.LatestText = source.LatestText;
            target.WriterText = source.WriterText;
            target.EditorText = source.EditorText;
            target.TranslatedText = source.TranslatedText;
            target.Stage = source.Stage;
            target.Version = source.Version;
            target.ImageUrl = source.ImageUrl;

            target.EditorVersions.Clear();
            target.EditorVersions.AddRange(source.EditorVersions);
            target.Versions.Clear();
            target.Versions.AddRange(source.Versions);
            target.FurtherReferences.Clear();
            target.FurtherReferences.AddRange(source.FurtherReferences);
        }
    }
}
