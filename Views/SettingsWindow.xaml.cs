using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using AuraDock.Models;
using AuraDock.Services;

namespace AuraDock.Views;

public partial class SettingsWindow : Window
{
    private readonly DockSettings _settings;
    private readonly DockConfigStore _configStore;
    private readonly Action _onChanged;
    private bool _loading = true;

    public SettingsWindow(DockSettings settings, DockConfigStore configStore, Action onChanged)
    {
        _settings = settings;
        _configStore = configStore;
        _onChanged = onChanged;
        InitializeComponent();
        LoadValues();
    }

    private void LoadValues()
    {
        _loading = true;

        SelectComboByTag(ThemeCombo, _settings.ThemeMode.ToString());
        OpacitySlider.Value = _settings.Opacity;
        RadiusSlider.Value = _settings.CornerRadius;
        SizeSlider.Value = _settings.IconBaseSize;
        ScaleSlider.Value = _settings.MaxScale;
        SpacingSlider.Value = _settings.IconSpacing;
        MarginSlider.Value = _settings.EdgeMargin;

        TooltipsCheck.IsChecked = _settings.ShowTooltips;
        BounceCheck.IsChecked = _settings.BounceOnLaunch;
        AutoHideCheck.IsChecked = _settings.AutoHide;
        HideTaskbarCheck.IsChecked = _settings.HideNativeTaskbar;
        ShowRunningCheck.IsChecked = _settings.ShowRunningApps;
        PreviewThumbCheck.IsChecked = _settings.ShowPreviewThumbnail;
        AutoLaunchCheck.IsChecked = _settings.AutoLaunch;

        SelectComboByTag(EdgeCombo, _settings.Edge.ToString());
        SelectComboByTag(MonitorModeCombo, _settings.MonitorMode.ToString());

        MonitorListCombo.Items.Clear();
        foreach (var scr in System.Windows.Forms.Screen.AllScreens)
        {
            string label = scr.Primary ? $"{scr.DeviceName} (主屏)" : scr.DeviceName;
            MonitorListCombo.Items.Add(new ComboBoxItem { Content = label, Tag = scr.DeviceName });
        }
        if (!string.IsNullOrWhiteSpace(_settings.SpecificMonitorName))
        {
            SelectComboByTag(MonitorListCombo, _settings.SpecificMonitorName);
        }
        else if (MonitorListCombo.Items.Count > 0)
        {
            MonitorListCombo.SelectedIndex = 0;
        }

        SpecificMonitorRow.Visibility = _settings.MonitorMode == MonitorMode.Specific
            ? Visibility.Visible
            : Visibility.Collapsed;

        ConfigPathText.Text = _configStore.ConfigPath;
        UpdateValueLabels();
        _loading = false;
    }

    private void UpdateValueLabels()
    {
        OpacityVal.Text = $"{(int)Math.Round(OpacitySlider.Value * 100)}%";
        RadiusVal.Text = $"{(int)Math.Round(RadiusSlider.Value)}";
        SizeVal.Text = $"{(int)Math.Round(SizeSlider.Value)}";
        ScaleVal.Text = $"{ScaleSlider.Value:0.00}x";
        SpacingVal.Text = $"{(int)Math.Round(SpacingSlider.Value)}";
        MarginVal.Text = $"{(int)Math.Round(MarginSlider.Value)}";
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        UpdateValueLabels();
        ApplyAndNotify();
    }

    private void OnMonitorModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var modeTag = (MonitorModeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        SpecificMonitorRow.Visibility = modeTag == nameof(MonitorMode.Specific)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyAndNotify();
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyAndNotify();
    }

    private void ApplyAndNotify()
    {
        if (Enum.TryParse<DockThemeMode>((ThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var theme))
            _settings.ThemeMode = theme;
        if (Enum.TryParse<DockEdge>((EdgeCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var edge))
            _settings.Edge = edge;
        if (Enum.TryParse<MonitorMode>((MonitorModeCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var monMode))
            _settings.MonitorMode = monMode;

        _settings.SpecificMonitorName = (MonitorListCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        _settings.Opacity = Math.Round(OpacitySlider.Value, 2);
        _settings.CornerRadius = Math.Round(RadiusSlider.Value);
        _settings.IconBaseSize = Math.Round(SizeSlider.Value);
        _settings.MaxScale = Math.Round(ScaleSlider.Value, 2);
        _settings.IconSpacing = Math.Round(SpacingSlider.Value);
        _settings.EdgeMargin = Math.Round(MarginSlider.Value);

        _settings.ShowTooltips = TooltipsCheck.IsChecked == true;
        _settings.BounceOnLaunch = BounceCheck.IsChecked == true;
        _settings.AutoHide = AutoHideCheck.IsChecked == true;
        _settings.HideNativeTaskbar = HideTaskbarCheck.IsChecked == true;
        _settings.ShowRunningApps = ShowRunningCheck.IsChecked == true;
        _settings.ShowPreviewThumbnail = PreviewThumbCheck.IsChecked == true;
        _settings.AutoLaunch = AutoLaunchCheck.IsChecked == true;

        DockConfigStore.SetAutoLaunch(_settings.AutoLaunch);
        _onChanged();
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void OpenConfigDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_configStore.BaseDirectory}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
