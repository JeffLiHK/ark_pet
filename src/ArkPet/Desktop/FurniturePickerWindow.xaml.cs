using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Desktop;

internal partial class FurniturePickerWindow : Window
{
    private readonly App _app;
    private readonly FurnitureLibrary _library;
    private readonly List<ThemeCardModel> _allThemeCards;
    private CancellationTokenSource _loadCts = new();
    private FurnitureTheme? _activeTheme;
    private FurnitureCardModel? _selectedCard;
    private bool _globalItemSearchMode;
    private bool _userPickedPosition;
    private bool _suppressPositionChange = true;
    private bool _suppressFilters = true;
    private double _savedThemeScrollOffset;
    private int _themeColumns = 4;
    private int _itemColumns = 4;
    private List<ThemeCardModel> _filteredThemes = [];
    private List<FurnitureCardModel> _filteredItems = [];

    internal FurniturePickerWindow(App app)
    {
        _app = app;
        _library = app.FurnitureLibrary;
        _allThemeCards = _library.Catalog.Themes.Select(BuildThemeCard).ToList();

        InitializeComponent();

        MissingPackBanner.Visibility = _library.HasImagePack ? Visibility.Collapsed : Visibility.Visible;

        BuildThemeTypeChips();
        RefreshScreens();
        RefreshPlacementState();

        _suppressPositionChange = false;
        _suppressFilters = false;
        ApplyThemeFilters();

        Closed += (_, _) =>
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
        };
    }

    internal void RefreshPlacementState()
    {
        int count = _app.Settings.Furniture.Length;
        string label = $"已放置 {count}／{PetSettings.MaxFurnitureCount} 件";
        PlacementCountText1.Text = label;
        PlacementCountText2.Text = label;

        bool canPlace = count < PetSettings.MaxFurnitureCount && _selectedCard is not null && ScreenPicker.Items.Count > 0;
        PlaceFurnitureButton.IsEnabled = canPlace;
        if (count >= PetSettings.MaxFurnitureCount)
        {
            PlacementStatusText.Text = $"已達桌面家具上限（{PetSettings.MaxFurnitureCount} 件）。請先移除部分家具再新增。";
        }
    }

    private ThemeCardModel BuildThemeCard(FurnitureTheme theme)
    {
        int sitCount = 0;
        int sleepCount = 0;
        foreach (string id in theme.FurnitureIds)
        {
            if (_library.Catalog.ItemsById.TryGetValue(id, out FurnitureDefinition? item))
            {
                if (item.Interaction == FurnitureInteractionMode.Sit)
                {
                    sitCount++;
                }
                else if (item.Interaction == FurnitureInteractionMode.Sleep)
                {
                    sleepCount++;
                }
            }
        }

        string capability = (sitCount, sleepCount) switch
        {
            (> 0, > 0) => $"含 {sitCount} 可坐 · {sleepCount} 可睡",
            (> 0, 0) => $"含 {sitCount} 可坐",
            (0, > 0) => $"含 {sleepCount} 可睡",
            _ => "裝飾擺設系列"
        };

        return new ThemeCardModel(theme, capability);
    }

    private void BuildThemeTypeChips()
    {
        _suppressFilters = true;
        try
        {
            var counts = _library.Catalog.Themes.GroupBy(t => t.ThemeType).ToDictionary(g => g.Key, g => g.Count());
            var chips = new List<FilterChip>
            {
                new("all", $"全部 {_library.Catalog.Themes.Count}")
            };
            FurnitureThemeType[] order =
            [
                FurnitureThemeType.Normal,
                FurnitureThemeType.Event,
                FurnitureThemeType.Lucky,
                FurnitureThemeType.Linkage,
                FurnitureThemeType.Initial,
                FurnitureThemeType.Standalone
            ];
            foreach (FurnitureThemeType type in order)
            {
                if (counts.TryGetValue(type, out int count) && count > 0)
                {
                    chips.Add(new FilterChip(type.ToString(), $"{FurnitureCatalog.ThemeTypeLabel(type)} {count}"));
                }
            }
            ThemeTypeFilterList.ItemsSource = chips;
            ThemeTypeFilterList.SelectedIndex = 0;
        }
        finally
        {
            _suppressFilters = false;
        }
    }

    private void BuildCategoryChips(IReadOnlyList<FurnitureDefinition> items)
    {
        _suppressFilters = true;
        try
        {
            var counts = items.GroupBy(i => i.FilterGroupId).ToDictionary(g => g.Key, g => g.Count());
            var chips = new List<FilterChip> { new("all", $"全部 {items.Count}") };
            string[] order = ["sit", "sleep", "table", "cabinet", "deco", "wall", "lamp", "carpet", "ceiling", "surface"];
            foreach (string groupId in order)
            {
                if (counts.TryGetValue(groupId, out int count) && count > 0)
                {
                    chips.Add(new FilterChip(groupId, $"{FurnitureCatalog.FilterGroupLabel(groupId)} {count}"));
                }
            }
            CategoryFilterList.ItemsSource = chips;
            CategoryFilterList.SelectedIndex = 0;
        }
        finally
        {
            _suppressFilters = false;
        }
    }

    private void RefreshScreens()
    {
        string? previous = (ScreenPicker.SelectedItem as ScreenOption)?.Screen.DeviceName;
        ScreenOption[] screens = Screen.AllScreens
            .Select((screen, index) => new ScreenOption(screen, $"螢幕 {index + 1}{(screen.Primary ? "（主）" : "")}"))
            .ToArray();
        ScreenPicker.ItemsSource = screens;
        ScreenPicker.SelectedItem = screens.FirstOrDefault(s => s.Screen.DeviceName == (previous ?? Screen.PrimaryScreen?.DeviceName))
            ?? screens.FirstOrDefault();
    }

    private void GlobalSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressFilters)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(GlobalSearchBox.Text))
        {
            _globalItemSearchMode = false;
        }
        ApplyThemeFilters();
    }

    private void ClearGlobalSearchClick(object sender, RoutedEventArgs e)
    {
        GlobalSearchBox.Clear();
        GlobalSearchBox.Focus();
    }

    private void ThemeFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressFilters)
        {
            ApplyThemeFilters();
        }
    }

    private void ResetThemeFiltersClick(object sender, RoutedEventArgs e)
    {
        _suppressFilters = true;
        try
        {
            GlobalSearchBox.Clear();
            ThemeTypeFilterList.SelectedIndex = 0;
            ThemeSortBox.SelectedIndex = 0;
            _globalItemSearchMode = false;
        }
        finally
        {
            _suppressFilters = false;
        }
        ApplyThemeFilters();
    }

    private void SwitchToThemeSearchMode(object sender, RoutedEventArgs e)
    {
        _globalItemSearchMode = false;
        ApplyThemeFilters();
    }

    private void SwitchToItemSearchMode(object sender, RoutedEventArgs e)
    {
        _globalItemSearchMode = true;
        ApplyThemeFilters();
    }

    private void ApplyThemeFilters()
    {
        string query = FurnitureLibrary.NormalizeSearchText(GlobalSearchBox.Text);
        string selectedType = ThemeTypeFilterList.SelectedValue as string ?? "all";
        int sortIndex = ThemeSortBox.SelectedIndex;

        bool hasFilter = query.Length > 0 || selectedType != "all" || sortIndex != 0;
        ResetThemeFiltersButton.IsEnabled = hasFilter;

        IEnumerable<ThemeCardModel> themes = _allThemeCards;
        if (selectedType != "all" && Enum.TryParse<FurnitureThemeType>(selectedType, out FurnitureThemeType targetType))
        {
            themes = themes.Where(card => card.Theme.ThemeType == targetType);
        }
        if (query.Length > 0)
        {
            themes = themes.Where(card => _library.MatchesTheme(card.Theme, query));
        }

        themes = sortIndex switch
        {
            1 => themes.OrderByDescending(card => card.Theme.FurnitureIds.Length).ThenBy(card => card.Theme.SortId),
            2 => themes.OrderBy(card => card.Theme.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => themes.OrderBy(card => card.Theme.SortId)
        };

        _filteredThemes = themes.ToList();
        int totalItemsInThemes = _filteredThemes.Sum(t => t.Theme.FurnitureIds.Length);
        ThemeSummaryText.Text = $"顯示 {_filteredThemes.Count} 個系列 · {totalItemsInThemes:N0} 件家具";

        if (query.Length > 0)
        {
            var matchingItems = _library.Catalog.Items
                .Where(item => _library.MatchesItem(item, query))
                .ToList();
            SearchModePanel.Visibility = Visibility.Visible;
            BrowseThemesModeButton.Content = $"按系列瀏覽 ({_filteredThemes.Count})";
            BrowseItemsModeButton.Content = $"直接顯示符合家具 ({matchingItems.Count})";
            BrowseThemesModeButton.Style = (Style)FindResource(_globalItemSearchMode ? "UiQuietButton" : "UiPrimaryButton");
            BrowseItemsModeButton.Style = (Style)FindResource(_globalItemSearchMode ? "UiPrimaryButton" : "UiQuietButton");

            if (_globalItemSearchMode)
            {
                ShowGlobalItemResults(matchingItems);
                return;
            }
        }
        else
        {
            SearchModePanel.Visibility = Visibility.Collapsed;
            _globalItemSearchMode = false;
        }

        if (_activeTheme is null)
        {
            ThemeRowsList.Visibility = Visibility.Visible;
            ItemRowsList.Visibility = Visibility.Collapsed;
            PlacementBar.Visibility = Visibility.Collapsed;
            RebuildThemeRows();
        }
    }

    private void ShowGlobalItemResults(List<FurnitureDefinition> items)
    {
        ThemeRowsList.Visibility = Visibility.Collapsed;
        ItemRowsList.Visibility = Visibility.Visible;
        PlacementBar.Visibility = Visibility.Visible;
        _filteredItems = items.Select(item => new FurnitureCardModel(item, _library.ThemeName(item), showThemeInSubtitle: true)).ToList();
        SelectFurnitureCard(_filteredItems.FirstOrDefault(), userInitiated: false);
        RebuildItemRows();
    }

    private void ThemeCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ThemeCardModel card })
        {
            EnterThemeDetail(card.Theme);
        }
    }

    private void EnterThemeDetail(FurnitureTheme theme)
    {
        _savedThemeScrollOffset = GetVerticalOffset(ThemeRowsList);
        _activeTheme = theme;
        _userPickedPosition = false;
        ResetLoadCancellation();

        ThemeHeaderPanel.Visibility = Visibility.Collapsed;
        DetailHeaderPanel.Visibility = Visibility.Visible;
        ThemeRowsList.Visibility = Visibility.Collapsed;
        ItemRowsList.Visibility = Visibility.Visible;
        PlacementBar.Visibility = Visibility.Visible;

        DetailThemeName.Text = theme.Name;
        DetailThemeType.Text = theme.ThemeTypeLabel;
        DetailThemeDescription.Text = theme.Description;
        DetailSearchPlaceholder.Text = $"在「{theme.Name}」內搜尋家具…";
        DetailThemeCover.Source = null;
        LoadDetailThemeCoverAsync(theme.Id);

        _suppressFilters = true;
        try
        {
            DetailSearchBox.Clear();
        }
        finally
        {
            _suppressFilters = false;
        }

        List<FurnitureDefinition> themeItems = ResolveThemeItems(theme);
        BuildCategoryChips(themeItems);
        ApplyDetailFilters();
        ScrollToTop(ItemRowsList);
    }

    private async void LoadDetailThemeCoverAsync(string themeId)
    {
        CancellationToken token = _loadCts.Token;
        BitmapSource? cover = await _library.LoadThemeCoverAsync(themeId, token);
        if (!token.IsCancellationRequested && _activeTheme?.Id == themeId)
        {
            DetailThemeCover.Source = cover;
        }
    }

    private void BackToThemesClick(object sender, RoutedEventArgs e)
    {
        if (_activeTheme is null)
        {
            return;
        }
        _activeTheme = null;
        ResetLoadCancellation();

        DetailHeaderPanel.Visibility = Visibility.Collapsed;
        ThemeHeaderPanel.Visibility = Visibility.Visible;
        ApplyThemeFilters();
        Dispatcher.BeginInvoke(() => SetVerticalOffset(ThemeRowsList, _savedThemeScrollOffset));
    }

    private void DetailFilterChanged(object sender, EventArgs e)
    {
        if (!_suppressFilters && _activeTheme is not null)
        {
            ApplyDetailFilters();
        }
    }

    private void ClearDetailSearchClick(object sender, RoutedEventArgs e)
    {
        DetailSearchBox.Clear();
        DetailSearchBox.Focus();
    }

    private List<FurnitureDefinition> ResolveThemeItems(FurnitureTheme theme)
    {
        var items = new List<FurnitureDefinition>(theme.FurnitureIds.Length);
        foreach (string id in theme.FurnitureIds)
        {
            if (_library.Catalog.ItemsById.TryGetValue(id, out FurnitureDefinition? def))
            {
                items.Add(def);
            }
        }
        return items;
    }

    private void ApplyDetailFilters()
    {
        if (_activeTheme is null)
        {
            return;
        }
        string query = FurnitureLibrary.NormalizeSearchText(DetailSearchBox.Text);
        string groupId = CategoryFilterList.SelectedValue as string ?? "all";

        IEnumerable<FurnitureDefinition> items = ResolveThemeItems(_activeTheme);
        if (groupId != "all")
        {
            items = items.Where(i => i.FilterGroupId == groupId);
        }
        if (query.Length > 0)
        {
            items = items.Where(i => _library.MatchesItem(i, query));
        }

        _filteredItems = items.Select(i => new FurnitureCardModel(i, _activeTheme.Name, showThemeInSubtitle: false)).ToList();
        SelectFurnitureCard(_filteredItems.FirstOrDefault(), userInitiated: false);
        RebuildItemRows();
    }

    private void FurnitureCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FurnitureCardModel card })
        {
            SelectFurnitureCard(card, userInitiated: true);
        }
    }

    private void FurnitureCardDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FurnitureCardModel card })
        {
            SelectFurnitureCard(card, userInitiated: true);
            PlaceSelectedFurniture();
            e.Handled = true;
        }
    }

    private async void SelectFurnitureCard(FurnitureCardModel? card, bool userInitiated)
    {
        if (_selectedCard is not null)
        {
            _selectedCard.IsSelected = false;
        }
        _selectedCard = card;
        if (_selectedCard is not null)
        {
            _selectedCard.IsSelected = true;
        }

        if (card is null)
        {
            SelectedPreviewImage.Source = null;
            SelectedItemName.Text = "請選擇一件家具";
            SelectedItemBadgeBorder.Visibility = Visibility.Collapsed;
            SelectedItemMeta.Text = string.Empty;
            SelectedItemDescription.Text = string.Empty;
            PlaceFurnitureButton.IsEnabled = false;
            return;
        }

        FurnitureDefinition def = card.Definition;
        SelectedItemName.Text = def.Name;
        if (!string.IsNullOrEmpty(def.InteractionLabel))
        {
            SelectedItemBadgeText.Text = def.InteractionLabel;
            SelectedItemBadgeBorder.Visibility = Visibility.Visible;
        }
        else
        {
            SelectedItemBadgeBorder.Visibility = Visibility.Collapsed;
        }
        SelectedItemMeta.Text = $"{card.ThemeName} · {def.SubTypeName} · 佔地 {def.GridWidth}×{def.GridDepth}";
        SelectedItemDescription.Text = def.Description;

        if (!_userPickedPosition)
        {
            _suppressPositionChange = true;
            try
            {
                PositionPicker.SelectedIndex = def.SuggestedPlacementPresetIndex();
            }
            finally
            {
                _suppressPositionChange = false;
            }
        }

        RefreshPlacementState();

        if (card.Thumbnail is not null)
        {
            SelectedPreviewImage.Source = card.Thumbnail;
        }
        else
        {
            SelectedPreviewImage.Source = null;
            CancellationToken token = _loadCts.Token;
            BitmapSource? thumb = await _library.LoadItemThumbnailAsync(def, 128, token);
            if (!token.IsCancellationRequested && _selectedCard == card)
            {
                SelectedPreviewImage.Source = thumb;
            }
        }

        if (userInitiated && _app.Settings.Furniture.Length < PetSettings.MaxFurnitureCount)
        {
            PlacementStatusText.Text = string.Empty;
        }
    }

    private void PositionPickerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressPositionChange)
        {
            _userPickedPosition = true;
        }
    }

    private void PlaceFurnitureClick(object sender, RoutedEventArgs e) => PlaceSelectedFurniture();

    private void PlaceSelectedFurniture()
    {
        if (_selectedCard is null || ScreenPicker.SelectedItem is not ScreenOption screen)
        {
            return;
        }
        if (_app.Settings.Furniture.Length >= PetSettings.MaxFurnitureCount)
        {
            RefreshPlacementState();
            return;
        }

        (double x, double y) = PositionPicker.SelectedIndex switch
        {
            0 => (0.14, 1.0),
            1 => (0.50, 1.0),
            2 => (0.86, 1.0),
            3 => (0.50, 0.55),
            4 => (0.50, 0.18),
            _ => (0.50, 1.0)
        };

        int scale = 100;
        if (ScalePicker.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int parsed))
        {
            scale = parsed;
        }

        if (_app.AddFurniture(_selectedCard.Definition.Id, screen.Screen.DeviceName, x, y, scale))
        {
            PlacementStatusText.Text = $"已將「{_selectedCard.Definition.Name}」放置到{screen.Name}，可在桌面自由拖曳或右鍵調整。";
            RefreshPlacementState();
        }
    }

    private void OpenResourcesClick(object sender, RoutedEventArgs e) => _app.OpenResources();

    private void GalleryHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        if (width <= 0)
        {
            return;
        }
        int nextThemeCols = Math.Clamp((int)(width / 230), 2, 5);
        int nextItemCols = Math.Clamp((int)(width / 172), 3, 7);
        if (nextThemeCols != _themeColumns)
        {
            _themeColumns = nextThemeCols;
            if (ThemeRowsList.Visibility == Visibility.Visible)
            {
                RebuildThemeRows();
            }
        }
        if (nextItemCols != _itemColumns)
        {
            _itemColumns = nextItemCols;
            if (ItemRowsList.Visibility == Visibility.Visible)
            {
                RebuildItemRows();
            }
        }
    }

    private void RebuildThemeRows()
    {
        var rows = ChunkCards(_filteredThemes, _themeColumns);
        ThemeRowsList.ItemsSource = rows;
        EmptyStateCard.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = "沒有符合條件的主題系列。";
    }

    private void RebuildItemRows()
    {
        var rows = ChunkCards(_filteredItems, _itemColumns);
        ItemRowsList.ItemsSource = rows;
        EmptyStateCard.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = "沒有符合條件的家具。";
    }

    private static List<CardRow<T>> ChunkCards<T>(List<T> items, int columns)
    {
        int colCount = Math.Max(1, columns);
        var rows = new List<CardRow<T>>((items.Count + colCount - 1) / colCount);
        for (int index = 0; index < items.Count; index += colCount)
        {
            int count = Math.Min(colCount, items.Count - index);
            rows.Add(new CardRow<T>(colCount, items.GetRange(index, count)));
        }
        return rows;
    }

    private async void ThemeCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ThemeCardModel card } || card.Theme.IsStandalone ||
            card.Cover is not null || card.CoverRequest is { IsCancellationRequested: false })
        {
            return;
        }
        CancellationToken token = _loadCts.Token;
        card.CoverRequest = token;
        BitmapSource? cover = await _library.LoadThemeCoverAsync(card.Theme.Id, token);
        if (!token.IsCancellationRequested && cover is not null)
        {
            card.Cover = cover;
        }
    }

    private async void FurnitureCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FurnitureCardModel card } ||
            card.Thumbnail is not null || card.ThumbnailRequest is { IsCancellationRequested: false })
        {
            return;
        }
        CancellationToken token = _loadCts.Token;
        card.ThumbnailRequest = token;
        BitmapSource? thumb = await _library.LoadItemThumbnailAsync(card.Definition, 128, token);
        if (!token.IsCancellationRequested && thumb is not null)
        {
            card.Thumbnail = thumb;
            if (_selectedCard == card && SelectedPreviewImage.Source is null)
            {
                SelectedPreviewImage.Source = thumb;
            }
        }
    }

    private void HandleShortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            TextBox box = _activeTheme is not null ? DetailSearchBox : GlobalSearchBox;
            box.Focus();
            box.SelectAll();
            e.Handled = true;
        }
        else if ((e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) ||
                 (e.Key == Key.Escape && _activeTheme is not null))
        {
            BackToThemesClick(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _activeTheme is null)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ItemRowsList.Visibility == Visibility.Visible &&
                 Keyboard.FocusedElement is not TextBox and not ComboBox and not ComboBoxItem)
        {
            if (PlaceFurnitureButton.IsEnabled)
            {
                PlaceSelectedFurniture();
                e.Handled = true;
            }
        }
    }

    private void ResetLoadCancellation()
    {
        _loadCts.Cancel();
        _loadCts.Dispose();
        _loadCts = new CancellationTokenSource();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, index)) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private static double GetVerticalOffset(DependencyObject list) =>
        FindScrollViewer(list)?.VerticalOffset ?? 0;

    private static void SetVerticalOffset(DependencyObject list, double offset) =>
        FindScrollViewer(list)?.ScrollToVerticalOffset(offset);

    private static void ScrollToTop(DependencyObject list) =>
        FindScrollViewer(list)?.ScrollToTop();

    private sealed record FilterChip(string Id, string Label);
    private sealed record ScreenOption(Screen Screen, string Name);
    private sealed record CardRow<T>(int Columns, List<T> Cards);

    private sealed class ThemeCardModel(FurnitureTheme theme, string capabilitySummary) : INotifyPropertyChanged
    {
        private BitmapSource? _cover;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal FurnitureTheme Theme { get; } = theme;
        internal CancellationToken? CoverRequest { get; set; }
        public string Name => Theme.Name;
        public string Description => Theme.Description;
        public string TypeLabel => Theme.ThemeTypeLabel;
        public string CountLabel => $"{Theme.FurnitureIds.Length} 件";
        public string CapabilitySummary { get; } = capabilitySummary;
        public string FallbackLabel => Theme.IsStandalone ? "散件與紀念家具" : Theme.Name;
        public string AccessibleName => $"{Theme.Name}，{TypeLabel}，{Theme.FurnitureIds.Length} 件，{CapabilitySummary}";

        public BitmapSource? Cover
        {
            get => _cover;
            set
            {
                _cover = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cover)));
            }
        }
    }

    private sealed class FurnitureCardModel : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        private bool _isSelected;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal FurnitureDefinition Definition { get; }
        internal string ThemeName { get; }
        internal CancellationToken? ThumbnailRequest { get; set; }

        internal FurnitureCardModel(FurnitureDefinition definition, string themeName, bool showThemeInSubtitle)
        {
            Definition = definition;
            ThemeName = themeName;
            Subtitle = showThemeInSubtitle
                ? $"{themeName} · {definition.SubTypeName}"
                : $"{definition.SubTypeName} · {definition.GridWidth}×{definition.GridDepth}";
            Badge = !string.IsNullOrEmpty(definition.InteractionLabel)
                ? definition.InteractionLabel
                : definition.Type is FurnitureCategoryType.WallDeco or FurnitureCategoryType.WallLamp or
                    FurnitureCategoryType.Ceiling or FurnitureCategoryType.CeilingLamp or
                    FurnitureCategoryType.Wallpaper or FurnitureCategoryType.Floor
                    ? FurnitureCatalog.CategoryLabel(definition.Type)
                    : string.Empty;
        }

        public string Name => Definition.Name;
        public string Subtitle { get; }
        public string Badge { get; }
        public string AccessibleName => $"{Definition.Name}，{Subtitle}{(Badge.Length > 0 ? $"，{Badge}" : "")}";

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }
    }
}
