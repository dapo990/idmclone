using System.Windows;
using System.Windows.Threading;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Models;

namespace IdmClone.App.Views;

public partial class PowerActionCountdownWindow : Window
{
    private readonly string _actionLabel;
    private readonly int _totalSeconds;
    private int _remainingSeconds;
    private readonly DispatcherTimer _timer;

    public CompletionPowerAction Action { get; }
    public bool Confirmed { get; private set; }

    public PowerActionCountdownWindow(CompletionPowerAction action, string actionLabel, int countdownSeconds = 30)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);

        Action = action;
        _actionLabel = actionLabel;
        _totalSeconds = Math.Max(1, countdownSeconds);
        _remainingSeconds = _totalSeconds;

        UpdateUi();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _remainingSeconds--;
            if (_remainingSeconds <= 0)
            {
                _timer.Stop();
                Confirmed = true;
                DialogResult = true;
                Close();
                return;
            }
            UpdateUi();
        };
        _timer.Start();

        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateUi()
    {
        CountdownMessageText.Text = LocalizationManager.Format("Loc_Power_CountdownMsg", _actionLabel, _remainingSeconds);
        CountdownProgressBar.Value = Math.Clamp((double)_remainingSeconds / _totalSeconds * 100.0, 0.0, 100.0);
    }

    private void ExecuteNowBtn_Click(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        _timer.Stop();
        DialogResult = true;
        Close();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        _timer.Stop();
        DialogResult = false;
        Close();
    }
}