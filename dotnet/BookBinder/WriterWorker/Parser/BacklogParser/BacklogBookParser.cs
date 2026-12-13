using System;
using System.IO;

using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Parser.BacklogParser.Contents;
using WriterWorker.Parser.PipelineParser.Contents;

namespace WriterWorker.Parser.BacklogParser
{
    /// <summary>
    /// Reads a book that only exists as a plan, for example
    /// <c>writer\.framework\templates\backlog\v1</c> or <c>...\projects\nouka\backlog</c>: a folder
    /// below a <c>backlog</c> folder that holds <c>book.json</c> and a progress report but no chapter
    /// text. The plan is projected onto the same <see cref="Book"/> the pipeline produces, so the
    /// pages and the PDF export render a backlog book without knowing where it came from.
    /// </summary>
    internal sealed class BacklogBookParser : IBookParser
    {
        /// <summary>Parser for backlog books; it holds no state, so one instance is shared.</summary>
        public static BacklogBookParser Instance { get; } = new();

        private BacklogBookParser()
        {
        }

        public BookSource Source => BookSource.Backlog;

        /// <summary>
        /// A backlog stage folder (<c>...\projects\nouka\backlog</c>), a book folder whose parent chain
        /// contains a <c>backlog</c> folder, or a project folder whose book has not been drafted yet.
        /// </summary>
        public bool CanParse(string? folder) =>
            folder is { Length: > 0 } && BacklogLibrary.IsBacklogBook(folder);

        /// <summary>The backlog folder of the book: the folder itself, or the stage folder of its project.</summary>
        public string? Resolve(string folder) =>
            BacklogLibrary.IsBacklogBook(folder) ? BacklogLibrary.BookFolderOf(folder) : null;

        public Book Parse(string folder) =>
            ConfigToModel.FromConfigurationParser(BookContent.Load(folder), BookSource.Backlog);
    }
}
