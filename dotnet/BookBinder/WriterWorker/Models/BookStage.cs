using System;
using System.Collections.Generic;
using System.Linq;

namespace WriterWorker.Models
{
    /// <summary>
    /// The stage an item has reached in the pipeline, shown as a label beside the kind badge of the
    /// page header. The stage is derived from what the parsers recorded - the state of a chapter or a
    /// segment, the tree the book was read from - so a page reports the pipeline's own vocabulary
    /// instead of guessing from folder names.
    /// </summary>
    public static class BookStage
    {
        public const string Backlog = "Backlog";
        public const string Scaffolded = "Scaffolded";
        public const string Enriched = "Enriched";
        public const string Written = "Written";
        public const string Edited = "Edited";
        public const string Translated = "Translated";
        public const string Completed = "Completed";
        public const string Published = "Published";

        /// <summary>The stages from the least to the most advanced, used to report a whole book.</summary>
        private static readonly string[] Order =
            [Backlog, Scaffolded, Enriched, Written, Edited, Translated, Completed, Published];

        /// <summary>
        /// Stage of one segment: the state the pipeline recorded, else the newest text it holds.
        /// A segment with no text at all has only been planned, so it is still in the backlog.
        /// </summary>
        public static string Of(Segment segment)
        {
            if (FromState(segment.State) is { } stated)
            {
                return stated;
            }

            if (!string.IsNullOrWhiteSpace(segment.TranslatedText))
            {
                return Translated;
            }

            if (!string.IsNullOrWhiteSpace(segment.EditorText))
            {
                return Edited;
            }

            return !string.IsNullOrWhiteSpace(segment.WriterText)
                || !string.IsNullOrWhiteSpace(segment.LatestText)
                || !string.IsNullOrWhiteSpace(segment.Body)
                    ? Written
                    : Backlog;
        }

        /// <summary>
        /// Stage of one chapter: the state of its metadata, else the status of the progress report,
        /// else the least advanced stage of its segments - a chapter is only written once every
        /// segment of it is.
        /// </summary>
        public static string Of(Chapter chapter)
        {
            if (FromState(chapter.State) is { } stated)
            {
                return stated;
            }

            if (FromState(chapter.Status) is { } reported)
            {
                return reported;
            }

            var segments = chapter.Segments.Select(Of).ToList();
            return segments.Count == 0 ? Backlog : Least(segments);
        }

        /// <summary>
        /// Stage of a whole book: the tree it was read from when that tree settles it, else the least
        /// advanced stage of its chapters.
        /// </summary>
        public static string Of(Book? book)
        {
            if (book is null)
            {
                return string.Empty;
            }

            switch (book.Source)
            {
                case BookSource.Published:
                    return Published;
                case BookSource.Backlog:
                    return Backlog;
            }

            var chapters = book.Chapters.Select(Of).ToList();
            return chapters.Count == 0 ? Backlog : Least(chapters);
        }

        /// <summary>The state a parser recorded, in the vocabulary of the header, or null when unknown.</summary>
        private static string? FromState(string? state) => state?.Trim().ToLowerInvariant() switch
        {
            "backlog" or "planned" or "pending" => Backlog,
            "scaffolded" => Scaffolded,
            "enriched" => Enriched,
            "drafted" or "written" => Written,
            "edited" => Edited,
            "translated" => Translated,
            "completed" or "validated" => Completed,
            "published" => Published,
            _ => null,
        };

        /// <summary>The least advanced of <paramref name="stages"/>.</summary>
        private static string Least(IEnumerable<string> stages)
        {
            var least = Backlog;
            var leastRank = int.MaxValue;

            foreach (var stage in stages)
            {
                var rank = Rank(stage);
                if (rank < leastRank)
                {
                    leastRank = rank;
                    least = stage;
                }
            }

            return least;
        }

        private static int Rank(string stage)
        {
            var rank = Array.IndexOf(Order, stage);
            return rank < 0 ? 0 : rank;
        }
    }
}
