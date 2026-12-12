using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ArkPet.Windows.Media;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows;

public partial class App
{
    private readonly List<string> _layoutNotices = [];
    private DispatcherTimer? _desktopSave;
    private NoticeWindow? _fortuneWindow;
    private bool _desktopReady;

    internal IReadOnlyList<string> LayoutNotices => _layoutNotices;
    internal string RotationStatus { get; private set; } = string.Empty;
    internal bool ApplyingDesktopConfiguration { get; private set; }
    internal bool CanSaveDesktopConfiguration => _desktopReady && !ApplyingDesktopConfiguration &&
        _primary is not null && _pets.All(pet => pet.Session.Outfit is not null && pet.Session.PendingSelection is null);

    private async Task RestoreDesktopAsync(PetEntry primary, CancellationToken token)
    {
        SavedPet[] saved = _settings.RememberDesktopLayout ? _settings.DesktopLayout : [];
        SavedPet? main = saved.FirstOrDefault(pet => pet.Slot == 0);
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        bool rotated = await TryDailyRotationAsync(primary.Session, today, token);
        if (!rotated && main is not null)
        {
            await RestoreOutfitAsync(primary, main, token);
        }
        if (primary.Session.Outfit is null && !token.IsCancellationRequested)
        {
            await LoadStartupOutfitAsync(primary.Session);
        }
        if (token.IsCancellationRequested)
        {
            return;
        }

        RestorePetPosition(primary, main);
        foreach (SavedPet entry in saved.Where(pet => pet.Slot > 0).DistinctBy(pet => pet.Slot).OrderBy(pet => pet.Slot))
        {
            if (token.IsCancellationRequested)
            {
                return;
            }
            PetEntry pet = RegisterPet(new PetSession(), entry.Slot);
            await RestoreOutfitAsync(pet, entry, token);
            if (!token.IsCancellationRequested)
            {
                RestorePetPosition(pet, entry);
            }
        }
    }

    private async Task<bool> TryDailyRotationAsync(PetSession session, DateOnly today, CancellationToken token)
    {
        if (!_settings.DailyRotationEnabled)
        {
            return false;
        }

        if (_settings.DailyOutfit is { } selected && selected.Date == today)
        {
            if (await TryLoadOutfitAsync(session, selected.Outfit, token))
            {
                CompleteDailyRotation(session, selected);
                return true;
            }
            // A missing same-day choice can be replaced by another installed candidate.
        }

        OutfitKey[] candidates = _settings.RotationCandidates.Distinct().ToArray();
        Random.Shared.Shuffle(candidates);
        foreach (OutfitKey candidate in candidates)
        {
            if (await TryLoadOutfitAsync(session, candidate, token))
            {
                CompleteDailyRotation(session, new DailyOutfit(today, candidate));
                return true;
            }
        }
        RotationStatus = "輪值候選目前沒有可用造型，請調整候選清單。";
        return false;
    }

    private void CompleteDailyRotation(PetSession session, DailyOutfit selected)
    {
        if (_settings.DailyOutfit != selected)
        {
            _settings = _settings with { DailyOutfit = selected };
            SaveSettings();
        }
        RotationStatus = $"今日使用「{session.Outfit!.Definition.DisplayName}」。";
    }

    internal void SetFortuneAutoDisplay(bool enabled)
    {
        _settings = _settings with { FortuneAutoDisplay = enabled };
        SaveSettings();
    }

    internal void ShowTodayFortune(Window? owner = null, bool automatic = false)
    {
        if (automatic && !_settings.FortuneAutoDisplay)
        {
            return;
        }

        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        CharacterPack? pack = _primary?.Session.Pack;
        DailyFortune fortune = DailyFortunes.GetOrDraw(_settings.DailyFortune, today,
            pack?.Id ?? "rhodes-island", pack?.DisplayName ?? "羅德島");
        if (automatic && fortune.AutomaticallyShown)
        {
            return;
        }
        if (automatic)
        {
            fortune = fortune with { AutomaticallyShown = true };
        }
        if (_settings.DailyFortune != fortune)
        {
            _settings = _settings with { DailyFortune = fortune };
            SaveSettings();
        }

        string message = DailyFortunes.Format(fortune, today)!;
        if (_fortuneWindow is { } open)
        {
            open.SetMessage(message);
            open.Activate();
            return;
        }
        var window = new NoticeWindow("今日羅德島運勢", message, owner, automatic);
        _fortuneWindow = window;
        window.Closed += (_, _) => _fortuneWindow = null;
        window.Show();
    }

