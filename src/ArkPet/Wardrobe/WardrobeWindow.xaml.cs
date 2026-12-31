using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Desktop;
using ArkPet.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Wardrobe;

internal partial class WardrobeWindow : Window
{
    private const int CharactersPerPage = 48;
    private readonly PetSession? _session;
    private readonly Func<bool> _hardwareAccelerationEnabled;
    private readonly IReadOnlyList<CharacterPack> _installedPacks;
    private readonly Random _blindBoxRandom;
    private HashSet<string> _favoriteCharacterIds = new(StringComparer.OrdinalIgnoreCase);
    private CharacterChoice[] _characters = [];
    private CharacterChoice[] _matchingCharacters = [];
    private CharacterChoice[] _pageCharacters = [];
    private readonly CancellationTokenSource _loading = new();
    private readonly HashSet<(CharacterPack Pack, OutfitDefinition Outfit)> _failedWardrobeSelections = [];
    private readonly WardrobeReadiness _readiness = new((pack, outfit) => pack.IsOutfitReady(outfit));
    private CancellationTokenSource? _blindBoxRequest;
    private int _selectionRevision;
    private int _galleryPageIndex;
    private int _portraitRequest;
    private OutfitChoice[] _outfits = [];
    private Button? _lastCharacterButton;
    private OutfitChoice? _modelSelection;
    private int _modelCheck;
    private double _characterScrollOffset;
    private bool _resettingFilters;
    private bool _managingModel;
    private bool _charactersLoaded;
    private bool _favoritesChanged;

    public static readonly DependencyProperty GalleryColumnsProperty = DependencyProperty.Register(
        nameof(GalleryColumns), typeof(int), typeof(WardrobeWindow), new PropertyMetadata(1));

    public int GalleryColumns => (int)GetValue(GalleryColumnsProperty);
    public bool CanFavoriteCharacters => _session is not null;

    internal event Action<string>? CharacterFavoriteToggled;

    internal WardrobeWindow(PetSession? session, IReadOnlyList<CharacterPack> installedPacks,
        Func<bool> hardwareAccelerationEnabled, Random? blindBoxRandom = null)
    {
        _session = session;
        _hardwareAccelerationEnabled = hardwareAccelerationEnabled;
        _installedPacks = installedPacks;
        _blindBoxRandom = blindBoxRandom ?? Random.Shared;
        InitializeComponent();
        if (_session is not null)
        {
            StyleFilterPanel.Visibility = Visibility.Visible;
            StyleFilter.ItemsSource = WardrobeStyles.Options;
            StyleFilter.SelectedIndex = 0;
            BlindBoxActions.Visibility = Visibility.Visible;
        }
        ProfessionFilter.ItemsSource = WardrobeProfessions.Options;
        ProfessionFilter.SelectedIndex = 0;
        RarityFilter.ItemsSource = WardrobeRarities.Options;
        RarityFilter.SelectedIndex = 0;
        if (_session is not null)
        {
            _session.Changed += RefreshChoices;
            Activated += RefreshBlindBoxWhenActivated;
            UpdateBlindBoxActions();
        }
        else
        {
            Title = "ArkPet 模型影格";
            PageHeading.Text = "模型影格";
            SourceInitialized += (_, _) => WindowPlacement.CenterInWorkingArea(this);
        }
        Loaded += LoadCharacters;
    }

    internal void ShowNear(PetWindow pet)
    {
        IntPtr petHandle = new WindowInteropHelper(pet).EnsureHandle();
        Screen screen = Screen.FromHandle(petHandle);
        var work = NativeMethods.GetWorkingArea(screen.Bounds.Location) ?? screen.WorkingArea;
        double dpiScale = NativeMethods.GetDpiForWindow(petHandle) / 96d;
        MaxWidth = Math.Max(MinWidth, work.Width / dpiScale);
        MaxHeight = Math.Max(MinHeight, work.Height / dpiScale);

        IntPtr handle = new WindowInteropHelper(this).EnsureHandle();
        uint initialDpi = NativeMethods.GetDpiForWindow(handle);
        PlaceNear(pet, petHandle, handle, work);
        if (NativeMethods.GetDpiForWindow(handle) != initialDpi)
        {
            // A move to the pet's monitor can resize this window before it becomes visible.
            PlaceNear(pet, petHandle, handle, work);
        }

        Show();
    }

