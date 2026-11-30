using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static ArkPet.Windows.App;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Desktop;

internal partial class MainInterfaceWindow
{
    private double _raceDisplayScale = 1;
    private void RefreshFurnitureControls()
    {
        string? previous = (FurnitureScreen.SelectedItem as DesktopScreenChoice)?.Screen.DeviceName;
        DesktopScreenChoice[] screens = DesktopScreens();
        string? primary = Screen.PrimaryScreen?.DeviceName;
        if (FurnitureScreen.ItemsSource is not DesktopScreenChoice[] current ||
            !current.Select(choice => choice.Screen.DeviceName).SequenceEqual(screens.Select(choice => choice.Screen.DeviceName)))
        {
            FurnitureScreen.ItemsSource = screens;
            FurnitureScreen.SelectedItem = screens.FirstOrDefault(choice => choice.Screen.DeviceName == (previous ?? primary))
                ?? screens.FirstOrDefault();
        }
        var furniture = _app.Settings.Furniture;
        FurnitureControls.IsEnabled = furniture.Length < 2 && screens.Length > 0;
        FurnitureCount.Text = $"已放置 {furniture.Length}／2 件";
        FurnitureList.ItemsSource = furniture.Select(item =>
        {
            string display = screens.FirstOrDefault(choice => choice.Screen.DeviceName == item.Position.Display)?.Name
                ?? "主螢幕（原螢幕未連接）";
            string position = item.Position.X < 0.33 ? "左下角" : item.Position.X > 0.67 ? "右下角" : "下方中央";
            return new FurnitureRow(item, $"{App.FurnitureName(item.Kind)} · {display} · {position}");
        }).ToArray();
    }

    private void AddFurnitureClick(object sender, RoutedEventArgs e)
    {
        if (FurnitureScreen.SelectedItem is DesktopScreenChoice display && FurnitureType.SelectedItem is ComboBoxItem kind)
        {
            double x = FurnitureSide.SelectedIndex switch { 0 => 0.12, 2 => 0.88, _ => 0.5 };
            _app.AddFurniture(Enum.Parse<FurnitureKind>((string)kind.Tag), display.Screen.DeviceName, x);
            RefreshFurnitureControls();
        }
    }

    private void RemoveFurnitureClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is FurnitureRow row)
        {
            _app.RemoveFurniture(row.Item);
            RefreshFurnitureControls();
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

    private void DesktopGamesExpanded(object sender, RoutedEventArgs e)
    {
        if (_app.IsChasing)
        {
            SetChaseStatus("逗貓棒追逐中，按 Esc 或再次點選以結束。");
        }
        RefreshRaceClick(sender, e);
    }

    private void RefreshRaceClick(object sender, RoutedEventArgs e)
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
        var previous = (RaceEntrants.ItemsSource as RaceChoice[] ?? []).ToDictionary(row => row.Pet);
        _raceDisplayScale = DesktopRaceTrack.DisplayScale(choice.Screen.WorkingArea);
        RaceEntrants.ItemsSource = _app.Pets.Where(pet => pet.Window.CanRaceOn(choice.Screen.DeviceName))
            .Select(pet => previous.GetValueOrDefault(pet) ?? new RaceChoice(pet)).ToArray();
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
        RaceCapacityText.Text = $"跑道容量 {capacity} · 已選 {selected.Length} · 至少兩隻";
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
        UpdateRaceCapacity();
    }

    private static DesktopScreenChoice[] DesktopScreens() => Screen.AllScreens
        .Select((screen, index) => new DesktopScreenChoice(screen, $"螢幕 {index + 1}{(screen.Primary ? "（主螢幕）" : "")}")).ToArray();

    private sealed record DesktopScreenChoice(Screen Screen, string Name);
    private sealed record FurnitureRow(DesktopFurniture Item, string Description);

    private sealed record RaceChoice(PetEntry Pet)
    {
        public string Name => $"小人 {Pet.Slot + 1} · {Pet.Session.Pack?.DisplayName}";
        public bool Selected { get; set; } = true;
        public string Label { get; set; } = string.Empty;
    }
}
