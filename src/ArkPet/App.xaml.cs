using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;
using ArkPet.Windows.Media;
using ArkPet.Windows.Prts;
using ArkPet.Windows.Wardrobe;

namespace ArkPet.Windows;

public partial class App : Application
{
    private Mutex? _instance;
    private TrayIcon? _tray;
    private readonly List<PetEntry> _pets = [];
    private readonly CancellationTokenSource _startup = new();
    private readonly PetSettingsStore _settingsStore = new(Path.Combine(ProjectStorage.DataDirectory, "settings.json"));
    private PetEntry? _primary;
    private PetSettings _settings = new();
    private CharacterPack[] _installedPacks = [];
    private AssetSnapshot? _artwork;
    private PortalArtwork? _portalArtwork;
    private FurnitureLibrary _furnitureLibrary = FurnitureLibrary.Load(null);
    private bool _exiting;
    private MainInterfaceWindow? _mainInterface;
    private FurniturePickerWindow? _furniturePicker;
    private PrtsTerminalWindow? _prtsWindow;
    private PrtsTerminalEngine? _prtsEngine;
    private DispatcherTimer? _prtsIntrusionTimer;
    private string? _assetStatus;
    private readonly List<VoiceFavorite> _recentVoices = [];
    internal DesktopScenario Scenario { get; private set; }
    internal PetSettings Settings => _settings;
    internal FurnitureLibrary FurnitureLibrary => _furnitureLibrary;
    internal PetSettingsStore PersonalBackupStore => _settingsStore;
    internal string? PersonalRestoreStatus { get; set; }
    internal IReadOnlyList<CharacterPack> InstalledPacks => _installedPacks;
    internal IEnumerable<PetEntry> Pets => _pets.OrderBy(pet => pet.Slot);
    internal IReadOnlyList<VoiceFavorite> RecentVoices => _recentVoices;
    internal string? AssetStatus => _assetStatus;
    internal string? VoiceRoot => _artwork?.VoiceRoot;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Use the same mutex as earlier versions during manual upgrades.
        _instance = new Mutex(initiallyOwned: false, @"Local\ArtPet.Windows", out bool firstInstance);
        if (!firstInstance)
        {
            Shutdown();
            return;
        }

        CancellationToken token = _startup.Token;
        PersonalBackupStartup profile;
        CompanionshipData companionship;
        try
        {
            profile = await Task.Run(() => PersonalBackups.LoadAtStartupAsync(_settingsStore, token), token);
            companionship = await Task.Run(_companionshipStore.Load, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        if (_exiting)
        {
            return;
        }
        _settings = profile.Settings;
        ApplyInterfaceTheme(_settings.InterfaceTheme);
        ResourceCleanup.UpdateProtection(_settings);
        StartCompanionship(companionship);
        PersonalRestoreStatus = profile.Status;
        ObserveWindowsAppearance();
        Microsoft.Win32.SystemEvents.SessionSwitch += DesktopSessionChanged;
        (_artwork, _installedPacks) = await Task.Run(() =>
        {
            ProjectStorage.MigrateInstalledResources();
            AssetSnapshot? artwork = ManagedCharacterAssets.LoadInstalled(ReleaseUpdater.CurrentVersion);
            return (artwork, CharacterPack.FindInstalled(artwork).ToArray());
        });
        if (_exiting)
        {
            return;
        }

        AssetInstallation? installedAtLaunch = _artwork?.Installation;
        string? setupStatus = null;
        if (_artwork is null)
        {
            setupStatus = await InitializeArtworkAsync(token);
        }
        if (_exiting)
        {
            return;
        }

        AssetInstallation? installation = _artwork?.Installation;
        (_portalArtwork, _furnitureLibrary) = await Task.Run(() =>
            (PortalArtwork.Load(installation), FurnitureLibrary.Load(installation)));
        if (_exiting)
        {
            return;
        }

        var session = new PetSession();
        var primary = RegisterPet(session, 0);
        _primary = primary;
        MainWindow = primary.Window;
        await RestoreDesktopAsync(primary, token);
        if (_exiting)
        {
            return;
        }

        _assetStatus = setupStatus;
        _tray = new TrayIcon(primary.Window, ExitApplication, OpenSettings, OpenMainInterface, WardrobeCommand(primary),
            () => AddPet(primary), GetTrayPets, _artwork?.AppIcon, DropTreat, ToggleChase, StopChase, () => IsChasing,
            OpenFurniturePicker, OpenPrtsTerminal);
        _desktopReady = true;
        ConfigureDesktopAutomation();
        ConfigureFurniture();
        SavePendingDesktop();
        if (setupStatus is not null)
        {
            _tray.ShowSetupStatus(setupStatus);
        }
        if (!primary.Window.HasOutfit && _installedPacks.Length > 0)
        {
            OpenWardrobe(primary);
        }
        ShowTodayFortune(automatic: true);
        StartPrtsIntrusionTimer();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, EvaluatePrtsProactiveIntrusion);
        await Task.WhenAll(CheckStartupProgramUpdateAsync(token),
            installedAtLaunch is null ? Task.CompletedTask : CheckStartupAssetUpdateAsync(installedAtLaunch, token));
    }