    private static void PlaceNear(PetWindow pet, IntPtr petHandle, IntPtr handle, System.Drawing.Rectangle work)
    {
        if (NativeMethods.GetWindowRect(handle, out var bounds) &&
            NativeMethods.GetWindowRect(petHandle, out var petBounds))
        {
            int gap = (int)Math.Round(12 * NativeMethods.GetDpiForWindow(petHandle) / 96d);
            int x = work.Left + (work.Width - bounds.Width) / 2;
            int y = work.Top + (work.Height - bounds.Height) / 2;
            if (pet.IsVisible)
            {
                x = petBounds.Left - gap - bounds.Width;
                if (x < work.Left)
                {
                    x = petBounds.Right + gap;
                }

                y = petBounds.Bottom - bounds.Height;
            }

            NativeMethods.MoveWindow(handle,
                Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - bounds.Width)),
                Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - bounds.Height)));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _loading.Cancel();
        _loading.Dispose();
        if (_session is not null)
        {
            _session.Changed -= RefreshChoices;
        }
        base.OnClosed(e);
    }

    private async void LoadCharacters(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadCharacters;
        CancellationToken token = _loading.Token;
        CharacterPack? activePack = _session?.Outfit is null ? null : _session.Pack;
        try
        {
            _characters = await Task.Run(() =>
            {
                var choices = new List<CharacterChoice>();
                if (activePack is not null)
                {
                    choices.Add(new(activePack));
                }
                foreach (var group in _installedPacks.Where(pack => _session is not null || pack.Models is not null)
                             .GroupBy(pack => pack.Id, StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    if (!StringComparer.OrdinalIgnoreCase.Equals(group.Key, activePack?.Id) &&
                        group.FirstOrDefault(pack => pack.Models is not null || pack.FindLoadableOutfit(token) is not null) is { } pack)
                    {
                        choices.Add(new(pack));
                    }
                }
                foreach (var group in choices.Where(choice => choice.Pack.UnitType is not null).GroupBy(choice => choice.DisplayName))
                {
                    if (group.Count() > 1)
                    {
                        foreach (CharacterChoice choice in group)
                        {
                            choice.ModelCode = choice.Pack.Id;
                        }
                    }
                }
                return choices.ToArray();
            }, token);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }

        _charactersLoaded = true;
        RefreshCharacterFavorites();
        RefreshChoices(this, EventArgs.Empty);
        FilterCharacters(sender, e);
        await RefreshBlindBoxReadinessAsync();
    }

    private void FilterCharacters(object sender, RoutedEventArgs e)
    {
        if (!_resettingFilters && _charactersLoaded)
        {
            _blindBoxRequest?.Cancel();
            BlindBoxStatus.Text = string.Empty;
            string search = CharacterSearch.Text.Trim();
            string? category = ProfessionFilter.SelectedValue as string;
            bool filteringEnemies = IsEnemyCategorySelected;
            RarityFilter.IsEnabled = !filteringEnemies;
            StyleFilter.IsEnabled = !filteringEnemies;
            int rarity = !filteringEnemies && RarityFilter.SelectedValue is int stars ? stars : 0;
            _matchingCharacters = _characters.Where(character =>
                (string.IsNullOrEmpty(category) || character.Category == category) &&
                (rarity == 0 || character.Rarity == rarity) &&
                (character.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                    (character.Pack.UnitType is not null && character.Pack.Id.Contains(search, StringComparison.OrdinalIgnoreCase))) &&
                character.Pack.Outfits.Any(outfit => MatchesStyle(character.Pack, outfit))).ToArray();
            _galleryPageIndex = 0;
            ShowGalleryPage();
            UpdateBlindBoxActions();
        }
    }

    private bool IsEnemyCategorySelected => ProfessionFilter.SelectedValue is CharacterPack.EnemyBoss or CharacterPack.EnemyOther;

    private bool MatchesStyle(CharacterPack pack, OutfitDefinition outfit) =>
        IsEnemyCategorySelected || WardrobeStyles.Matches(pack.Id, outfit.Id, StyleFilter.SelectedValue as string ?? string.Empty);

    private void ResizeGallery(object sender, SizeChangedEventArgs e) =>
        SetValue(GalleryColumnsProperty, Math.Clamp((int)((e.NewSize.Width - 12) / 216), 1, 5));

    private void ClearSearch(object sender, RoutedEventArgs e)
    {
        CharacterSearch.Clear();
        CharacterSearch.Focus();
    }

    private void ResetFilters(object sender, RoutedEventArgs e)
    {
        _resettingFilters = true;
        try
        {
            CharacterSearch.Clear();
            ProfessionFilter.SelectedIndex = 0;
            RarityFilter.SelectedIndex = 0;
            if (StyleFilter.Items.Count > 0)
            {
                StyleFilter.SelectedIndex = 0;
            }
        }
        finally
        {
            _resettingFilters = false;
        }
        FilterCharacters(sender, e);
        CharacterSearch.Focus();
    }

    private void ChangeGalleryPage(object sender, RoutedEventArgs e)
    {
        _galleryPageIndex += ReferenceEquals(sender, NextPage) ? 1 : -1;
        ShowGalleryPage();
    }

    internal void SetCharacterFavorites(IEnumerable<string> favorites)
    {
        _favoriteCharacterIds = favorites.ToHashSet(StringComparer.OrdinalIgnoreCase);
        RefreshCharacterFavorites();
        if (_charactersLoaded)
        {
            _favoritesChanged = true;
            if (CharacterPage.Visibility == Visibility.Visible)
            {
                _galleryPageIndex = 0;
                ShowGalleryPage();
            }
        }
    }

    private void RefreshCharacterFavorites()
    {
        foreach (CharacterChoice character in _characters)
        {
            character.SetFavorite(_favoriteCharacterIds.Contains(character.Pack.Id));
        }
    }

    private void ToggleCharacterFavorite(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CharacterChoice character } button)
        {
            return;
        }

        bool restoreFocus = button.IsKeyboardFocused;
        CharacterFavoriteToggled?.Invoke(character.Pack.Id);
        if (restoreFocus && !button.IsKeyboardFocused)
        {
            Characters.UpdateLayout();
            if (Characters.ItemContainerGenerator.ContainerFromItem(character) is ContentPresenter container &&
                container.ContentTemplate.FindName("FavoriteButton", container) is Button favoriteButton)
            {
                favoriteButton.Focus();
            }
            else
            {
                CharacterSearch.Focus();
            }
        }
    }

    private void ShowGalleryPage()
    {
        _favoritesChanged = false;
        CharacterChoice[] page = _matchingCharacters.OrderByDescending(character => character.IsFavorite)
            .Skip(_galleryPageIndex * CharactersPerPage).Take(CharactersPerPage).ToArray();
        foreach (CharacterChoice character in _pageCharacters.Except(page))
        {
            character.ResetImages();
        }
        if (!_pageCharacters.SequenceEqual(page))
        {
            _pageCharacters = page;
            Characters.ItemsSource = _pageCharacters;
        }
        CardsScroll.ScrollToTop();

        int count = _matchingCharacters.Length;
        int pageCount = (count + CharactersPerPage - 1) / CharactersPerPage;
        GalleryPaging.Visibility = pageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        GalleryPageStatus.Text = $"{_galleryPageIndex + 1} / {pageCount}";
        PreviousPage.IsEnabled = _galleryPageIndex > 0;
        NextPage.IsEnabled = _galleryPageIndex + 1 < pageCount;
        GalleryCount.Text = _charactersLoaded || count > 0 ? $"{count} 位角色" : string.Empty;
        ResetFiltersButton.IsEnabled = CharacterSearch.Text.Length > 0 || ProfessionFilter.SelectedIndex > 0 ||
            RarityFilter.SelectedIndex > 0 || StyleFilter.SelectedIndex > 0;
        CharacterListStatus.Text = _characters.Length == 0 ? "找不到可載入的角色素材。" : "沒有符合條件的角色。可重設篩選後再搜尋。";
        EmptyGallery.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _ = LoadGalleryPortraitsAsync(_pageCharacters, ++_portraitRequest, _loading.Token);
    }

    private async Task LoadGalleryPortraitsAsync(CharacterChoice[] page, int request, CancellationToken token)
    {
        try
        {
            foreach (CharacterChoice character in page)
            {
                if (character.ImagesLoaded)
                {
                    continue;
                }
                BitmapSource? portrait = await Task.Run(() => LoadCharacterPortrait(character.Pack, token), token);
                if (request != _portraitRequest || token.IsCancellationRequested)
                {
                    return;
                }
                character.SetImages(portrait);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async void ShowOutfits(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CharacterChoice character } button)
        {
            return;
        }

        _lastCharacterButton = button;
        _characterScrollOffset = CardsScroll.VerticalOffset;
        bool loadImages = character.Outfits is null;
        character.Outfits ??= character.Pack.Outfits.Select(outfit => new OutfitChoice(character.Pack, outfit)).ToArray();
        _outfits = character.Outfits.Where(choice => MatchesStyle(choice.Pack, choice.Outfit)).ToArray();
        Outfits.ItemsSource = _outfits;
        RefreshChoices(this, EventArgs.Empty);
        PageHeading.Text = character.DisplayName + "的造型";
        CharacterFilters.Visibility = Visibility.Collapsed;
        CharacterPage.Visibility = Visibility.Collapsed;
        Outfits.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Visible;
        if (_session is null)
        {
            ModelActions.Visibility = Visibility.Visible;
            RefreshModelActions();
        }
        CardsScroll.ScrollToTop();
        BackButton.Focus();

        CancellationToken token = _loading.Token;
        try
        {
            // Read model files off the dispatcher, including when revisiting cached cards.
            OutfitChoice[] visible = _outfits;
            await _readiness.RefreshAsync(visible.Select(choice => (choice.Pack, choice.Outfit)), token);
            RefreshOutfitCards();
            if (loadImages)
            {
                await LoadOutfitImagesAsync(character.Outfits, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private static async Task LoadOutfitImagesAsync(IEnumerable<OutfitChoice> choices, CancellationToken token)
    {
        foreach (OutfitChoice choice in choices)
        {
            var (preview, portrait) = await Task.Run(
                () => (LoadChibi(choice.Pack, choice.Outfit), choice.Pack.LoadPortrait(choice.Outfit)), token);
            token.ThrowIfCancellationRequested();
            choice.SetImages(portrait ?? (choice.Pack.UnitType is not null ? preview : null), preview);
        }
    }

    private void ShowCharacters(object sender, RoutedEventArgs e) => ShowCharacterGallery(restoreFocus: true);

    private void ShowCharacterGallery(bool restoreFocus)
    {
        PageHeading.Text = _session is null ? "模型影格" : "衣櫃";
        BackButton.Visibility = Visibility.Collapsed;
        Outfits.Visibility = Visibility.Collapsed;
        CharacterFilters.Visibility = Visibility.Visible;
        CharacterPage.Visibility = Visibility.Visible;
        Outfits.ItemsSource = null;
        _outfits = [];
        _modelSelection = null;
        _modelCheck++;
        ModelActions.Visibility = Visibility.Collapsed;
        if (_favoritesChanged)
        {
            _galleryPageIndex = 0;
            ShowGalleryPage();
            if (restoreFocus)
            {
                CharacterSearch.Focus();
            }
            return;
        }
        CardsScroll.ScrollToVerticalOffset(_characterScrollOffset);
        if (restoreFocus)
        {
            _lastCharacterButton?.Focus();
        }
    }

    private static BitmapSource? LoadChibi(CharacterPack pack, OutfitDefinition outfit) =>
        WardrobePreview.CropToVisiblePixels(pack.LoadPreview(outfit));

    private static BitmapSource? LoadCharacterPortrait(CharacterPack pack, CancellationToken token)
    {
        foreach (OutfitDefinition outfit in pack.StartupOutfits)
        {
            token.ThrowIfCancellationRequested();
            if (pack.LoadPortrait(outfit) is { } portrait)
            {
                return WardrobePreview.CropToVisiblePixels(portrait);
            }
        }

        return pack.UnitType is not null ? LoadChibi(pack, pack.DefaultOutfit) : null;
    }

    private void RefreshChoices(object? sender, EventArgs e)
    {
        if (sender == _session)
        {
            _selectionRevision++;
        }

        foreach (CharacterChoice character in _characters)
        {
            character.Refresh(_session);
        }

        RefreshOutfitCards();
    }

    private void RefreshOutfitCards()
    {
        foreach (OutfitChoice choice in _outfits)
        {
            choice.Refresh(_session, _modelSelection == choice, _readiness.GetStatus((choice.Pack, choice.Outfit)));
        }
        UpdateBlindBoxActions();
    }

    private async void ApplyOutfit(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OutfitChoice choice })
        {
            if (_session is null)
            {
                _modelSelection = choice;
                int check = ++_modelCheck;
                CancellationToken token = _loading.Token;
                RefreshOutfitCards();
                RefreshModelActions(checking: true);
                try
                {
                    await _readiness.RefreshAsync([(choice.Pack, choice.Outfit)], token);
                    if (check == _modelCheck)
                    {
                        RefreshOutfitCards();
                        RefreshModelActions();
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                return;
            }
            if (_session.PendingSelection == (choice.Pack, choice.Outfit))
            {
                return;
            }

            _blindBoxRequest?.Cancel();
            BlindBoxStatus.Text = string.Empty;
            await ApplyOutfitAsync(choice.Pack, choice.Outfit);
        }
    }

    private async Task ApplyOutfitAsync(CharacterPack pack, OutfitDefinition outfit, CancellationToken selectionToken = default,
        bool buildMissing = true)
    {
        CancellationToken token = _loading.Token;
        PetSession session = _session!;
        await session.SelectAsync(pack, outfit, _hardwareAccelerationEnabled(), selectionToken, buildMissing);
        if (session.HasLoadError(pack, outfit))
        {
            _failedWardrobeSelections.Add((pack, outfit));
        }
        else if (session.Pack == pack && session.Outfit?.Definition == outfit)
        {
            _failedWardrobeSelections.Remove((pack, outfit));
        }

        if (token.IsCancellationRequested || selectionToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await _readiness.RefreshAsync([(pack, outfit)], token);
            RefreshOutfitCards();
            if (_outfits.FirstOrDefault(choice => choice.Pack == pack && choice.Outfit == outfit) is { } card)
            {
                BitmapSource? image = await Task.Run(() => LoadChibi(pack, outfit), token);
                if (!token.IsCancellationRequested)
                {
                    card.SetImages(card.Portrait ?? (pack.UnitType is not null ? image : null), image);
                    if (pack.UnitType is not null && image is not null &&
                        _pageCharacters.FirstOrDefault(character => character.Pack == pack && character.Portrait is null) is { } character)
                    {
                        character.SetImages(image);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async void RefreshBlindBoxWhenActivated(object? sender, EventArgs e) =>
        await RefreshBlindBoxReadinessAsync();

    private async Task RefreshBlindBoxReadinessAsync()
    {
        if (_session is null || !_charactersLoaded || _loading.IsCancellationRequested)
        {
            return;
        }

        if (await _readiness.RefreshCatalogAsync(_characters.Select(character => character.Pack).ToArray(), _loading.Token))
        {
            RefreshOutfitCards();
        }
    }

    private (CharacterPack Pack, OutfitDefinition Outfit)[] GetBlindBoxCandidates(bool includeUnbuilt)
    {
        var activePack = _session?.Pack;
        var activeOutfit = _session?.Outfit?.Definition;
        return _matchingCharacters
            .SelectMany(character => character.Pack.Outfits.Select(outfit => (Pack: character.Pack, Outfit: outfit)))
            .Where(choice => MatchesStyle(choice.Pack, choice.Outfit) &&
                !(StringComparer.OrdinalIgnoreCase.Equals(activePack?.Id, choice.Pack.Id) &&
                  activeOutfit?.Id == choice.Outfit.Id) &&
                !_failedWardrobeSelections.Contains(choice) &&
                (includeUnbuilt || _readiness.IsBuilt(choice)))
            .ToArray();
    }

    private void ChangeBlindBoxOptions(object sender, RoutedEventArgs e)
    {
        _blindBoxRequest?.Cancel();
        BlindBoxStatus.Text = string.Empty;
        UpdateBlindBoxActions();
    }

    private void UpdateBlindBoxActions()
    {
        if (_session is null)
        {
            return;
        }

        bool includeUnbuilt = IncludeUnbuiltOutfits.IsChecked == true;
        bool ready = _charactersLoaded && (includeUnbuilt || _readiness.HasCatalog);
        int count = ready ? GetBlindBoxCandidates(includeUnbuilt).Length : 0;
        BlindBoxButton.IsEnabled = count > 0 && _blindBoxRequest is null && _session.PendingSelection is null;
        IncludeUnbuiltOutfits.IsEnabled = _charactersLoaded;
        BlindBoxCandidateCount.Text = !ready ? "正在確認可抽選的造型…" : count > 0 ? $"可抽選 {count} 套造型" :
            includeUnbuilt ? "可抽選 0 套造型。請調整篩選條件。" :
            "可抽選 0 套造型。請調整篩選或包含未建置造型。";
    }

    private async void DrawBlindBox(object sender, RoutedEventArgs e)
    {
        if (_session is null || !_charactersLoaded || _blindBoxRequest is not null || _session.PendingSelection is not null)
        {
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_loading.Token);
        _blindBoxRequest = request;
        UpdateBlindBoxActions();
        BlindBoxStatus.Text = string.Empty;
        try
        {
            bool includeUnbuilt = IncludeUnbuiltOutfits.IsChecked == true;
            int selectionRevision = _selectionRevision;
            var choices = GetBlindBoxCandidates(includeUnbuilt: true);
            var draw = await _readiness.DrawAsync(choices, includeUnbuilt, _blindBoxRandom, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (selectionRevision != _selectionRevision || _session.PendingSelection is not null)
            {
                return;
            }

            if (draw is not { } selected)
            {
                return;
            }

            string name = $"{selected.Pack.DisplayName}・{selected.Outfit.DisplayName}";
            BlindBoxStatus.Text = _readiness.IsBuilt(selected) ? $"抽中「{name}」，套用中…" : $"抽中「{name}」，正在建置模型…";
            await ApplyOutfitAsync(selected.Pack, selected.Outfit, request.Token, buildMissing: includeUnbuilt);
            request.Token.ThrowIfCancellationRequested();
            BlindBoxStatus.Text = _session.Pack == selected.Pack && _session.Outfit?.Definition == selected.Outfit
                ? $"已換上「{name}」"
                : _failedWardrobeSelections.Contains(selected) ? $"無法載入「{name}」，可以再抽一次。" :
                    $"已取消套用「{name}」。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            _blindBoxRequest = null;
            if (!_loading.IsCancellationRequested)
            {
                UpdateBlindBoxActions();
            }
        }
    }

    private async void BuildModel(object sender, RoutedEventArgs e) => await ManageModelAsync(remove: false);

    private async void DeleteModel(object sender, RoutedEventArgs e) => await ManageModelAsync(remove: true);

    private async Task ManageModelAsync(bool remove)
    {
        if (_managingModel || _modelSelection is not { Pack: { Models: { } library } pack, Outfit: var outfit })
        {
            return;
        }

        CancellationToken token = _loading.Token;
        _managingModel = true;
        ModelStatus.Text = remove ? "正在刪除影格…" : "正在建置動畫影格…";
        RefreshModelActions();
        string? errorMessage = null;
        try
        {
            var affected = _outfits.Where(choice => library.ShareModel(outfit, choice.Outfit)).ToArray();
            bool hardwareAcceleration = _hardwareAccelerationEnabled();
            await Task.Run(() => library.ManageOutfitAsync(outfit, remove, hardwareAcceleration, token), token);
            await LoadOutfitImagesAsync(affected, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (CharacterPack.IsAssetError(error))
        {
            errorMessage = error is InvalidDataException ? error.Message :
                "無法變更模型影格，請檢查模型素材及資料夾寫入權限。";
        }
        try
        {
            await _readiness.RefreshAsync([(pack, outfit)], token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            _managingModel = false;
        }

        if (!token.IsCancellationRequested)
        {
            RefreshChoices(this, EventArgs.Empty);
            RefreshModelActions();
            if (errorMessage is not null)
            {
                ModelStatus.Text = errorMessage;
            }
        }
    }

    private void RefreshModelActions(bool checking = false)
    {
        OutfitChoice? selected = _modelSelection;
        bool? built = selected is null || checking ? null : _readiness.GetStatus((selected.Pack, selected.Outfit));
        BackButton.IsEnabled = !_managingModel;
        Outfits.IsEnabled = !_managingModel;
        BuildModelButton.IsEnabled = !_managingModel && built == false;
        DeleteModelButton.IsEnabled = !_managingModel && built == true;
        if (_managingModel)
        {
            return;
        }

        if (selected is not { Pack.Models: { } library })
        {
            ModelStatus.Text = "選擇要管理的造型。";
            return;
        }

        string names = string.Join("／", _outfits.Where(choice => library.ShareModel(selected.Outfit, choice.Outfit))
            .Select(choice => choice.DisplayName));
        ModelStatus.Text = $"{names} · {ModelStatusText(built)}";
    }

    private static string ModelStatusText(bool? ready) => ready switch
    {
        true => "影格已建置",
        false => "尚未建置",
        null => "確認影格中…"
    };

    private void HandleShortcut(object sender, KeyEventArgs e)
    {
        if (RarityFilter.IsDropDownOpen || StyleFilter.IsDropDownOpen)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (_managingModel)
            {
                return;
            }
            if (CharacterPage.Visibility != Visibility.Visible)
            {
                ShowCharacterGallery(restoreFocus: false);
            }
            CharacterSearch.Focus();
            CharacterSearch.SelectAll();
        }
    }

    private abstract class CardChoice(CharacterPack pack, string displayName) : INotifyPropertyChanged
    {
        internal CharacterPack Pack { get; } = pack;
        public string DisplayName { get; } = displayName;
        public string? ModelCode { get; internal set; }
        public BitmapSource? Preview { get; private set; }
        public BitmapSource? Portrait { get; private set; }
        public bool IsCurrent { get; protected set; }
        public bool HasError { get; protected set; }
        public string Status { get; protected set; } = string.Empty;
        public string PreviewStatus => Preview is not null ? string.Empty : ImagesLoaded ? "暫無小人預覽" : "讀取中…";
        public string PortraitStatus => Portrait is not null ? string.Empty : ImagesLoaded ? "暫無立繪" : "讀取中…";
        public string AccessibleName => string.Join("，",
            new[] { DisplayName, ModelCode, Status }.Where(value => !string.IsNullOrEmpty(value)));
        internal bool ImagesLoaded { get; private set; }

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetImages(BitmapSource? portrait, BitmapSource? preview = null)
        {
            Portrait = portrait;
            Preview = preview;
            ImagesLoaded = true;
            NotifyChanged();
        }

        internal void ResetImages()
        {
            Portrait = null;
            Preview = null;
            ImagesLoaded = false;
            NotifyChanged();
        }

        protected void NotifyChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private sealed class CharacterChoice(CharacterPack pack)
        : CardChoice(pack, pack.DisplayName)
    {
        internal string? Category { get; } = pack.UnitType ?? WardrobeProfessions.Find(pack.Id);
        internal int? Rarity { get; } = pack.UnitType is null ? pack.Rarity ?? WardrobeRarities.Find(pack.Id) : null;
        internal OutfitChoice[]? Outfits { get; set; }
        public bool IsFavorite { get; private set; }
        public string FavoriteAction => IsFavorite ? "取消收藏" : "加入收藏";
        public string FavoriteAccessibleName => $"{FavoriteAction}：{DisplayName}";

        internal void SetFavorite(bool isFavorite)
        {
            if (IsFavorite != isFavorite)
            {
                IsFavorite = isFavorite;
                NotifyChanged();
            }
        }

        internal void Refresh(PetSession? session)
        {
            if (IsCurrent == (session?.Pack == Pack))
            {
                return;
            }
            IsCurrent = session?.Pack == Pack;
            Status = IsCurrent ? "使用中" : string.Empty;
            NotifyChanged();
        }
    }

    private sealed class OutfitChoice(CharacterPack pack, OutfitDefinition outfit) : CardChoice(pack, outfit.DisplayName)
    {
        internal OutfitDefinition Outfit { get; } = outfit;
        internal void Refresh(PetSession? session, bool selected, bool? ready)
        {
            if (session is null)
            {
                IsCurrent = selected;
                Status = ModelStatusText(ready);
                NotifyChanged();
                return;
            }
            IsCurrent = session.Pack == Pack && session.Outfit?.Definition == Outfit;
            HasError = session.HasLoadError(Pack, Outfit);
            Status = session.PendingSelection == (Pack, Outfit) ? ready == false ? "正在建置模型…" : "套用中…" :
                HasError ? "素材無法讀取" : IsCurrent ? "使用中" : ready == true ? string.Empty : ModelStatusText(ready);
            NotifyChanged();
        }
    }
}
