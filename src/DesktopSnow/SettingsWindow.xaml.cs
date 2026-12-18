using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MessageBox = System.Windows.MessageBox;

namespace DesktopSnow;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _store;
    private readonly DispatcherTimer _saveTimer;
    private SnowfallSettings _settings;
    private bool _initializing;

    internal SettingsWindow(SnowfallSettings settings, SettingsStore store)
    {
        InitializeComponent();
        _store = store;
        _settings = settings.Copy();
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveSettings();
        };

        RestoreSettings(settings);
        PresetCombo.SelectedIndex = -1;
        PresetCombo.SelectionChanged += OnPresetChanged;
        IntensitySlider.ValueChanged += OnSliderChanged;
        SizeSlider.ValueChanged += OnSliderChanged;
        SpeedSlider.ValueChanged += OnSliderChanged;
        WindSlider.ValueChanged += OnSliderChanged;
        OpacitySlider.ValueChanged += OnSliderChanged;
        AccumulationSlider.ValueChanged += OnSliderChanged;
        MeltingSlider.ValueChanged += OnSliderChanged;
        WindowSnowCheckBox.Checked += OnCheckBoxChanged;
        WindowSnowCheckBox.Unchecked += OnCheckBoxChanged;
        BottomSnowCheckBox.Checked += OnCheckBoxChanged;
        BottomSnowCheckBox.Unchecked += OnCheckBoxChanged;
        StartupCheckBox.Checked += OnCheckBoxChanged;
        StartupCheckBox.Unchecked += OnCheckBoxChanged;
        Closing += (_, _) =>
        {
            _saveTimer.Stop();
            SaveSettings();
        };
    }

    internal event Action<SnowfallSettings>? SettingsChanged;

    internal void RestoreSettings(SnowfallSettings settings)
    {
        _initializing = true;
        _settings = settings.Copy();
        IntensitySlider.Value = _settings.Intensity;
        SizeSlider.Value = _settings.FlakeSize;
        SpeedSlider.Value = _settings.FallingSpeed;
        WindSlider.Value = _settings.WindStrength;
        OpacitySlider.Value = _settings.SnowOpacity;
        AccumulationSlider.Value = _settings.AccumulationAmount;
        MeltingSlider.Value = _settings.MeltingSpeed;
        WindowSnowCheckBox.IsChecked = _settings.WindowAccumulation;
        BottomSnowCheckBox.IsChecked = _settings.BottomAccumulation;
        StartupCheckBox.IsChecked = _settings.StartWithWindows;
        UpdateValueLabels();
        _initializing = false;
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || PresetCombo.SelectedIndex < 0)
        {
            return;
        }

        var preset = (SnowPreset)PresetCombo.SelectedIndex;
        var settings = SnowfallSettings.CreatePreset(preset);
        settings.StartWithWindows = _settings.StartWithWindows;
        settings.WindowAccumulation = _settings.WindowAccumulation;
        settings.BottomAccumulation = _settings.BottomAccumulation;
        RestoreSettings(settings);
        PublishChanges();
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_initializing)
        {
            PresetCombo.SelectedIndex = -1;
            PublishChanges();
        }
    }

    private void OnCheckBoxChanged(object sender, RoutedEventArgs e)
    {
        if (!_initializing)
        {
            PresetCombo.SelectedIndex = -1;
            PublishChanges();
        }
    }

    private void PublishChanges()
    {
        _settings.Intensity = IntensitySlider.Value;
        _settings.FlakeSize = SizeSlider.Value;
        _settings.FallingSpeed = SpeedSlider.Value;
        _settings.WindStrength = WindSlider.Value;
        _settings.SnowOpacity = OpacitySlider.Value;
        _settings.AccumulationAmount = AccumulationSlider.Value;
        _settings.MeltingSpeed = MeltingSlider.Value;
        _settings.WindowAccumulation = WindowSnowCheckBox.IsChecked == true;
        _settings.BottomAccumulation = BottomSnowCheckBox.IsChecked == true;
        _settings.StartWithWindows = StartupCheckBox.IsChecked == true;
        _settings.ClampValues();
        UpdateValueLabels();
        SettingsChanged?.Invoke(_settings.Copy());
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void UpdateValueLabels()
    {
        IntensityValue.Text = $"{IntensitySlider.Value:0.0}×";
        SizeValue.Text = $"{SizeSlider.Value:0.0}×";
        SpeedValue.Text = $"{SpeedSlider.Value:0.0}×";
        WindValue.Text = $"{WindSlider.Value:0.0}";
        OpacityValue.Text = $"{OpacitySlider.Value:P0}";
        AccumulationValue.Text = $"{AccumulationSlider.Value:P0}";
        MeltingValue.Text = $"{MeltingSlider.Value:0.0}×";
    }

    private void SaveSettings()
    {
        try
        {
            _store.Save(_settings);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                $"Could not save Desktop Snow settings.\n\n{exception.Message}",
                "Desktop Snow",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