    private async Task LoadStartupOutfitAsync(PetSession session)
    {
        // The default outfit can build its frames on the first launch.
        var preferredOutfits = _installedPacks
            .Where(pack => StringComparer.OrdinalIgnoreCase.Equals(pack.Id, ManagedCharacterAssets.LegacyPackId))
            .Select(pack => (Pack: pack, Outfit: pack.DefaultOutfit));
        var readyOutfits = _installedPacks.SelectMany(pack => pack.StartupOutfits
            .Where(pack.IsOutfitReady)
            .Select(outfit => (Pack: pack, Outfit: outfit)));

        using var build = new CancellationTokenSource();
        ArtworkSetupWindow? progress = null;
        try
        {
            foreach (var (pack, outfit) in preferredOutfits.Concat(readyOutfits).Distinct())
            {
                if (pack.IsOutfitReady(outfit))
                {
                    await session.SelectAsync(pack, outfit, _settings.HardwareAccelerationEnabled);
                }
                else if (!build.IsCancellationRequested)
                {
                    if (progress is null)
                    {
                        progress = new ArtworkSetupWindow();
                        progress.ShowModelBuild($"正在建置{pack.DisplayName}的{outfit.DisplayName}…");
                        progress.Closed += (_, _) => build.Cancel();
                        progress.Show();
                    }
                    await session.SelectAsync(pack, outfit, _settings.HardwareAccelerationEnabled, build.Token);
                }

                if (_exiting || session.Outfit is not null)
                {
                    return;
                }
            }
        }
        finally
        {
            if (progress?.IsVisible == true)
            {
                progress.Close();
            }
        }
    }

    private async Task<string?> InitializeArtworkAsync(CancellationToken token)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        CancellationToken setupToken = setup.Token;
        var window = new ArtworkSetupWindow();
        window.Closed += (_, _) => setup.Cancel();
        window.Show();
        try
        {
            AssetReleaseCheck result = await AssetReleaseUpdater.CheckAsync(null, setupToken);
            if (result.Update is not { } update)
            {
                return result.Message;
            }

            var progress = new Progress<string>(window.ShowProgress);
            bool hardwareAcceleration = _settings.HardwareAccelerationEnabled;
            await Task.Run(() => AssetReleaseUpdater.InstallAsync(update, null, progress, setupToken,
                hardwareAcceleration, requireJapaneseVoice: true), setupToken);
            (_artwork, _installedPacks) = await Task.Run(() =>
            {
                AssetSnapshot? artwork = ManagedCharacterAssets.LoadInstalled(ReleaseUpdater.CurrentVersion);
                return (artwork, CharacterPack.FindInstalled(artwork).ToArray());
            }, token);
            AssetReleaseUpdater.ConfirmRunning(_artwork?.Installation);
            return _artwork is null ? "無法讀取已下載的資源。" : null;
        }
        catch (OperationCanceledException) when (setupToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException ||
            CharacterPack.IsAssetError(error))
        {
            return "未能完成資源初始化。可在設定的資源管理重試。";
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }

