using WriterWorker.Models;

namespace WriterWorker.Controller
{
    /// <summary>
    /// Tells a working book apart from its containers: the explorer asks this before it offers the
    /// pipeline verbs (enrich, write, publish) or the backlog verbs (layout, scaffold).
    /// </summary>
    public static class BookWorkspaces
    {
        /// <summary>
        /// <see cref="BookSource.Pipeline"/> or <see cref="BookSource.Backlog"/> when the folder is a
        /// working book; null when it is a container, a finished edition, or not a book at all.
        /// </summary>
        public static BookSource? Detect(string? folder)
        {
            var source = BookParsers.For(folder)?.Source;
            return source is BookSource.Pipeline or BookSource.Backlog ? source : null;
        }

        /// <summary>True when the folder is a book of the writer pipeline.</summary>
        public static bool IsPipeline(string? folder) => Detect(folder) == BookSource.Pipeline;

        /// <summary>True when the folder is a book that only exists as a backlog plan.</summary>
        public static bool IsBacklog(string? folder) => Detect(folder) == BookSource.Backlog;
    }
}
