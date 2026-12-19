using WriterWorker.Models;

namespace WriterWorker.Views
{
    /// <summary>
    /// Reader of the working copy of a book, read from the pipeline stage of its project. The text
    /// is editable and the section menu offers every command, including the ones that save,
    /// refresh and rewrite the segment on disk. The header badge and the status bar name the
    /// edition, so the page can never be mistaken for a finished edition.
    /// </summary>
    public class PipelineBookViewPage : BookViewPage
    {
        public PipelineBookViewPage(string bookFolder)
            : base(bookFolder)
        {
        }

        /// <summary>Shows a working copy that was already parsed, for example by a book list.</summary>
        public PipelineBookViewPage(Book book, string bookFolder)
            : base(book, bookFolder)
        {
        }

        /// <summary>
        /// A working copy is editable only while the model really is a pipeline book; a published
        /// edition opened through this page stays read-only, so the folder it came from is never
        /// written over.
        /// </summary>
        protected override bool IsEditableEdition => Book?.Source != BookSource.Published;
    }
}
