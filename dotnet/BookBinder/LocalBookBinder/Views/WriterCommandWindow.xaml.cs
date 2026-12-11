using System.ComponentModel;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LocalBookBinder.Infrastructure;

namespace LocalBookBinder.Views;

/// <summary>
/// A modeless window for one writer command: it shows the exact command line, a progress bar while
/// the CLI runs, and the console output as it arrives, so a slow workflow step never looks frozen.
/// </summary>
public partial class WriterCommandWindow : Window
{
    private const int MaxOutputLength = 2_000_000;
    private const int TrimmedOutputLength = 1_000_000;

    private readonly WriterCommandJob _job;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly StringBuilder _pending = new();
    private readonly DispatcherTimer _pump;

    private bool _closed;
    private bool _finished;

    internal WriterCommandWindow(WriterCommandJob job)
    {
        _job = job;

        InitializeComponent();

        Title = $"{job.Header} — {job.BookName}";
        TitleText.Text = Title;
        SubtitleText.Text = $"Writer workflow “{job.Verb}” for book “{job.BookName}”.";

        CommandText.Text = job.CommandLine;
        FolderText.Text = job.Root;
        StartedText.Text = "-";
        ElapsedText.Text = "0:00";
        ExitCodeText.Text = "-";
        StatusText.Text = "Running";

        _job.OutputReceived += OnOutputReceived;

        // Lines are collected on the reader threads and pushed to the text box a few times a second,
        // which keeps a chatty workflow from flooding the dispatcher.
        _pump = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
        _pump.Tick += OnPumpTick;
    }

    /// <summary>Runs the command and returns its exit code.</summary>
    public async Task<int> RunAsync()
    {
        _pump.Start();
        UpdateElapsed();

        int exitCode;
        try
        {
            exitCode = await _job.RunAsync(_cancellation.Token);
        }
        catch (Exception ex)
        {
            exitCode = -1;
            OnOutputReceived($"Could not run the writer command: {ex.Message}");
        }

        Finish(exitCode);
        return exitCode;
    }

    private void OnOutputReceived(string line)
    {
        lock (_pending)
        {
            _pending.Append(line);
            _pending.Append('\n');
        }
    }

    private void OnPumpTick(object? sender, EventArgs e)
    {
        Flush();
        UpdateElapsed();
    }

    private void Flush()
    {
        string text;
        lock (_pending)
        {
            if (_pending.Length == 0)
            {
                return;
            }

            text = _pending.ToString();
            _pending.Clear();
        }

        if (_closed)
        {
            return;
        }

        EmptyHint.Visibility = Visibility.Collapsed;
        OutputBox.AppendText(text);

        if (OutputBox.Text.Length > MaxOutputLength)
        {
            TrimOutput();
        }

        if (AutoScrollCheck.IsChecked == true)
        {
            OutputBox.ScrollToEnd();
        }
    }

    /// <summary>Drops the oldest half of a very long transcript instead of growing without limit.</summary>
    private void TrimOutput()
    {
        var text = OutputBox.Text;
        var start = text.Length - TrimmedOutputLength;
        var newline = text.IndexOf('\n', start);
        if (newline >= 0 && newline + 1 < text.Length)
        {
            start = newline + 1;
        }

        OutputBox.Text = "[… earlier output trimmed …]\n" + text[start..];
    }

    private void AppendLine(string line)
    {
        OnOutputReceived(line);
        Flush();
    }

    private void UpdateElapsed()
    {
        if (_closed || !Dispatcher.CheckAccess() || _job.StartedAt is not { } started)
        {
            return;
        }

        StartedText.Text = started.ToString("HH:mm:ss");

        var finished = _job.FinishedAt ?? DateTimeOffset.Now;
        var elapsed = finished - started;
        ElapsedText.Text = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
    }

    private void Finish(int exitCode)
    {
        _finished = true;

        // The awaited job can complete on a pool thread, so every visual update goes through the
        // dispatcher that owns the window.
        if (Dispatcher.CheckAccess())
        {
            FinishCore(exitCode);
        }
        else
        {
            Dispatcher.Invoke(() => FinishCore(exitCode));
        }
    }

    private void FinishCore(int exitCode)
    {
        _pump.Stop();
        Flush();

        if (_closed)
        {
            return;
        }

        UpdateElapsed();
        StopButton.IsEnabled = false;
        Progress.IsIndeterminate = false;
        Progress.Value = 100;
        ExitCodeText.Text = exitCode.ToString();

        var stopped = _cancellation.IsCancellationRequested;
        var succeeded = !stopped && exitCode == 0;

        if (succeeded)
        {
            StatusText.Text = "Finished";
            StatusText.Foreground = Brushes.SeaGreen;
            Progress.Foreground = Brushes.SeaGreen;
            AppendLine($"--- {_job.Verb} finished with exit code 0 ---");
        }
        else
        {
            StatusText.Text = stopped ? "Stopped" : "Failed";
            StatusText.Foreground = Brushes.IndianRed;
            Progress.Foreground = Brushes.IndianRed;

            var reason = _job.FailureMessage;
            AppendLine(stopped
                ? $"--- {_job.Verb} stopped before it finished ---"
                : $"--- {_job.Verb} failed with exit code {exitCode} ---");

            if (!string.IsNullOrWhiteSpace(reason) && !stopped)
            {
                AppendLine(reason);
            }
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        StatusText.Text = "Stopping";
        _cancellation.Cancel();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Flush();

        var text = OutputBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            StatusText.Text = "Clipboard busy";
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        // The caller awaits the job, so the token source stays alive: cancelling it is enough to
        // kill the CLI process tree and let the awaiting continuation finish quietly.
        if (!_finished)
        {
            _cancellation.Cancel();
        }

        _closed = true;
        _pump.Stop();
        _job.OutputReceived -= OnOutputReceived;

        base.OnClosing(e);
    }
}
