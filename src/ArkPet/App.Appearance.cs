using System;
using System.Security;
using Microsoft.Win32;

namespace ArkPet.Windows;

public partial class App
{
    private bool _windowsDarkTheme;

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