    private PetEntry RegisterPet(PetSession session, int slot)
    {
        var window = new PetWindow(slot, _artwork?.VoiceRoot, _portalArtwork) { Icon = _artwork?.AppIcon };
        var pet = new PetEntry(slot, window, session);
        _pets.Add(pet);
        window.SetWindowsDarkTheme(_windowsDarkTheme);
        window.ApplySettings(_settings);
        window.SetScenario(EffectiveScenario, _effectiveAvoidance.PassThrough);
        window.DesktopStateChanged += (_, _) =>
        {
            _mainInterface?.Refresh();
            ScheduleDesktopSave();
        };
        window.ManualActionChanged += (_, _) => _mainInterface?.RefreshManualAction(pet);
        window.LocationChanged += (_, _) => ScheduleDesktopSave();
        window.VoicePlayed += RecordVoice;
        window.BattleEasterEggChanged += (_, _) => ConfigureDesktopAutomation();
        window.PetTouched += (_, _) => RecordPetTouch(pet);
        window.IsVisibleChanged += (_, _) => ObserveCompanionship();
        window.GetTrustVoiceRank = () => CompanionshipEnabled && PreferTrustVoice && session.Pack is { } pack
            ? GetCompanionship(pack.Id).TrustRank : 0;
        window.DragCompleted += (_, _) => TryPetInteraction(pet);
        window.AddMainInterfaceCommand(() =>
        {
            OpenMainInterface();
            _mainInterface?.OpenPetDetails(pet);
        });
        window.AddSettingsCommand(OpenSettings);
        window.AddTreatCommands(DropTreat);
        window.AddPetCommands(() => AddPet(pet), slot == 0 ? null : () => RemovePet(pet));
        if (_installedPacks.Length > 0)
        {
            window.AddWardrobeCommand(() => OpenWardrobe(pet));
        }

        session.Changed += (_, _) =>
        {
            DisplayOutfit(pet);
            _mainInterface?.Refresh();
        };
        window.Closed += (_, _) =>
        {
            _pets.Remove(pet);
            if (pet.Window.BattleEasterEggEnabled)
            {
                ConfigureDesktopAutomation();
            }
            ObserveCompanionship();
            ForgetPetEncounters(pet);
            session.Dispose();
            _mainInterface?.Refresh();
            if (pet != _primary)
            {
                ScheduleDesktopSave();
            }
            if (pet == _primary)
            {
                ExitApplication();
            }
        };
        DisplayOutfit(pet);
        TrackDesktopCache(pet);
        return pet;
    }

    internal PetEntry? AddPet(PetEntry source, bool select = false)
    {
        if (source.Session.Outfit is null)
        {
            OpenWardrobe(source);
            return null;
        }

        var occupied = _pets.Select(pet => pet.Slot).ToHashSet();
        int slot = 1;
        while (occupied.Contains(slot))
        {
            slot++;
        }

        PetEntry pet = RegisterPet(source.Session.Fork(), slot);
        pet.Window.ShowPet();
        if (select)
        {
            _mainInterface?.SelectPet(pet);
        }
        return pet;
    }

    internal static void RemovePet(PetEntry pet)
    {
        pet.Wardrobe?.Close();
        pet.Window.Close();
    }

    private Action? WardrobeCommand(PetEntry pet) => _installedPacks.Length > 0 ? () => OpenWardrobe(pet) : null;

    private IEnumerable<TrayPet> GetTrayPets() => _pets.OrderBy(pet => pet.Slot).Select(pet =>
        new TrayPet($"小人 {pet.Slot + 1} · {pet.Session.Pack?.DisplayName ?? "尚未選擇角色"}", pet.Window,
            WardrobeCommand(pet), pet == _primary ? null : () => RemovePet(pet)));

