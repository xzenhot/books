using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Creates a book from a single form: it collects the premise, form, chapter and segment count,
    /// language and style, then runs <c>book.ps1 author</c> - the orchestration verb that walks the
    /// whole lifecycle (init → layout → scaffold → enrich → write → review → publish → print) - and
    /// shows each stage as it starts plus the console output of every command.
    /// </summary>
    public partial class NewBookWindow : Window
    {
        /// <summary>Stages <c>book.ps1 author</c> runs, in the order it prints them.</summary>
        private static readonly string[] StageOrder =
        [
            "init", "layout", "scaffold", "enrich", "write", "review", "publish", "print",
        ];

        /// <summary>Matches the banner the orchestration verb prints when a stage starts.</summary>
        private static readonly Regex StageBanner = new(
            @"---\s*\[(?<index>\d+)/(?<count>\d+)\]\s*(?<stage>[A-Za-z0-9_-]+)\s*---",
            RegexOptions.Compiled);

        /// <summary>Characters a folder name may not use, mirroring the Python tools' check.</summary>
        private static readonly char[] InvalidNameChars = ['/', '\\', ':', '<', '>', '"', '|', '?', '*'];

        private readonly INewBookHost _host;
        private readonly ObservableCollection<string> _stages = [];
        private CancellationTokenSource? _cancellation;
        private bool _running;

        public NewBookWindow(INewBookHost host)
        {
            ArgumentNullException.ThrowIfNull(host);
            InitializeComponent();
            BookTheme.Ensure(this);

            _host = host;
            StageList.ItemsSource = _stages;

            FormBox.ItemsSource = new[] { "poetry", "novel" };
            FormBox.SelectedIndex = 0;

            ResetStages();
            UpdateCommandPreview();

            Loaded += (_, _) => BookNameBox.Focus();
            Closing += NewBookWindow_Closing;
        }

        private bool IsPoetry => FormBox.SelectedItem as string != "novel";

        private void Field_Changed(object sender, TextChangedEventArgs e) => UpdateCommandPreview();

        private void Form_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (SegmentsBox is null)
            {
                return;
            }

            // A novel has no per-chapter segments, so the field is disabled rather than rejected later.
            SegmentsBox.IsEnabled = !_running && IsPoetry;
            UpdateCommandPreview();
        }

        private void Create_Click(object sender, RoutedEventArgs e) => _ = CreateBookAsync();

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            if (!_running)
            {
                return;
            }

            SetStatus("Stopping…", "MutedTextBrush");
            _cancellation?.Cancel();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void NewBookWindow_Closing(object? sender, CancelEventArgs e)
        {
            // Closing the window kills the process tree, exactly like the Stop button, so a book is
            // never left half-created by a window that disappears.
            _cancellation?.Cancel();
        }

        private async Task CreateBookAsync()
        {
            if (_running)
            {
                return;
            }

            var request = BuildRequest();
            if (request is null)
            {
                return;
            }

            _running = true;
            _cancellation = new CancellationTokenSource();
            SetFormEnabled(false);
            CreateButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            ResetStages();
            LogBox.Clear();
            EmptyHint.Visibility = Visibility.Visible;
            StageProgress.Value = 0;
            StageText.Text = "Starting…";
            SetStatus($"Creating \"{request.BookName}\"…", "MutedTextBrush");

            var progress = new Progress<string>(OnOutput);

            try
            {
                var result = await _host.CreateBookAsync(request, progress, _cancellation.Token);

                if (_cancellation.IsCancellationRequested)
                {
                    StageText.Text = "Stopped";
                    SetStatus("Book creation stopped. The book folder may hold a partial pipeline.", "NewBookErrorBrush");
                }
                else if (result.Succeeded)
                {
                    StageProgress.Value = StageProgress.Maximum;
                    MarkAllStagesDone();
                    StageText.Text = "Finished";

                    var folder = result.BookFolder ?? _host.BookFolderOf(request.BookName) ?? request.BookName;
                    SetStatus($"Book creation completed at {folder}", "NewBookSuccessBrush");
                    MessageBox.Show(
                        this,
                        $"Book creation completed at {folder}",
                        "Create Book",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    StageText.Text = "Failed";
                    var reason = string.IsNullOrWhiteSpace(result.FailureMessage)
                        ? $"exit code {result.ExitCode}"
                        : result.FailureMessage;
                    SetStatus($"Book creation failed: {reason}", "NewBookErrorBrush");
                    MessageBox.Show(
                        this,
                        $"Book creation failed: {reason}",
                        "Create Book",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                StageText.Text = "Failed";
                SetStatus("Book creation failed: " + exception.Message, "NewBookErrorBrush");
            }
            finally
            {
                _cancellation?.Dispose();
                _cancellation = null;
                _running = false;
                SetFormEnabled(true);
                CreateButton.IsEnabled = true;
                StopButton.IsEnabled = false;
            }
        }

        /// <summary>
        /// Reads the form into a request, or reports the first invalid field and returns null. The
        /// book name mirrors the Python tools' rule: a single folder name, never a path.
        /// </summary>
        private NewBookRequest? BuildRequest()
        {
            var name = BookNameBox.Text.Trim();
            if (name.Length == 0)
            {
                return Fail("Enter a book name.", BookNameBox);
            }

            if (name is "." or ".." || name.IndexOfAny(InvalidNameChars) >= 0)
            {
                return Fail(@"The book name must be a single folder name (no \ / : * ? "" < > |).", BookNameBox);
            }

            var existing = _host.BookFolderOf(name);
            if (!string.IsNullOrWhiteSpace(existing) && Directory.Exists(existing))
            {
                return Fail($"A book named \"{name}\" already exists at {existing}. Choose another name.", BookNameBox);
            }

            var gist = GistBox.Text.Trim();
            if (gist.Length == 0)
            {
                return Fail("Enter the premise (gist) the book is written from.", GistBox);
            }

            var form = FormBox.SelectedItem as string ?? "poetry";

            if (!int.TryParse(ChaptersBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var chapters)
                || chapters < 1 || chapters > 999)
            {
                return Fail("Chapters must be a whole number between 1 and 999.", ChaptersBox);
            }

            int? segments = null;
            if (form == "poetry")
            {
                if (!int.TryParse(SegmentsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    || parsed < 1 || parsed > 99)
                {
                    return Fail("Segments must be a whole number between 1 and 99.", SegmentsBox);
                }

                segments = parsed;
            }

            var language = LanguageBox.Text.Trim();
            if (language.Length == 0)
            {
                language = "bengali";
            }

            var style = StyleBox.Text.Trim();
            if (style.Length == 0)
            {
                style = "desh";
            }

            var arguments = new StringBuilder();
            arguments.Append("-gist ").Append(Quote(gist));
            arguments.Append(" -form ").Append(form);
            arguments.Append(" -chapter ").Append(chapters.ToString(CultureInfo.InvariantCulture));
            if (segments is { } count)
            {
                arguments.Append(" -segment ").Append(count.ToString(CultureInfo.InvariantCulture));
            }

            arguments.Append(" -language ").Append(Quote(language));
            arguments.Append(" -style ").Append(Quote(style));

            return new NewBookRequest
            {
                BookName = name,
                Arguments = arguments.ToString(),
                Gist = gist,
                Form = form,
                Chapters = chapters,
                Segments = segments,
                Language = language,
                Style = style,
                CommandLine = $".\\book.ps1 author {name} {arguments}",
            };
        }

        private NewBookRequest? Fail(string message, Control focus)
        {
            SetStatus(message, "NewBookErrorBrush");
            focus.Focus();
            return null;
        }

        /// <summary>Rebuilds the read-only command line as the form changes.</summary>
        private void UpdateCommandPreview()
        {
            if (CommandPreview is null || BookNameBox is null)
            {
                return;
            }

            var name = BookNameBox.Text.Trim();
            var form = FormBox?.SelectedItem as string ?? "poetry";
            var chapters = ChaptersBox?.Text.Trim() is { Length: > 0 } chapterText ? chapterText : "12";
            var language = LanguageBox?.Text.Trim() is { Length: > 0 } languageText ? languageText : "bengali";
            var style = StyleBox?.Text.Trim() is { Length: > 0 } styleText ? styleText : "desh";
            var gist = GistBox?.Text.Trim() ?? string.Empty;

            var preview = new StringBuilder();
            preview.Append(@".\book.ps1 author ");
            preview.Append(name.Length > 0 ? name : "<bookname>");
            preview.Append(" -gist ").Append(Quote(gist));
            preview.Append(" -form ").Append(form);
            preview.Append(" -chapter ").Append(chapters);
            if (form == "poetry")
            {
                var segments = SegmentsBox?.Text.Trim() is { Length: > 0 } segmentText ? segmentText : "4";
                preview.Append(" -segment ").Append(segments);
            }

            preview.Append(" -language ").Append(Quote(language));
            preview.Append(" -style ").Append(Quote(style));
            CommandPreview.Text = preview.ToString();
        }

        /// <summary>Handles one console line: appends it and advances the stage strip on a banner.</summary>
        private void OnOutput(string line)
        {
            if (line is null)
            {
                return;
            }

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnOutput(line));
                return;
            }

            EmptyHint.Visibility = Visibility.Collapsed;
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();

            var match = StageBanner.Match(line);
            if (match.Success && int.TryParse(match.Groups["index"].Value, out var index))
            {
                ShowStage(index, match.Groups["stage"].Value);
            }
        }

        private void ShowStage(int index, string stage)
        {
            for (var i = 0; i < StageOrder.Length; i++)
            {
                var number = i + 1;
                _stages[i] = number < index ? $"✔ {StageOrder[i]}"
                    : number == index ? $"▶ {StageOrder[i]}"
                    : $"○ {StageOrder[i]}";
            }

            StageProgress.Value = Math.Clamp(index - 1, 0, StageOrder.Length);
            StageText.Text = $"Stage {index} of {StageOrder.Length} — {stage}…";
            SetStatus($"Running {stage}…", "MutedTextBrush");
        }

        private void MarkAllStagesDone()
        {
            for (var i = 0; i < StageOrder.Length; i++)
            {
                _stages[i] = $"✔ {StageOrder[i]}";
            }
        }

        private void ResetStages()
        {
            _stages.Clear();
            foreach (var stage in StageOrder)
            {
                _stages.Add($"○ {stage}");
            }
        }

        private void SetFormEnabled(bool enabled)
        {
            BookNameBox.IsEnabled = enabled;
            GistBox.IsEnabled = enabled;
            FormBox.IsEnabled = enabled;
            ChaptersBox.IsEnabled = enabled;
            LanguageBox.IsEnabled = enabled;
            StyleBox.IsEnabled = enabled;
            SegmentsBox.IsEnabled = enabled && IsPoetry;
        }

        private void SetStatus(string message, string brushKey)
        {
            StatusText.Text = message;
            if (TryFindResource(brushKey) is Brush brush)
            {
                StatusText.Foreground = brush;
            }
        }

        /// <summary>Quotes one value as a single PowerShell token, keeping spaces and quotes intact.</summary>
        private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
    }
}
