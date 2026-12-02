using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ScamBluetooth.App.ViewModels;
using ScamBluetooth.Core.Models;
using Windows.Graphics;
using Windows.UI;

namespace ScamBluetooth.App.Views;

public sealed partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; } = new();
    private readonly DispatcherTimer _pollTimer;
    private bool _isPolling;
    private bool _isClosed;

    private static readonly SolidColorBrush SelectedCardBorder = new(Color.FromArgb(255, 37, 99, 235));
    private static readonly SolidColorBrush DefaultCardBorder = new(Color.FromArgb(255, 38, 48, 66));
    private static readonly SolidColorBrush SelectedCardBg = new(Color.FromArgb(255, 22, 38, 70));
    private static readonly SolidColorBrush DefaultCardBg = new(Color.FromArgb(255, 19, 24, 34));

    public MainWindow()
    {
        InitializeComponent();

        // Dark titlebar & comfortable default size
        try
        {
            AppWindow.Resize(new SizeInt32(1280, 840));
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var tb = AppWindow.TitleBar;
                tb.BackgroundColor = Color.FromArgb(255, 11, 14, 20);
                tb.ForegroundColor = Color.FromArgb(255, 241, 245, 249);
                tb.InactiveBackgroundColor = Color.FromArgb(255, 11, 14, 20);
                tb.ButtonBackgroundColor = Color.FromArgb(255, 11, 14, 20);
                tb.ButtonForegroundColor = Color.FromArgb(255, 203, 213, 225);
            }
        }
        catch
        {
            // Keep default window frame if AppWindow customization is unavailable
        }

        ViewModel.PeaksUpdated += (inL, inR, outL, outR) =>
        {
            if (_isClosed) return;
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_isClosed) return;
                InputMeter.UpdatePeaks(inL, inR);
                OutputMeter.UpdatePeaks(outL, outR);
            });
        };

        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ActiveMode))
            {
                UpdateModeCardHighlights();
            }
        };

        // Keep background audio running when user closes the GUI window
        Closed += OnWindowClosed;

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _pollTimer.Tick += OnPollTimerTick;
        _pollTimer.Start();

        UpdateModeCardHighlights();
        _ = PollOnceSafeAsync();
    }

    private async void OnPollTimerTick(object? sender, object e)
    {
        await PollOnceSafeAsync();
    }

    private async Task PollOnceSafeAsync()
    {
        if (_isClosed || _isPolling) return;
        _isPolling = true;
        try
        {
            await ViewModel.PollHostAsync();
        }
        catch
        {
            // PollHostAsync already reports disconnected state cleanly
        }
        finally
        {
            _isPolling = false;
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _pollTimer.Stop();
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string section)
        {
            ViewModel.ActiveNavSection = section;
            UpdateNavHighlights(section);
        }
    }

    private void UpdateNavHighlights(string active)
    {
        var buttons = new[] { NavDashboardBtn, NavDevicesBtn, NavVirtualBtn, NavSettingsBtn };
        foreach (var b in buttons)
        {
            bool isSelected = (b.Tag as string) == active;
            b.Background = isSelected
                ? (Brush)Application.Current.Resources["ScamAccentBlueMutedBrush"]
                : new SolidColorBrush(Colors.Transparent);
            b.BorderBrush = isSelected
                ? (Brush)Application.Current.Resources["ScamAccentBlueBrush"]
                : new SolidColorBrush(Colors.Transparent);
            b.BorderThickness = new Thickness(isSelected ? 1 : 0);
        }
    }

    private void UpdateModeCardHighlights()
    {
        var cards = new[] { ModeCard0, ModeCard1, ModeCard2 };
        int idx = (int)ViewModel.ActiveMode;
        for (int i = 0; i < cards.Length; i++)
        {
            bool selected = (i == idx);
            cards[i].BorderBrush = selected ? SelectedCardBorder : DefaultCardBorder;
            cards[i].Background = selected ? SelectedCardBg : DefaultCardBg;
        }
    }

    private async void OnModeSelectClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int idx))
        {
            await ViewModel.SwitchModeAsync((OperatingMode)idx);
        }
    }

    private async void OnToggleStreamClick(object sender, RoutedEventArgs e) =>
        await ViewModel.ToggleStreamAsync();

    private async void OnRefreshDevicesClick(object sender, RoutedEventArgs e) =>
        await ViewModel.RefreshDevicesAsync();

    private async void OnVirtualSpeakerToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts)
        {
            await ViewModel.ToggleVirtualSpeakerAsync(ts.IsOn);
        }
    }

    private async void OnConnectA2dpClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string deviceId)
        {
            await ViewModel.ToggleA2dpByDeviceIdAsync(deviceId);
        }
    }

    private async void OnDisconnectA2dpClick(object sender, RoutedEventArgs e) =>
        await ViewModel.DisconnectVirtualSpeakerAsync();

    private async void OnRepairDriverClick(object sender, RoutedEventArgs e) =>
        await ViewModel.RunDriverSetupAsync();
}
