using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Manager;
using IdmClone.Core.Models;

namespace IdmClone.App.Views;

public partial class SchedulerWindow : Window
{
    private sealed class QueueEntry
    {
        public required DownloadQueue Queue { get; init; }
        public required string DisplayName { get; init; }
    }

    private sealed class PowerOption
    {
        public required CompletionPowerAction Action { get; init; }
        public required string Label { get; init; }
    }

    private sealed class QueueFileRow
    {
        public required string Id { get; init; }
        public required int Order { get; init; }
        public required string FileName { get; init; }
        public required string SizeText { get; init; }
        public required string StatusText { get; init; }
    }

    private readonly DownloadManager _manager;
    private readonly ObservableCollection<QueueEntry> _queueEntries = new();
    private readonly ObservableCollection<QueueFileRow> _fileRows = new();
    private string _selectedQueueName;
    private bool _loading;

    public SchedulerWindow(DownloadManager manager, string? initialQueueName = null)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);

        _manager = manager;
        _selectedQueueName = string.IsNullOrWhiteSpace(initialQueueName)
            ? DownloadQueue.MainQueueName
            : initialQueueName;

        QueuesListBox.ItemsSource = _queueEntries;
        QueueFilesGrid.ItemsSource = _fileRows;
        ConcurrentCombo.ItemsSource = Enumerable.Range(1, 10).ToList();

        PopulatePowerOptions();
        RefreshQueuesList();

        _manager.QueuesChanged += OnManagerChanged;
        _manager.DownloadUpdated += OnDownloadUpdated;
        Closed += (_, _) =>
        {
            _manager.QueuesChanged -= OnManagerChanged;
            _manager.DownloadUpdated -= OnDownloadUpdated;
        };
    }

    private void OnManagerChanged() => Dispatcher.BeginInvoke(() => RefreshQueuesList());

    private void OnDownloadUpdated(DownloadItem item)
    {
        if (string.Equals(item.QueueName, _selectedQueueName, StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(RefreshQueueFilesGrid);
        }
    }

    private void PopulatePowerOptions()
    {
        PowerActionCombo.ItemsSource = new[]
        {
            new PowerOption { Action = CompletionPowerAction.None, Label = LocalizationManager.Get("Loc_Power_None", "Do nothing") },
            new PowerOption { Action = CompletionPowerAction.ExitApp, Label = LocalizationManager.Get("Loc_Power_ExitApp", "Exit IDM Clone") },
            new PowerOption { Action = CompletionPowerAction.Sleep, Label = LocalizationManager.Get("Loc_Power_Sleep", "Sleep") },
            new PowerOption { Action = CompletionPowerAction.Hibernate, Label = LocalizationManager.Get("Loc_Power_Hibernate", "Hibernate") },
            new PowerOption { Action = CompletionPowerAction.Shutdown, Label = LocalizationManager.Get("Loc_Power_Shutdown", "Shut down") },
            new PowerOption { Action = CompletionPowerAction.Restart, Label = LocalizationManager.Get("Loc_Power_Restart", "Restart") },
            new PowerOption { Action = CompletionPowerAction.Lock, Label = LocalizationManager.Get("Loc_Power_Lock", "Lock PC") }
        };
    }

    private void RefreshQueuesList()
    {
        _loading = true;
        try
        {
            var queues = _manager.GetQueues();
            _queueEntries.Clear();
            foreach (var q in queues)
            {
                bool running = _manager.IsQueueActive(q.Name);
                string prefix = running ? "\u25B6 " : (q.StartAtEnabled ? "\u23F0 " : string.Empty);
                _queueEntries.Add(new QueueEntry
                {
                    Queue = q,
                    DisplayName = $"{prefix}{q.Name}"
                });
            }

            var match = _queueEntries.FirstOrDefault(e =>
                            string.Equals(e.Queue.Name, _selectedQueueName, StringComparison.OrdinalIgnoreCase))
                        ?? _queueEntries.FirstOrDefault();
            if (match != null)
            {
                _selectedQueueName = match.Queue.Name;
                QueuesListBox.SelectedItem = match;
                LoadQueueToEditor(match.Queue);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private void LoadQueueToEditor(DownloadQueue q)
    {
        _loading = true;
        try
        {
            DeleteQueueBtn.IsEnabled = !q.IsSystemQueue;
            bool running = _manager.IsQueueActive(q.Name);
            StartNowBtn.IsEnabled = !running;
            StopQueueBtn.IsEnabled = running;

            StartAtCheck.IsChecked = q.StartAtEnabled;
            StartTimeBox.Text = string.IsNullOrWhiteSpace(q.StartTime) ? "02:00" : q.StartTime;
            OneTimeRadio.IsChecked = q.StartOnceOnDate;
            PeriodicRadio.IsChecked = !q.StartOnceOnDate;
            StartDateBox.Text = string.IsNullOrWhiteSpace(q.StartDate)
                ? DateTime.Today.ToString("yyyy-MM-dd")
                : q.StartDate;

            var days = new HashSet<int>(q.RepeatDaysOfWeek ?? new List<int>());
            DaySunCheck.IsChecked = days.Contains((int)DayOfWeek.Sunday);
            DayMonCheck.IsChecked = days.Contains((int)DayOfWeek.Monday);
            DayTueCheck.IsChecked = days.Contains((int)DayOfWeek.Tuesday);
            DayWedCheck.IsChecked = days.Contains((int)DayOfWeek.Wednesday);
            DayThuCheck.IsChecked = days.Contains((int)DayOfWeek.Thursday);
            DayFriCheck.IsChecked = days.Contains((int)DayOfWeek.Friday);
            DaySatCheck.IsChecked = days.Contains((int)DayOfWeek.Saturday);

            StopAtCheck.IsChecked = q.StopAtEnabled;
            StopTimeBox.Text = string.IsNullOrWhiteSpace(q.StopTime) ? "06:00" : q.StopTime;

            PowerActionCombo.SelectedValue = q.CompletionAction;
            ForcePowerCheck.IsChecked = q.ForcePowerAction;
            ConcurrentCombo.SelectedItem = Math.Clamp(q.MaxConcurrentDownloads, 1, 10);

            UpdateScheduleInputsEnabled();
            RefreshQueueFilesGrid();
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateScheduleInputsEnabled()
    {
        bool startOn = StartAtCheck.IsChecked == true;
        StartTimeBox.IsEnabled = startOn;
        OneTimeRadio.IsEnabled = startOn;
        PeriodicRadio.IsEnabled = startOn;
        StartDateBox.IsEnabled = startOn && OneTimeRadio.IsChecked == true;

        bool daysEnabled = startOn && PeriodicRadio.IsChecked == true;
        DaySunCheck.IsEnabled = daysEnabled;
        DayMonCheck.IsEnabled = daysEnabled;
        DayTueCheck.IsEnabled = daysEnabled;
        DayWedCheck.IsEnabled = daysEnabled;
        DayThuCheck.IsEnabled = daysEnabled;
        DayFriCheck.IsEnabled = daysEnabled;
        DaySatCheck.IsEnabled = daysEnabled;

        StopTimeBox.IsEnabled = StopAtCheck.IsChecked == true;
    }

    private void RefreshQueueFilesGrid()
    {
        string? selectedId = (QueueFilesGrid.SelectedItem as QueueFileRow)?.Id;
        var items = _manager.GetQueueItems(_selectedQueueName);

        _fileRows.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            _fileRows.Add(new QueueFileRow
            {
                Id = item.Id,
                Order = i + 1,
                FileName = item.FileName,
                SizeText = FormatHelper.FormatBytes(item.TotalBytes ?? item.DownloadedBytes),
                StatusText = FormatHelper.FormatStatus(item)
            });
        }

        if (selectedId != null)
        {
            var match = _fileRows.FirstOrDefault(r => string.Equals(r.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                QueueFilesGrid.SelectedItem = match;
        }
    }

    private bool SaveCurrentEditor()
    {
        var current = _manager.GetQueue(_selectedQueueName);
        if (current == null)
            return true;

        if (StartAtCheck.IsChecked == true && !QueueScheduleEvaluator.TryParseTime(StartTimeBox.Text, out _, out _))
        {
            System.Windows.MessageBox.Show(this, LocalizationManager.Get("Loc_Sched_InvalidTime", "Invalid HH:mm time."), "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (StopAtCheck.IsChecked == true && !QueueScheduleEvaluator.TryParseTime(StopTimeBox.Text, out _, out _))
        {
            System.Windows.MessageBox.Show(this, LocalizationManager.Get("Loc_Sched_InvalidTime", "Invalid HH:mm time."), "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (StartAtCheck.IsChecked == true && OneTimeRadio.IsChecked == true && !DateOnly.TryParse(StartDateBox.Text.Trim(), out _))
        {
            System.Windows.MessageBox.Show(this, "Enter a valid date (yyyy-MM-dd).", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        current.StartAtEnabled = StartAtCheck.IsChecked == true;
        current.StartTime = NormalizeTime(StartTimeBox.Text, "02:00");
        current.StartOnceOnDate = OneTimeRadio.IsChecked == true;
        current.StartDate = StartDateBox.Text.Trim();

        var days = new List<int>();
        if (DaySunCheck.IsChecked == true) days.Add((int)DayOfWeek.Sunday);
        if (DayMonCheck.IsChecked == true) days.Add((int)DayOfWeek.Monday);
        if (DayTueCheck.IsChecked == true) days.Add((int)DayOfWeek.Tuesday);
        if (DayWedCheck.IsChecked == true) days.Add((int)DayOfWeek.Wednesday);
        if (DayThuCheck.IsChecked == true) days.Add((int)DayOfWeek.Thursday);
        if (DayFriCheck.IsChecked == true) days.Add((int)DayOfWeek.Friday);
        if (DaySatCheck.IsChecked == true) days.Add((int)DayOfWeek.Saturday);
        current.RepeatDaysOfWeek = days;

        current.StopAtEnabled = StopAtCheck.IsChecked == true;
        current.StopTime = NormalizeTime(StopTimeBox.Text, "06:00");
        current.CompletionAction = PowerActionCombo.SelectedValue is CompletionPowerAction a ? a : CompletionPowerAction.None;
        current.ForcePowerAction = ForcePowerCheck.IsChecked == true;
        current.MaxConcurrentDownloads = ConcurrentCombo.SelectedItem is int c ? Math.Clamp(c, 1, 10) : 3;

        _manager.SaveQueue(current);
        return true;
    }

    private static string NormalizeTime(string raw, string fallback)
    {
        return QueueScheduleEvaluator.TryParseTime(raw, out int h, out int m)
            ? $"{h:D2}:{m:D2}"
            : fallback;
    }

    private void QueuesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _loading)
            return;

        if (QueuesListBox.SelectedItem is QueueEntry entry)
        {
            _selectedQueueName = entry.Queue.Name;
            LoadQueueToEditor(entry.Queue);
        }
    }

    private void ScheduleInput_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _loading)
            return;
        UpdateScheduleInputsEnabled();
    }

    private void NewQueueBtn_Click(object sender, RoutedEventArgs e)
    {
        string? name = ShowPromptDialog(
            LocalizationManager.Get("Loc_Sched_NewQueue", "New Queue"),
            LocalizationManager.Get("Loc_Sched_NewPrompt", "Enter new queue name:"));
        if (string.IsNullOrWhiteSpace(name))
            return;

        try
        {
            var created = _manager.CreateQueue(name);
            _selectedQueueName = created.Name;
            RefreshQueuesList();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteQueueBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_manager.DeleteQueue(_selectedQueueName))
        {
            _selectedQueueName = DownloadQueue.MainQueueName;
            RefreshQueuesList();
        }
    }

    private void StartNowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCurrentEditor())
            return;
        _manager.StartQueue(_selectedQueueName);
        RefreshQueuesList();
    }

    private async void StopQueueBtn_Click(object sender, RoutedEventArgs e)
    {
        await _manager.StopQueueAsync(_selectedQueueName);
        RefreshQueuesList();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (QueueFilesGrid.SelectedItem is QueueFileRow row)
        {
            _manager.MoveItemInQueue(_selectedQueueName, row.Id, -1);
            RefreshQueueFilesGrid();
        }
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (QueueFilesGrid.SelectedItem is QueueFileRow row)
        {
            _manager.MoveItemInQueue(_selectedQueueName, row.Id, +1);
            RefreshQueueFilesGrid();
        }
    }

    private void RemoveFromQueue_Click(object sender, RoutedEventArgs e)
    {
        if (QueueFilesGrid.SelectedItem is QueueFileRow row)
        {
            _manager.RemoveFromQueue(_selectedQueueName, row.Id);
            RefreshQueueFilesGrid();
        }
    }

    private void AddUrlList_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new BatchDownloadWindow(_manager, _selectedQueueName) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _selectedQueueName = dlg.SelectedQueueName;
            RefreshQueuesList();
        }
    }

    private void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentEditor();
    }

    private string? ShowPromptDialog(string title, string prompt)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 360,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Background = Background,
            Foreground = Foreground
        };
        WindowAppearanceHelper.ApplyWindowChrome(dlg, ThemeManager.IsDark);

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8) });
        var box = new System.Windows.Controls.TextBox { Height = 26, Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(box);

        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var ok = new System.Windows.Controls.Button
        {
            Content = LocalizationManager.Get("Loc_Btn_OK", "OK"),
            MinWidth = 80,
            Height = 25,
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        ok.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        ok.Click += (_, _) => dlg.DialogResult = true;
        var cancel = new System.Windows.Controls.Button
        {
            Content = LocalizationManager.Get("Loc_Btn_Cancel", "Cancel"),
            MinWidth = 80,
            Height = 25,
            IsCancel = true
        };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        root.Children.Add(btns);
        dlg.Content = root;

        dlg.Loaded += (_, _) => box.Focus();
        return dlg.ShowDialog() == true ? box.Text.Trim() : null;
    }
}