    private async Task RestoreOutfitAsync(PetEntry pet, SavedPet saved, CancellationToken token)
    {
        if (await TryLoadOutfitAsync(pet.Session, saved.Outfit, token))
        {
            return;
        }

        if (_settings.LastAppliedRestoreId is not null && !token.IsCancellationRequested)
        {
            pet.UnavailableStartupOutfit = saved.Outfit;
        }
        foreach (CharacterPack preferred in FindPacks(saved.Outfit.CharacterId))
        {
            if (await TryLoadOutfitAsync(pet.Session, new OutfitKey(preferred.Id, preferred.DefaultOutfit.Id), token))
            {
                break;
            }
        }
        if (pet.Session.Outfit is null && !token.IsCancellationRequested)
        {
            foreach (OutfitKey fallback in _installedPacks.SelectMany(pack =>
                pack.StartupOutfits.Where(pack.IsOutfitReady).Select(outfit => new OutfitKey(pack.Id, outfit.Id))))
            {
                if (await TryLoadOutfitAsync(pet.Session, fallback, token))
                {
                    break;
                }
            }
        }
        if (pet.Session.Outfit is null && !token.IsCancellationRequested)
        {
            // Use the normal startup builder if there are installed sources with no decoded cache.
            await LoadStartupOutfitAsync(pet.Session);
            foreach (OutfitKey fallback in _installedPacks.SelectMany(pack =>
                pack.StartupOutfits.Select(outfit => new OutfitKey(pack.Id, outfit.Id))))
            {
                if (pet.Session.Outfit is not null || token.IsCancellationRequested ||
                    await TryLoadOutfitAsync(pet.Session, fallback, token))
                {
                    break;
                }
            }
        }

        _layoutNotices.Add(pet.Session.Outfit is { } replacement
            ? $"小人 {pet.Slot + 1} 的原造型已不可用，已換成「{pet.Session.Pack!.DisplayName} · {replacement.Definition.DisplayName}」。"
            : $"小人 {pet.Slot + 1} 沒有可用造型。");
    }

    private IEnumerable<CharacterPack> FindPacks(string id) =>
        _installedPacks.Where(pack => StringComparer.OrdinalIgnoreCase.Equals(pack.Id, id));

    private async Task<bool> TryLoadOutfitAsync(PetSession session, OutfitKey key, CancellationToken token)
    {
        foreach (CharacterPack pack in FindPacks(key.CharacterId))
        {
            if (token.IsCancellationRequested)
            {
                break;
            }
            if (pack.Outfits.FirstOrDefault(outfit => outfit.Id == key.OutfitId) is not { } outfit ||
                session.HasLoadError(pack, outfit))
            {
                continue;
            }

            LoadedOutfit? decoded = _pets.Select(pet => pet.Session)
                .FirstOrDefault(other => other.Pack == pack && other.Outfit?.Definition == outfit)?.Outfit;
            if (decoded is not null)
            {
                session.RestoreDecodedOutfit(pack, decoded);
                return true;
            }

            await session.SelectAsync(pack, outfit, _settings.HardwareAccelerationEnabled, token);
            if (session.Pack == pack && session.Outfit?.Definition == outfit)
            {
                return true;
            }
        }
        return false;
    }

    private static void RestorePetPosition(PetEntry pet, SavedPet? saved)
    {
        if (saved is not null)
        {
            pet.Window.Topmost = saved.Topmost;
            pet.Window.SetFlipped(saved.Flipped);
            pet.Window.SetPetInteraction(saved.AllowPetInteraction);
            pet.Window.SetFollowLeader(pet.Slot != 0 && saved.FollowLeader);
            pet.Window.SetBattleEasterEgg(saved.BattleEasterEggEnabled);
            ActivityArea activity = saved.Activity ?? new ActivityArea();
            pet.Window.SetActivityArea(Enum.IsDefined(activity.Scope) && Enum.IsDefined(activity.Corner)
                ? activity : new ActivityArea());
            if (pet.Window.HasOutfit && saved.Position is { } position &&
                double.IsFinite(position.X) && double.IsFinite(position.Y))
            {
                pet.Window.RestoreDesktopPosition(position);
            }
        }
        pet.Window.SetVisibilityPreference(saved?.Visible ?? true);
    }