    private void DisplayOutfit(PetEntry pet)
    {
        if (pet.Session is not { Pack: { } pack, Outfit: { } outfit } || pet.Displayed == outfit)
        {
            return;
        }

        pet.Displayed = outfit;
        if (_desktopReady)
        {
            pet.UnavailableStartupOutfit = null;
            RecordManualRotation(pet, new OutfitKey(pack.Id, outfit.Definition.Id));
            ScheduleDesktopSave();
        }
        bool firstOutfit = !pet.Window.HasOutfit;
        pet.Window.SetVoiceCharacter(pack.Id);
        pet.Window.SetOutfit(outfit);
        if (pet.Window.BattleEasterEggEnabled)
        {
            ConfigureDesktopAutomation();
        }
        ObserveCompanionship();
        if (_desktopReady)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, EvaluatePrtsProactiveIntrusion);
        }
        if (firstOutfit && _tray is not null && pet.Window.WantsVisible)
        {
            pet.Window.ShowPet();
        }
        var icon = outfit.Icon ?? CharacterIcon.Create(outfit) ?? _artwork?.AppIcon;
        pet.Window.Icon = icon;
        if (pet == _primary)
        {
            _tray?.SetCharacterIcon(icon);
            if (_mainInterface is { } window)
            {
                window.Icon = _artwork?.AppIcon ?? icon;
            }
        }

        if (pet.Wardrobe is { } wardrobe)
        {
            wardrobe.Icon = icon;
        }
    }

    private void OpenSettings()
    {
        OpenMainInterface();
        _mainInterface?.OpenSettings();
    }

    internal void OpenResources()
    {
        OpenMainInterface();
        _mainInterface?.OpenResources();
    }

    internal SettingsPanel CreateSettingsPanel()
    {
        var panel = new SettingsPanel(_settings, _artwork, () =>
        {
            foreach (PetEntry pet in _pets)
            {
                pet.Window.StopVoice();
            }
            _mainInterface?.StopVoice();
        });
        panel.ConnectPersonalBackup(this);
        panel.ConnectResourceCleanup(this);
        panel.SettingsSelected += settings => UpdateSettings(settings with
        {
            FavoriteCharacterIds = _settings.FavoriteCharacterIds,
            VoiceFavorites = _settings.VoiceFavorites,
            PreferFavoriteVoices = _settings.PreferFavoriteVoices,
            RememberDesktopLayout = _settings.RememberDesktopLayout,
            DesktopLayout = _settings.DesktopLayout,
            DesktopConfigurations = _settings.DesktopConfigurations,
            Furniture = _settings.Furniture,
            DailyRotationEnabled = _settings.DailyRotationEnabled,
            RotationCandidates = _settings.RotationCandidates,
            DailyOutfit = _settings.DailyOutfit,
            FortuneAutoDisplay = _settings.FortuneAutoDisplay,
            DailyFortune = _settings.DailyFortune,
            LastAppliedRestoreId = _settings.LastAppliedRestoreId
        }, applyToPets: true);
        panel.VoiceAssetsChanged += () => _mainInterface?.RefreshVoiceAssets();
        panel.AssetStatusChanged += message =>
        {
            _assetStatus = message;
            _mainInterface?.Refresh();
        };
        return panel;
    }

    private void OpenMainInterface()
    {
        if (_mainInterface is null)
        {
            _mainInterface = new MainInterfaceWindow(this) { Icon = _artwork?.AppIcon ?? _primary?.Window.Icon };
            _mainInterface.Closed += (_, _) => _mainInterface = null;
            _mainInterface.Show();
        }

        if (_mainInterface.WindowState == WindowState.Minimized)
        {
            _mainInterface.WindowState = WindowState.Normal;
        }
        MainInterfaceWindow window = _mainInterface;
        window.Activate();
        Dispatcher.BeginInvoke(() =>
        {
            if (_mainInterface == window)
            {
                window.Activate();
            }
        });
    }

    internal void OpenPrtsTerminal()
    {
        PrtsTerminalEngine engine = EnsurePrtsEngine();
        PrtsDialogueSession session = engine.OpenManualSession();
        ShowPrtsSession(session);
    }

    private PrtsTerminalEngine EnsurePrtsEngine() => _prtsEngine ??= new PrtsTerminalEngine(
        PrtsScriptLoader.LoadEmbedded(),
        new ConnectionMemoryStore(Path.Combine(ProjectStorage.DataDirectory, "prts-memory.json")),
        () => DateTimeOffset.Now);

    private void StartPrtsIntrusionTimer()
    {
        _prtsIntrusionTimer?.Stop();
        _prtsIntrusionTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMinutes(5)
        };
        _prtsIntrusionTimer.Tick += (_, _) => EvaluatePrtsProactiveIntrusion();
        _prtsIntrusionTimer.Start();
    }

    private void EvaluatePrtsProactiveIntrusion()
    {
        if (_exiting || _sessionLocked || !_desktopReady || _prtsWindow is { IsVisible: true })
        {
            return;
        }

        PrtsDialogueSession? session = EnsurePrtsEngine().EvaluateProactiveIntrusion(
            new PrtsAppStateSnapshot(GetActivePrtsCharacterIds(), _settings.PrtsProactiveIntrusion));
        if (session is not null)
        {
            ShowPrtsSession(session);
        }
    }

    internal string AppendPrtsNoticeOverride(string message) =>
        EvaluatePrtsNoticeOverride() is { } overrideNote
            ? $"{message}\n\n{overrideNote}"
            : message;

    private string? EvaluatePrtsNoticeOverride()
    {
        if (_exiting || _sessionLocked)
        {
            return null;
        }

        return EnsurePrtsEngine().EvaluateNoticeOverride(
            new PrtsAppStateSnapshot(GetActivePrtsCharacterIds(), _settings.PrtsProactiveIntrusion));
    }

    private string[] GetActivePrtsCharacterIds() =>
        _pets
            .Select(pet => pet.Session.Pack?.Id)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private void ShowPrtsSession(PrtsDialogueSession session)
    {
        if (_prtsWindow is null)
        {
            _prtsWindow = new PrtsTerminalWindow();
            _prtsWindow.ChoiceSelected += OnPrtsChoiceSelected;
            _prtsWindow.Closed += (_, _) => _prtsWindow = null;
        }
        _prtsWindow.ShowSession(session);
    }

    private void OnPrtsChoiceSelected(string nodeId, string choiceId)
    {
        if (_prtsEngine is null || _prtsWindow is null)
        {
            return;
        }

        PrtsDialogueSession? next = _prtsEngine.SelectChoice(nodeId, choiceId);
        if (next is not null)
        {
            _prtsWindow.ShowSession(next);
        }
        else
        {
            _prtsWindow.ShowBranchCompleted();
        }
    }

    internal void OpenFurniturePicker()
    {
        if (_furniturePicker is null)
        {
            _furniturePicker = new FurniturePickerWindow(this) { Icon = _artwork?.AppIcon ?? _primary?.Window.Icon };
            _furniturePicker.Closed += (_, _) =>
            {
                _furniturePicker = null;
                _furnitureLibrary.ClearPreviewCaches();
            };
            _furniturePicker.Show();
        }

        if (_furniturePicker.WindowState == WindowState.Minimized)
        {
            _furniturePicker.WindowState = WindowState.Normal;
        }
        FurniturePickerWindow window = _furniturePicker;
        window.Activate();
        Dispatcher.BeginInvoke(() =>
        {
            if (_furniturePicker == window)
            {
                window.Activate();
            }
        });
    }

    internal void SetScenario(DesktopScenario scenario)
    {
        Scenario = scenario;
        if (!ApplyDesktopAvoidance())
        {
            _mainInterface?.Refresh();
        }
    }

    internal void RecordVoice(string characterId, PetVoicePlayer.VoiceLine line)
    {
        _recentVoices.RemoveAll(voice => voice.CharacterId == characterId && voice.LineId == line.Id);
        _recentVoices.Insert(0, new VoiceFavorite(characterId, line.Id, line.Subtitle));
        if (_recentVoices.Count > 20)
        {
            _recentVoices.RemoveAt(20);
        }
        _mainInterface?.RefreshVoiceHistory();
    }

    internal void ToggleFavorite(VoiceFavorite voice)
    {
        VoiceFavorite[] remaining = _settings.VoiceFavorites
            .Where(item => item.CharacterId != voice.CharacterId || item.LineId != voice.LineId).ToArray();
        UpdateSettings(_settings with
        {
            VoiceFavorites = remaining.Length == _settings.VoiceFavorites.Length ? [.. remaining, voice] : remaining
        });
    }

    internal void UpdateSettings(PetSettings settings, bool applyToPets = false)
    {
        bool automationChanged = _settings.FullScreenAvoidance != settings.FullScreenAvoidance ||
            _settings.MicrophoneAvoidance != settings.MicrophoneAvoidance ||
            _settings.MusicRhythmEnabled != settings.MusicRhythmEnabled ||
            _settings.FreeModeEnabled != settings.FreeModeEnabled || _settings.AutoYieldEnabled != settings.AutoYieldEnabled;
        bool furnitureChanged = _settings.Furniture != settings.Furniture || _settings.SizePercent != settings.SizePercent;
        bool themeChanged = _settings.InterfaceTheme != settings.InterfaceTheme;
        _settings = settings;
        if (themeChanged)
        {
            ApplyInterfaceTheme(settings.InterfaceTheme);
        }

        if (furnitureChanged)
        {
            ConfigureFurniture();
            _mainInterface?.RefreshFurnitureControls();
            _furniturePicker?.RefreshPlacementState();
        }
        foreach (PetEntry pet in _pets)
        {
            if (applyToPets)
            {
                pet.Window.ApplySettings(settings);
            }
            else
            {
                pet.Window.ApplyVoiceFavorites(settings);
            }
        }

        if (automationChanged)
        {
            ConfigureDesktopAutomation();
        }
        SaveSettings();
        if (applyToPets)
        {
            _mainInterface?.RefreshVoiceAssets();
        }
        _mainInterface?.RefreshVoiceHistory();
    }

    private void ToggleCharacterFavorite(string characterId)
    {
        string[] current = _settings.FavoriteCharacterIds;
        string[] remaining = current.Where(id => !StringComparer.OrdinalIgnoreCase.Equals(id, characterId)).ToArray();
        string[] favorites = remaining.Length == current.Length ? [.. remaining, characterId] : remaining;
        _settings = _settings with { FavoriteCharacterIds = favorites };
        SaveSettings();
        foreach (PetEntry pet in _pets)
        {
            pet.Wardrobe?.SetCharacterFavorites(favorites);
        }
    }

    internal void OpenWardrobe(PetEntry pet)
    {
        if (pet.Wardrobe is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            open.Activate();
            return;
        }

        var wardrobe = new WardrobeWindow(pet.Session, _installedPacks, () => _settings.HardwareAccelerationEnabled)
        {
            Icon = pet.Window.Icon
        };
        wardrobe.SetCharacterFavorites(_settings.FavoriteCharacterIds);
        wardrobe.CharacterFavoriteToggled += ToggleCharacterFavorite;
        pet.Wardrobe = wardrobe;
        wardrobe.Closed += (_, _) => pet.Wardrobe = null;
        wardrobe.ShowNear(pet.Window);
    }

    internal void ExitApplication()
    {
        if (!_exiting)
        {
            SavePendingDesktop();
            _exiting = true;
            Shutdown();
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        SaveCompanionshipNow();
        SavePendingDesktop();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        StopCompanionship();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= WindowsAppearanceChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch -= DesktopSessionChanged;
        StopDesktopAutomation();
        _gamesTimer?.Stop();
        StopChase();
        FinishRace();
        _furniturePicker?.Close();
        _prtsIntrusionTimer?.Stop();
        _prtsWindow?.Close();
        ConfigureFurniture();
        _desktopSave?.Stop();
        RemoveTreat();
        _startup.Cancel();
        _startup.Dispose();
        foreach (PetEntry pet in _pets)
        {
            pet.Session.Dispose();
        }

        _tray?.Dispose();
        ResourceCleanup.Usage.Flush();
        _instance?.Dispose();
        base.OnExit(e);
    }

    internal sealed class PetEntry(int slot, PetWindow window, PetSession session)
    {
        internal int Slot { get; } = slot;
        internal PetWindow Window { get; } = window;
        internal PetSession Session { get; } = session;
        internal LoadedOutfit? Displayed { get; set; }
        internal OutfitKey? UnavailableStartupOutfit { get; set; }
        internal WardrobeWindow? Wardrobe { get; set; }
    }
}
