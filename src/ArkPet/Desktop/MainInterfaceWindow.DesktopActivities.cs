using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArkPet.Windows.Media;
using static ArkPet.Windows.App;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Desktop;

internal partial class MainInterfaceWindow
{
    private readonly Dictionary<PetEntry, RaceChoice> _raceChoices = [];
    private readonly DispatcherTimer _raceSetupTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(250)
    };
    private double _raceDisplayScale = 1;
    private bool IsRaceSetupActive => !_closed && RaceSetup.IsVisible && WindowState != WindowState.Minimized;

    private void InitializeRaceSetup()
    {
        // Landing and reaction completion can change eligibility without a desktop state notification.
        _raceSetupTimer.Tick += (_, _) => RefreshRaceEntrants();
        RaceSetup.IsVisibleChanged += (_, _) => UpdateRaceSetupPolling();
        StateChanged += (_, _) => UpdateRaceSetupPolling();
    }

    private void UpdateRaceSetupPolling()
    {
        if (IsRaceSetupActive)
        {
            RefreshRaceEntrants();
            _raceSetupTimer.Start();
        }
        else
        {
            _raceSetupTimer.Stop();
        }
    }

    internal void RefreshFurnitureControls()
    {
        DesktopScreenChoice[] screens = DesktopScreens();
        var furniture = _app.Settings.Furniture;
        FurnitureCount.Text = $"已放置 {furniture.Length}／{PetSettings.MaxFurnitureCount} 件";
        ClearFurnitureButton.Visibility = ShowWhen(furniture.Length > 0);
        EmptyFurnitureText.Visibility = ShowWhen(furniture.Length == 0);

        FurnitureLibrary library = _app.FurnitureLibrary;
        FurnitureRow[] rows = furniture.Select(item =>
        {
            FurnitureDefinition? def = library.Find(item.FurnitureId);
            string name = def?.Name ?? item.FurnitureId;
            string themeName = def is not null ? library.ThemeName(def) : "未知系列";
            string interaction = def?.InteractionLabel ?? string.Empty;
            string display = screens.FirstOrDefault(choice => choice.Screen.DeviceName == item.Position.Display)?.Name
                ?? "主螢幕（原螢幕未連接）";
            var parts = new List<string> { themeName };
            if (interaction.Length > 0)
            {
                parts.Add(interaction);
            }
            parts.Add($"{display} ({item.Position.X:P0}, {item.Position.Y:P0})");
            if (item.ScalePercent != 100)
            {
                parts.Add($"{item.ScalePercent}%");
            }
            if (item.Flipped)
            {
                parts.Add("已翻轉");
            }
            var row = new FurnitureRow(item, name, string.Join(" · ", parts));
            if (def is not null)
            {
                LoadFurnitureRowThumbnailAsync(row, library, def);
            }
            return row;
        }).ToArray();

        FurnitureList.ItemsSource = rows;
    }

    private async void LoadFurnitureRowThumbnailAsync(FurnitureRow row, FurnitureLibrary library, FurnitureDefinition def)
    {
        BitmapSource? thumb = await library.LoadItemThumbnailAsync(def, 96);
        if (!_closed && thumb is not null)
        {
            row.Thumbnail = thumb;
        }
    }

    private void OpenFurniturePickerClick(object sender, RoutedEventArgs e) => _app.OpenFurniturePicker();

    private void ClearAllFurnitureClick(object sender, RoutedEventArgs e) => _app.ClearAllFurniture();

    private void FlipFurnitureClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is FurnitureRow row)
        {
            _app.ToggleFurnitureFlip(row.Item);
        }
    }

    private void RemoveFurnitureClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is FurnitureRow row)
        {
            _app.RemoveFurniture(row.Item);
        }
    }

    private void ChaseClick(object sender, RoutedEventArgs e) =>
        _app.ToggleChase(Enum.Parse<TreatKind>((string)((Button)sender).Tag));

    internal void SetChaseStatus(string status)
    {
        if (!_closed)
        {
            ChaseStatus.Text = status;
        }
    }

    private void OpenDesktopGames()
    {
        if (_app.IsChasing)
        {
            SetChaseStatus("逗貓棒追逐中，按 Esc 或再次點選以結束。");
        }
        RefreshRaceScreens();
    }

    private void RefreshRaceClick(object sender, RoutedEventArgs e) => RefreshRaceScreens();

    private void RefreshRaceScreens()
    {
        string? previous = (RaceScreen.SelectedItem as DesktopScreenChoice)?.Screen.DeviceName;
        DesktopScreenChoice[] choices = DesktopScreens();
        RaceScreen.ItemsSource = choices;
        RaceScreen.SelectedItem = choices.FirstOrDefault(choice => choice.Screen.DeviceName == (previous ?? Screen.PrimaryScreen?.DeviceName))
            ?? choices.FirstOrDefault();
    }

    private void RaceScreenChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RaceScreen.SelectedItem is not DesktopScreenChoice choice || RaceEntrants is null)
        {
            return;
        }
        _raceDisplayScale = DesktopRaceTrack.DisplayScale(choice.Screen.WorkingArea);
        RefreshRaceEntrants();
    }

    private void RefreshRaceEntrants()
    {
        if (!IsRaceSetupActive || _app.IsRacing ||
            RaceScreen.SelectedItem is not DesktopScreenChoice choice)
        {
            return;
        }

        PetEntry[] pets = _app.Pets.ToArray();
        foreach (PetEntry removed in _raceChoices.Keys.Except(pets).ToArray())
        {
            _raceChoices.Remove(removed);
        }

        string display = choice.Screen.DeviceName;
        var eligible = new List<RaceChoice>();
        if (_app.CanPlayDesktopGames)
        {
            foreach (PetEntry pet in pets.Where(pet => pet.Window.CanRaceOn(display)))
            {
                string name = $"小人 {pet.Slot + 1} · {pet.Session.Pack?.DisplayName}";
                if (!_raceChoices.TryGetValue(pet, out RaceChoice? row) || row.Name != name)
                {
                    row = row is null ? new RaceChoice(pet, name) : row with { Name = name };
                    _raceChoices[pet] = row;
                }
                eligible.Add(row);
            }
        }

        if (RaceEntrants.ItemsSource is not RaceChoice[] current || !current.SequenceEqual(eligible))
        {
            RaceEntrants.ItemsSource = eligible.ToArray();
        }
        UpdateRaceCapacity();
    }

    private void RaceEntrantChanged(object sender, RoutedEventArgs e) => UpdateRaceCapacity();

    private void UpdateRaceCapacity()
    {
        if (RaceScreen.SelectedItem is not DesktopScreenChoice choice || RaceEntrants.ItemsSource is not RaceChoice[] rows)
        {
            return;
        }
        var selected = rows.Where(row => row.Selected).Select(row => row.Pet).ToArray();
        int capacity = rows.Length == 0 ? 0 : _app.RaceCapacity(choice.Screen, _raceDisplayScale, selected.Length == 0
            ? rows.Select(row => row.Pet) : selected);
        RaceCapacityText.Text = rows.Length == 0
            ? "這個螢幕目前沒有可參賽的小人。"
            : $"跑道容量 {capacity} · 已選 {selected.Length} · 至少兩隻";
        RaceStart.IsEnabled = selected.Length >= 2 && selected.Length <= capacity && !_app.IsRacing;
    }

    private void RaceStartClick(object sender, RoutedEventArgs e)
    {
        if (RaceScreen.SelectedItem is DesktopScreenChoice choice && RaceEntrants.ItemsSource is RaceChoice[] rows)
        {
            string? error = _app.StartRace(choice.Screen, rows.Where(row => row.Selected)
                .Select(row => (row.Pet, Label: string.IsNullOrWhiteSpace(row.Label) ? row.Name : $"{row.Name} · {row.Label.Trim()}"))
                .ToArray());
            if (error is not null)
            {
                SetRaceStatus(error);
                RefreshRaceEntrants();
            }
        }
    }

    private void RaceCancelClick(object sender, RoutedEventArgs e) => _app.FinishRace();

    internal void SetRaceStatus(string status)
    {
        if (_closed || RaceStatus.Text == status)
        {
            return;
        }
        RaceStatus.Text = status;
        RaceSetup.Visibility = ShowWhen(!_app.IsRacing);
        RaceCancel.Visibility = ShowWhen(_app.IsRacing);
    }

    private static DesktopScreenChoice[] DesktopScreens() => Screen.AllScreens
        .Select((screen, index) => new DesktopScreenChoice(screen, $"螢幕 {index + 1}{(screen.Primary ? "（主螢幕）" : "")}")).ToArray();

    private sealed record DesktopScreenChoice(Screen Screen, string Name);

    private sealed class FurnitureRow(DesktopFurniture item, string name, string details) : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal DesktopFurniture Item { get; } = item;
        public string Name { get; } = name;
        public string Details { get; } = details;

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }
    }

    private sealed record RaceChoice(PetEntry Pet, string Name)
    {
        public bool Selected { get; set; } = true;
        public string Label { get; set; } = string.Empty;
    }
}
