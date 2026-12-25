using System.Collections.Generic;
using System.IO;
using System.Linq;

using WriterWorker.Controller;

namespace WriterWorker.Parser.PublishedParser.Contents
{
    /// <summary>
    /// One published book folder (for example <c>...\workspaces\projects\nouka\published</c>, or the project
    /// <c>...\projects\nouka</c> whose <c>published</c> folder holds the versions) with the version
    /// folders the publish step has cut into it.
    /// </summary>
    internal sealed class PublishedEntry
    {
        public PublishedEntry(string folderPath)
        {
            FolderPath = Path.GetFullPath(folderPath);
            FolderName = BookProjects.BookNameOf(FolderPath);
        }

        public string FolderPath { get; }

        public string FolderName { get; }

        /// <summary>Book title read from the <c>book.md</c> heading of the newest version.</summary>
        public string? Title { get; set; }

        /// <summary>Why the book folder could not be read, or null when it was.</summary>
        public string? Error { get; set; }

        /// <summary>Versions found on disk, oldest first.</summary>
        public List<PublishedVersion> Versions { get; } = [];

        public PublishedVersion? Latest => Versions.Count == 0 ? null : Versions[^1];

        public int VersionCount => Versions.Count;

        public string? PublishedAt => Latest?.PublishedAt;

        public string DisplayName =>
            new[] { Title, FolderName }.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? FolderName;

        public override string ToString() => DisplayName;
    }
}
