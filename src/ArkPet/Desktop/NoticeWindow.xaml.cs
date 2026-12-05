using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace ArkPet.Windows.Desktop;

internal partial class NoticeWindow : Window
{
    private Uri? _releasePage;
    private Func<Task>? _update;

    internal NoticeWindow(string heading, string message, Window? owner = null, bool automatic = false)
    {
        InitializeComponent();
        Title = $"ArkPet · {heading}";
        Heading.Text = heading;
        SetMessage(message);
        ShowActivated = !automatic;
        if (owner is not null)
        {
            Owner = owner;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
    }

    internal void SetMessage(string message) => Message.Text = message;

    internal async Task ShowUpdateAsync(GitHubReleaseNotes notes, string actionLabel, Func<Task>? update,
        CancellationToken token)
    {
        _releasePage = notes.Page;
        _update = update;
        NotesPanel.Visibility = Visibility.Visible;
        ReleaseNotes.Text = "正在讀取 GitHub 更新說明…";
        ReleasePageButton.Visibility = Visibility.Visible;
        if (update is not null)
        {
            CloseButton.Content = "稍後再說";
            UpdateButton.Content = actionLabel;
            UpdateButton.Visibility = Visibility.Visible;
        }

        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token);
        EventHandler cancel = (_, _) => pending.Cancel();
        Closed += cancel;
        try
        {
            Show();
            string? body = await GitHubReleaseSource.LoadReleaseNotesAsync(notes, pending.Token);
            if (!pending.IsCancellationRequested)
            {
                ReleaseNotes.Text = string.IsNullOrWhiteSpace(body) ? "暫時沒有可顯示的更新說明，可到 GitHub 查看。" : body.Trim();
            }
        }
        finally
        {
            Closed -= cancel;
        }
    }

    private void OpenReleasePage(object sender, RoutedEventArgs e)
    {
        if (_releasePage is { } page)
        {
            try
            {
                Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Win32Exception)
            {
                Message.Text = "無法開啟瀏覽器。";
            }
        }
    }

    private async void UpdateClick(object sender, RoutedEventArgs e)
    {
        Close();
        if (_update is { } update)
        {
            await update();
        }
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void NoticeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
