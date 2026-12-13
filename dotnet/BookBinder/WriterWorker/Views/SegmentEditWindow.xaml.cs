using System.IO;
using System.Windows;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// A plain Notepad-style editor for one segment: it loads the segment text, lets the user edit
    /// it freely, and writes the result back to the segment's editor-stage file on save.
    /// </summary>
    public partial class SegmentEditWindow : Window
    {
        private readonly string? _savePath;

        public SegmentEditWindow(string? initialText, string? savePath, string? title)
        {
            InitializeComponent();
            BookTheme.Ensure(this);

            _savePath = savePath;

            if (!string.IsNullOrWhiteSpace(title))
            {
                Title = $"Edit Segment — {title}";
            }

            EditorBox.Text = initialText ?? string.Empty;
            HintText.Text = string.IsNullOrWhiteSpace(savePath)
                ? "This segment has no folder, so it cannot be saved back to disk."
                : $"Saving to {savePath}";
            SaveButton.IsEnabled = !string.IsNullOrWhiteSpace(savePath);
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_savePath))
            {
                return;
            }

            var directory = Path.GetDirectoryName(_savePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_savePath, EditorBox.Text);
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
            => DialogResult = false;
    }
}
