using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace WriterWorker.Models
{
    /// <summary>
    /// Identifies one section of the assembled-book reader and wraps the segment it was filled
    /// from: the identifier is <c>BookName#ChapterID#Segment</c>, and the chapter and segment stay
    /// reachable from the section, so a command that acts on a section does not have to search the
    /// book again. The object travels as the <c>Tag</c> of its <c>Section</c>.
    /// </summary>
    public sealed class SectionTag
    {
        public SectionTag(string bookName, string chapterId, string segmentId)
        {
            BookName = bookName;
            ChapterId = chapterId;
            SegmentId = segmentId;
        }

        /// <summary>Name the book is known by, normally the project name.</summary>
        public string BookName { get; }

        /// <summary>Chapter the section belongs to, normally its folder name.</summary>
        public string ChapterId { get; }

        /// <summary>Segment the section holds, normally its folder name; empty for chapter text.</summary>
        public string SegmentId { get; }

        /// <summary>Identifier shown in the status bar: <c>BookName#ChapterID#Segment</c>.</summary>
        public string Identifier => $"{BookName}#{ChapterId}#{SegmentId}";

        /// <summary>Chapter the section was filled from; null when the section has no chapter.</summary>
        public Chapter? Chapter { get; init; }

        /// <summary>Segment the section was filled from; null when the text came from the chapter body.</summary>
        public Segment? Segment { get; init; }

        /// <summary>
        /// Builds the tag of a section. The model of a pipeline book carries no IDs, so the folder
        /// names stand in, then the positions; the segment part stays empty for text that comes
        /// from the chapter body.
        /// </summary>
        public static SectionTag For(Book book, Chapter chapter, Segment? segment)
        {
            ArgumentNullException.ThrowIfNull(book);
            ArgumentNullException.ThrowIfNull(chapter);

            var folder = string.IsNullOrWhiteSpace(book.FolderPath)
                ? null
                : Path.GetFileName(book.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            return new SectionTag(
                Part(book.Name, book.ID, folder) ?? "book",
                Part(chapter.Name, chapter.ID) ?? chapter.Index.ToString(CultureInfo.InvariantCulture),
                segment is null
                    ? string.Empty
                    : Part(segment.Name, segment.ID) ?? segment.Index.ToString(CultureInfo.InvariantCulture))
            {
                Chapter = chapter,
                Segment = segment,
            };
        }

        /// <summary>First part of the identifier, with the separator replaced so the tag stays split-able.</summary>
        private static string? Part(params string?[] values)
            => values.Select(value => value?.Trim())
                .FirstOrDefault(value => !string.IsNullOrEmpty(value))
                ?.Replace('#', '_');

        public override string ToString() => Identifier;
    }
}