    internal string? SaveDesktopConfiguration(string name)
    {
        if (!CanSaveDesktopConfiguration)
        {
            return "請先為所有小人選擇造型並等候載入完成。";
        }

        return SaveDesktopConfiguration(new DesktopConfiguration(name, CaptureDesktopLayout()));
    }

    internal string? ValidateDesktopConfigurationName(string name)
    {
        name = name.Trim();
        if (!DesktopConfiguration.IsValidName(name))
        {
            return $"請輸入 1 至 {DesktopConfiguration.MaxNameLength} 字元的配置名稱。";
        }
        if (_settings.DesktopConfigurations.Any(configuration =>
            StringComparer.OrdinalIgnoreCase.Equals(configuration.Name, name)))
        {
            return "已有同名配置，請使用另一個名稱。";
        }
        return null;
    }

    internal string? SaveDesktopConfiguration(DesktopConfiguration configuration)
    {
        if (ValidateDesktopConfigurationName(configuration.Name) is { } error)
        {
            return error;
        }
        if (!DesktopConfiguration.HasValidPets(configuration.Pets))
        {
            return "配置的小人槽位或造型識別碼無效。";
        }

        return SaveDesktopConfigurations(
            [.. _settings.DesktopConfigurations, configuration with { Name = configuration.Name.Trim() }]);
    }

    internal string? DeleteDesktopConfiguration(DesktopConfiguration configuration)
    {
        DesktopConfiguration[] remaining = _settings.DesktopConfigurations
            .Where(saved => !ReferenceEquals(saved, configuration)).ToArray();
        if (remaining.Length == _settings.DesktopConfigurations.Length)
        {
            return "找不到要刪除的配置。";
        }

        return SaveDesktopConfigurations(remaining);
    }

    private string? SaveDesktopConfigurations(DesktopConfiguration[] configurations)
    {
        PetSettings settings = _settings with { DesktopConfigurations = configurations };
        if (!_settingsStore.TrySave(settings))
        {
            return "無法寫入設定檔，請稍後再試。";
        }

        _settings = settings;
        ResourceCleanup.UpdateProtection(_settings);
        return null;
    }

