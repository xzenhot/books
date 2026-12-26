using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Shows every available text of one segment (final, writer, editor, translator and each
    /// saved version) in tabs. The texts come from the parsed <see cref="Segment"/>; refresh reads the
    /// segment folder again, and enrich, write and review run the writer verbs for this segment and
    /// the chapter that holds it.
    /// </summary>
    public partial class SegmentPage : UserControl, IBookPage
    {
        private readonly IBookPageHost? _host;
        private string? _chapterTitle;

        public SegmentPage()
        {
            InitializeComponent();
            BookTheme.Ensure(this);
        }

        public SegmentPage(Segment segment, string? chapterTitle = null, IBookPageHost? host = null)
            : this()
        {
            _host = host;
            Load(segment, chapterTitle);
        }

        public Segment? Segment { get; private set; }

        public string HeaderTitle { get; private set; } = string.Empty;

        string IBookPage.Title => HeaderTitle;

        /// <summary>Kind of page, shown in the header badge.</summary>
        public string WindowTitle => "Segment";

        public string CreatedBy { get; private set; } = BookMeta.Unknown;

        public string CreatedOn { get; private set; } = BookMeta.Unknown;

        public string HeaderSubtitle { get; private set; } = string.Empty;

        /// <summary>Stage the segment has reached in the pipeline, shown beside the kind badge.</summary>
        public string HeaderStage { get; private set; } = string.Empty;

        public string HeaderStats { get; private set; } = string.Empty;

        public string StatusText { get; private set; } = string.Empty;

        public string Directory { get; private set; } = string.Empty;

        private void Load(Segment segment, string? chapterTitle)
        {
            Segment = segment;
            _chapterTitle = chapterTitle;

            // Keep the tab the reader is on when the page is refreshed.
            var selected = TextTabs.SelectedIndex;
            TextTabs.Items.Clear();

            HeaderTitle = FirstNonEmpty(segment.Title, DescriptiveName(segment), $"Segment {segment.Index}");
            HeaderSubtitle = JoinParts(chapterTitle, $"Segment {segment.Index}", segment.Name, segment.State);
            HeaderStats = JoinParts(
                $"{segment.WordCount:N0} words",
                segment.WordTarget > 0 ? $"target {segment.WordTarget:N0}" : null,
                $"text: {segment.TextSource ?? "none"}");
            HeaderStage = BookStage.Of(segment);
            StatusText = segment.TextSource is null or "none"
                ? "No text has been written for this segment yet."
                : $"{CountTabs(segment)} text variant(s) available.";
            Directory = segment.FolderPath ?? string.Empty;
            CreatedBy = BookMeta.Text(segment.CreatedBy);
            CreatedOn = BookMeta.Date(segment.CreatedOn, segment.FolderPath);

            AddTab("Final", segment.Body, "No text yet.");
            AddDistinctTab("Latest", segment.LatestText, segment.Body);
            AddDistinctTab("Writer", segment.WriterText, segment.Body);
            AddDistinctTab("Editor", segment.EditorText, segment.Body);
            AddDistinctTab("Translator", segment.TranslatedText, segment.Body);

            foreach (var version in segment.EditorVersions)
            {
                AddTab($"Editor v{version.Version}", version.Text, "Empty snapshot.");
            }

            foreach (var version in segment.Versions)
            {
                AddTab($"v{version.Version}", version.Text, "Empty snapshot.");
            }

            if (segment.FurtherReferences.Count > 0)
            {
                AddTab("References", FormatReferences(segment), "No references.");
            }

            if (selected >= 0 && selected < TextTabs.Items.Count)
            {
                TextTabs.SelectedIndex = selected;
            }

            DataContext = null;
            DataContext = this;

            UpdateCommands();
        }

        /// <summary>The verbs need a host and a folder to act on, so they are disabled otherwise.</summary>
        private void UpdateCommands()
        {
            var canRun = _host is not null && TryTarget(out _, out _, out _);

            EnrichButton.IsEnabled = canRun;
            WriteButton.IsEnabled = canRun;
            ReviewButton.IsEnabled = canRun;
            RelativePathMenuItem.IsEnabled = _host is not null && Segment?.FolderPath is { Length: > 0 };
        }

        /// <summary>Copies this segment's folder, relative to the workspace.</summary>
        private void RelativePath_Click(object sender, RoutedEventArgs e)
            => _host?.CopyRelativePath(Segment?.FolderPath);

        private async void Enrich_Click(object sender, RoutedEventArgs e) =>
            await RunCommandAsync(
                "enrich",
                (chapter, segment) => $"{chapter}.{segment}",
                "Enrich Segment",
                "Enriching",
                "enriched");

        private async void Write_Click(object sender, RoutedEventArgs e) =>
            await RunCommandAsync(
                "write",
                (chapter, segment) => $"chapter {chapter} segment {segment}",
                "Write Segment",
                "Writing",
                "written");

        private async void Review_Click(object sender, RoutedEventArgs e) =>
            await RunCommandAsync(
                "review",
                (chapter, segment) => $"{chapter}.{segment}",
                "Review Chapter",
                "Reviewing",
                "reviewed");

        /// <summary>
        /// Runs one writer verb for this segment and reads the segment folder again afterwards. The
        /// scripts take the book name and the chapter/segment numbers, so the folder above
        /// <c>chapters</c> and the two indexes are all they need.
        /// </summary>
        private async Task RunCommandAsync(
            string verb,
            Func<string, int, string> arguments,
            string header,
            string label,
            string done)
        {
            if (_host is null || !TryTarget(out var bookFolder, out var chapterIndex, out var segmentIndex))
            {
                return;
            }

            StatusText = $"{label} segment {chapterIndex}.{segmentIndex}…";
            RefreshBindings();

            var exitCode = await _host.RunWriterCommandAsync(
                bookFolder,
                verb,
                arguments(chapterIndex, segmentIndex),
                header,
                label);

            if (exitCode == 0)
            {
                Reload();
                StatusText = $"Segment {chapterIndex}.{segmentIndex} {done}.";
            }
            else
            {
                StatusText = $"{label} segment {chapterIndex}.{segmentIndex} failed (exit code {exitCode}).";
            }

            RefreshBindings();
        }

        /// <summary>Reads the segment folder again and shows what it now holds.</summary>
        private void Reload()
        {
            if (Segment is { } segment && SegmentReloader.Reload(segment))
            {
                Load(segment, _chapterTitle);
            }
        }

        /// <summary>
        /// Book folder, chapter index and segment index of this segment. The writer scripts take the
        /// book name and resolve its stages themselves, so the folder the chapters folder sits in is
        /// enough: <c>chapters\3\segments\2</c> is segment 2 of chapter 3.
        /// </summary>
        private bool TryTarget(out string bookFolder, out string chapterIndex, out int segmentIndex)
        {
            bookFolder = string.Empty;
            chapterIndex = string.Empty;
            segmentIndex = Segment?.Index ?? 0;

            if (Segment?.FolderPath is not { Length: > 0 } segmentFolder)
            {
                return false;
            }

            // segments\<n> -> chapters\<chapter> -> chapters -> the stage folder that holds it.
            var segmentsFolder = Path.GetDirectoryName(segmentFolder);
            var chapterFolder = segmentsFolder is null ? null : Path.GetDirectoryName(segmentsFolder);
            var stageFolder = chapterFolder is null ? null : Path.GetDirectoryName(Path.GetDirectoryName(chapterFolder));

            if (string.IsNullOrWhiteSpace(chapterFolder) || string.IsNullOrWhiteSpace(stageFolder))
            {
                return false;
            }

            bookFolder = stageFolder;
            chapterIndex = Path.GetFileName(chapterFolder) is { Length: > 0 } name
                ? name
                : (Segment?.Index ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return chapterIndex.Length > 0;
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (Segment is not { } segment)
            {
                return;
            }

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                if (!SegmentReloader.Reload(segment))
                {
                    StatusText = "The segment folder is gone, so there is nothing to refresh.";
                    RefreshBindings();
                    return;
                }

                Load(segment, _chapterTitle);
                StatusText = $"{StatusText} Refreshed at {DateTime.Now:HH:mm:ss}.";
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException
                or NotSupportedException
                or ArgumentException
                or JsonException)
            {
                StatusText = exception.Message;
                RefreshBindings();
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void RefreshBindings()
        {
            DataContext = null;
            DataContext = this;
        }

        /// <summary>The header refresh reads the segment again, like the toolbar button does.</summary>
        private void Header_RefreshRequested(object sender, RoutedEventArgs e) => Refresh_Click(sender, e);

        private void AddDistinctTab(string header, string? text, string? current)
        {
            if (string.IsNullOrWhiteSpace(text) || string.Equals(text, current, StringComparison.Ordinal))
            {
                return;
            }

            AddTab(header, text, string.Empty);
        }

        private void AddTab(string header, string? text, string placeholder)
            => TextTabs.Items.Add(TextTab.Create(this, header, text, placeholder));

        private static int CountTabs(Segment segment)
            => (string.IsNullOrWhiteSpace(segment.Body) ? 0 : 1)
               + new[] { segment.LatestText, segment.WriterText, segment.EditorText, segment.TranslatedText }
                   .Count(text => !string.IsNullOrWhiteSpace(text))
               + segment.EditorVersions.Count
               + segment.Versions.Count;

        private static string FormatReferences(Segment segment)
        {
            var builder = new StringBuilder();
            foreach (var reference in segment.FurtherReferences)
            {
                builder.Append(reference.Number).Append(". ").AppendLine(reference.Text);
                if (!string.IsNullOrWhiteSpace(reference.WebLink))
                {
                    builder.Append("    ").AppendLine(reference.WebLink);
                }

                builder.AppendLine();
            }

            return builder.ToString().TrimEnd();
        }

        private static string? DescriptiveName(Segment segment)
            => string.Equals(segment.Name, segment.Index.ToString(), StringComparison.Ordinal)
                ? null
                : segment.Name;

        private static string FirstNonEmpty(params string?[] values)
            => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

        private static string JoinParts(params string?[] parts)
            => string.Join("  ·  ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}
