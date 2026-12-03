using System;
using System.Security;
using System.Windows;
using Microsoft.Win32;

namespace ArkPet.Windows;

public partial class App
{
    private bool _windowsDarkTheme;
    private ResourceDictionary? _nightInterfacePalette;

    private void ApplyInterfaceTheme(string theme)
    {
        bool night = theme == PetSettings.NightInterfaceTheme;
#pragma warning disable WPF0001 // Keep Fluent controls and window chrome in sync with the palette.
        ThemeMode = night ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        if (night)
        {
            _nightInterfacePalette ??= new ResourceDictionary
            {
                Source = new Uri("/ArkPet;component/Desktop/InterfaceNightPalette.xaml", UriKind.Relative)
            };
            Resources.MergedDictionaries.Add(_nightInterfacePalette);
        }
        else if (_nightInterfacePalette is not null)
        {
            Resources.MergedDictionaries.Remove(_nightInterfacePalette);
        }

        _tray?.RefreshTheme();
    }

    private void ObserveWindowsAppearance()
    {
        _windowsDarkTheme = ReadWindowsDarkTheme();
        SystemEvents.UserPreferenceChanged += WindowsAppearanceChanged;
    }

    private void WindowsAppearanceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_exiting)
            {
                return;
            }
            bool dark = ReadWindowsDarkTheme();
            if (dark != _windowsDarkTheme)
            {
                _windowsDarkTheme = dark;
                foreach (PetEntry pet in _pets)
                {
                    pet.Window.SetWindowsDarkTheme(dark);
                }
            }
        });
    }

    private static bool ReadWindowsDarkTheme()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int value && value == 0;
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