    internal async Task<string?> ApplyDesktopConfigurationAsync(DesktopConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        if (!_desktopReady || _primary is null || ApplyingDesktopConfiguration)
        {
            return "桌面小人正在載入，請稍後再試。";
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_startup.Token, cancellationToken);
        CancellationToken token = operation.Token;
        ApplyingDesktopConfiguration = true;
        var outfits = new Dictionary<OutfitKey, PetSession>();
        try
        {
            _mainInterface?.Refresh();
            foreach (OutfitKey key in configuration.Pets.Select(pet => pet.Outfit).Distinct())
            {
                var session = new PetSession();
                outfits.Add(key, session);
                if (!await TryLoadOutfitAsync(session, key, token))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return token.IsCancellationRequested ? null : $"無法載入「{key.CharacterId} / {key.OutfitId}」，請確認角色資源。桌面維持原配置。";
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (token.IsCancellationRequested || _exiting)
            {
                return null;
            }

            // All outfits are ready before changing the active pets.
            Dictionary<int, PetEntry> existing = _pets.ToDictionary(pet => pet.Slot);
            var slots = configuration.Pets.Select(pet => pet.Slot).ToHashSet();
            foreach (PetEntry pet in existing.Values.Where(pet => !slots.Contains(pet.Slot)))
            {
                RemovePet(pet);
            }
            foreach (SavedPet saved in configuration.Pets.OrderBy(pet => pet.Slot))
            {
                if (!existing.TryGetValue(saved.Slot, out PetEntry? pet))
                {
                    pet = RegisterPet(new PetSession(), saved.Slot);
                    pet.Window.SetVisibilityPreference(false);
                }
                PetSession preloaded = outfits[saved.Outfit];
                pet.UnavailableStartupOutfit = null;
                pet.Session.RestoreDecodedOutfit(preloaded.Pack!, preloaded.Outfit!);
                RestorePetPosition(pet, saved);
            }

            SavePendingDesktop();
            return null;
        }
        finally
        {
            foreach (PetSession session in outfits.Values)
            {
                session.Dispose();
            }

            ApplyingDesktopConfiguration = false;
            if (!_exiting)
            {
                _mainInterface?.Refresh();
            }
        }
    }

    internal void SetRememberDesktop(bool enabled)
    {
        _settings = _settings with { RememberDesktopLayout = enabled, DesktopLayout = enabled ? _settings.DesktopLayout : [] };
        if (!SavePendingDesktop())
        {
            SaveSettings();
        }
    }

    internal void SetRotationEnabled(bool enabled)
    {
        _settings = _settings with { DailyRotationEnabled = enabled };
        RotationStatus = enabled ? "輪值在下次啟動時套用。" : string.Empty;
        SaveSettings();
    }

    internal void SetRotationCandidate(OutfitKey key, bool included)
    {
        OutfitKey[] remaining = _settings.RotationCandidates.Where(candidate => candidate != key).ToArray();
        _settings = _settings with { RotationCandidates = included ? [.. remaining, key] : remaining };
        SaveSettings();
    }

    private void RecordManualRotation(PetEntry pet, OutfitKey key)
    {
        if (pet != _primary || !_settings.DailyRotationEnabled)
        {
            return;
        }
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        _settings = _settings with { DailyOutfit = new DailyOutfit(today, key) };
        RotationStatus = $"今日保留手動選擇「{pet.Session.Outfit!.Definition.DisplayName}」。";
        SaveSettings();
    }

    private void ScheduleDesktopSave()
    {
        if (!_desktopReady || _exiting || !_settings.RememberDesktopLayout)
        {
            return;
        }
        if (_desktopSave is null)
        {
            _desktopSave = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _desktopSave.Tick += (_, _) => SavePendingDesktop();
        }
        _desktopSave.Start();
    }

    private bool SavePendingDesktop()
    {
        _desktopSave?.Stop();
        if (!_desktopReady || !_settings.RememberDesktopLayout || _exiting || _primary is null)
        {
            return false;
        }

        SavedPet[] layout = CaptureDesktopLayout(_settings.DesktopLayout);
        if (layout.SequenceEqual(_settings.DesktopLayout))
        {
            return false;
        }
        _settings = _settings with { DesktopLayout = layout };
        SaveSettings();
        return true;
    }

    private SavedPet[] CaptureDesktopLayout(SavedPet[]? previousLayout = null)
    {
        var layout = new List<SavedPet>();
        foreach (PetEntry pet in Pets)
        {
            SavedPet? previous = previousLayout?.FirstOrDefault(saved => saved.Slot == pet.Slot);
            if (pet.Session is { Pack: { } pack, Outfit: { } outfit })
            {
                layout.Add(new SavedPet(pet.Slot, pet.UnavailableStartupOutfit ?? new OutfitKey(pack.Id, outfit.Definition.Id),
                    pet.Window.CaptureDesktopPosition() ?? previous?.Position,
                    pet.Window.Topmost, pet.Window.WantsVisible, pet.Window.Activity, pet.Window.AllowPetInteraction,
                    pet.Window.SavedFacing, pet.Window.FollowLeader, pet.Window.BattleEasterEggEnabled));
            }
            else if (previous is not null)
            {
                layout.Add(previous with
                {
                    Visible = pet.Window.WantsVisible,
                    Topmost = pet.Window.Topmost,
                    Activity = pet.Window.Activity,
                    AllowPetInteraction = pet.Window.AllowPetInteraction,
                    Flipped = pet.Window.SavedFacing,
                    FollowLeader = pet.Window.FollowLeader,
                    BattleEasterEggEnabled = pet.Window.BattleEasterEggEnabled
                });
            }
        }
        return [.. layout];
    }

    private void SaveSettings()
    {
        ResourceCleanup.UpdateProtection(_settings);
        if (!_settingsStore.TrySave(_settings))
        {
            _tray?.ShowSettingsSaveError();
        }
    }
}
