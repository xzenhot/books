using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using WriterWorker.Models;
using WriterWorker.Parser.BacklogParser;
using WriterWorker.Parser.BacklogParser.Contents;
using WriterWorker.Parser.PipelineParser.Contents;
using WriterWorker.Parser.PublishedParser;
using WriterWorker.Parser.PublishedParser.Contents;

namespace WriterWorker.Controller
{
    /// <summary>
    /// Entry point the application uses to turn a folder into a <see cref="Book"/>: it picks the
    /// parser for the folder and hands back the model, so no page, list or window ever opens a
    /// workspace file. Parsers are tried in the order published, backlog, pipeline, because a
    /// published version folder can also look like a plain folder of files.
    /// </summary>
    public static class BookParsers
    {
        /// <summary>Every parser the application knows, in the order they are tried.</summary>
        public static IReadOnlyList<IBookParser> All { get; } =
        [
            PublishedBookParser.Instance,
            BacklogBookParser.Instance,
            ConfigToModel.Instance,
        ];

        /// <summary>The parser that understands the folder, or null when none does.</summary>
        public static IBookParser? For(string? folder) => All.FirstOrDefault(parser => parser.CanParse(folder));

        /// <summary>
        /// True when the folder itself is a book: the backlog, pipeline or published stage folder of a
        /// project, or a published version folder. A folder that only <em>holds</em> books - the
        /// projects root, the workspaces root - is not one, so the explorer never opens a book page for
        /// a container, even when the container happens to hold a single book.
        /// </summary>
        public static bool IsBook(string? folder) =>
            !string.IsNullOrWhiteSpace(folder)
            && (BacklogLibrary.IsBacklogBook(folder)
                || BookLibrary.IsPipelineBook(folder)
                || PublishedLibrary.IsPublishedBook(folder)
                || PublishedVersion.IsVersionFolder(folder));

        /// <summary>Reads the book in the folder. Throws when the folder holds no readable book.</summary>
        public static Book Parse(string? folder)
        {
            var parser = For(folder) ?? throw new InvalidOperationException(Describe(folder));
            var resolved = parser.Resolve(folder!) ?? throw new InvalidOperationException(Describe(folder));

            return parser.Parse(resolved);
        }

        /// <summary>
        /// Folder of the newest published edition of a published book, book folder or version folder.
        /// Null when the folder holds no published edition. The "Bind Book" verb always binds the
        /// newest edition, never a specific older version folder.
        /// </summary>
        public static string? LatestPublished(string? folder)
            => PublishedLibrary.FindBook(folder)?.Latest?.FolderPath;

        /// <summary>Reads the book in the folder, returning null and the reason when it cannot be read.</summary>
        public static Book? TryParse(string? folder, out string? error)
        {
            var parser = For(folder);
            if (parser is null)
            {
                error = Describe(folder);
                return null;
            }

            return parser.TryParse(folder, out error);
        }

        /// <summary>
        /// Explains why no parser accepted the folder: it is missing, it holds several books, or it
        /// is not a book folder at all. Used for the status bar when "Bind Book" cannot open it.
        /// </summary>
        public static string Describe(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return "Select a book folder.";
            }

            if (!Directory.Exists(folder))
            {
                return $"Folder not found: {folder}";
            }

            var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(name))
            {
                name = folder;
            }

            if (PublishedLibrary.ContainsBooks(folder))
            {
                var books = PublishedLibrary.Scan(folder).Select(book => book.DisplayName).ToList();
                return $"{name} holds {books.Count} published book(s); bind one of them: {string.Join(", ", books)}";
            }

            if (BookLibrary.ContainsBooks(folder))
            {
                var books = BookLibrary.Scan(folder).Select(book => book.DisplayName).ToList();
                return $"{name} holds {books.Count} book(s); bind one of them: {string.Join(", ", books)}";
            }

            if (PublishedVersion.IsVersionFolder(folder))
            {
                return $"{name} is a published version folder but it holds no readable edition.";
            }

            if (BookProjects.IsProjectFolder(folder))
            {
                return $"{name} is a project folder but none of its stage folders holds a readable book.";
            }

            if (BookProjects.IsStageName(name))
            {
                return $"{name} is the {name} stage folder of a project but it holds no readable book.";
            }

            if (BookLibrary.IsBookFolder(folder))
            {
                return $"{name} is a book folder but it is not the pipeline or backlog stage folder of a project.";
            }

            return $"{name} is not a book folder: it holds no book.json, no chapters folder and no published version.";
        }
    }
}
