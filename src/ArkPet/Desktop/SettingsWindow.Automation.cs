using System.Windows;

namespace ArkPet.Windows.Desktop;

internal partial class SettingsWindow
{
    private static readonly AvoidanceOption[] AvoidanceOptions =
    [
        new(AvoidanceAction.Off, "關閉"),
        new(AvoidanceAction.Hide, "暫時隱藏"),
        new(AvoidanceAction.Focus, "專注"),
        new(AvoidanceAction.PassThrough, "滑鼠穿透")
    ];

    private void InitializeAutomationSettings(PetSettings settings)
    {
        FullScreenAvoidanceOptions.ItemsSource = AvoidanceOptions;
        FullScreenAvoidanceOptions.SelectedValue = settings.FullScreenAvoidance;
        MicrophoneAvoidanceOptions.ItemsSource = AvoidanceOptions;
        MicrophoneAvoidanceOptions.SelectedValue = settings.MicrophoneAvoidance;
        MusicRhythmCheckBox.IsChecked = settings.MusicRhythmEnabled;

        FullScreenAvoidanceOptions.SelectionChanged += ApplyAutomationSettings;
        MicrophoneAvoidanceOptions.SelectionChanged += ApplyAutomationSettings;
        MusicRhythmCheckBox.Click += ApplyAutomationSettings;
    }

    private void ApplyAutomationSettings(object sender, RoutedEventArgs e)
    {
        if (FullScreenAvoidanceOptions.SelectedValue is AvoidanceAction fullScreen &&
            MicrophoneAvoidanceOptions.SelectedValue is AvoidanceAction microphone)
        {
            Apply(_settings with
            {
                FullScreenAvoidance = fullScreen,
                MicrophoneAvoidance = microphone,
                MusicRhythmEnabled = MusicRhythmCheckBox.IsChecked == true
            });
        }
    }

    private sealed record AvoidanceOption(AvoidanceAction Action, string Label);
}
