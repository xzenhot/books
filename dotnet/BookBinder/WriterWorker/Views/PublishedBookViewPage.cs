using WriterWorker.Models;

namespace WriterWorker.Views
{
    /// <summary>
    /// Reader of a finished edition, read from a published version folder. The edition is the book
    /// as it was published: the reader is read-only, the formatting toolbar and the content-source
    /// dropdown are hidden, and the section menu keeps only the commands that read or copy text.
    /// The header badge and the status bar name the edition and its version.
    /// </summary>
    public class PublishedBookViewPage : BookViewPage
    {
        public PublishedBookViewPage(string bookFolder)
            : base(bookFolder)
        {
        }

        /// <summary>Shows an edition that was already parsed, for example by the published book list.</summary>
        public PublishedBookViewPage(Book book, string bookFolder)
            : base(book, bookFolder)
        {
        }

        /// <summary>A published edition is finished, so it is never edited.</summary>
        protected override bool IsEditableEdition => false;

        public override string WindowTitle => "Book · Published edition";
    }
}
