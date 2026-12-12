using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using ArkPet.Windows.Media;
using Microsoft.Win32;
using Point = System.Drawing.Point;
using Screen = System.Windows.Forms.Screen;
using ScaleAnchor = System.Windows.Point;
using WindowBounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow : Window
{
    private const int CornerMarginDip = 16;
    private const double DefaultSizeDip = 160;
    private const double DefaultRestingHeightDip = 90;
    private const double MaxArtworkScale = 1.5;
    private const int GesturePollIntervalMs = 8;
    private const int EffectPaddingDip = 16;
    private readonly FramePlayer _player;
    private readonly PetVoicePlayer _voice;
    private readonly int _placementSlot;
    private readonly PortalArtwork? _portalArtwork;
    private string? _voiceCharacterId;
    private HwndSource? _source;
    private IntPtr _handle;
    private bool _atPrimaryCorner = true;
    private Press? _press;
    private Timer? _gestureTimer;
    private bool _dragging;
    private DesktopScenario _scenario;
    private bool _automaticPassThrough;

    internal event EventHandler? DesktopStateChanged;
    internal event EventHandler? DragCompleted;
    internal event EventHandler? PetTouched;
    internal Func<int>? GetTrustVoiceRank { get; set; }
    internal bool WantsVisible { get; private set; } = true;
    internal bool ScenarioHidden => _scenario == DesktopScenario.Hidden;
    internal bool WalkEnabled => Settings.FreeModeEnabled && _scenario == DesktopScenario.Daily;
    internal bool EffectiveInteractionEnabled => Settings.InteractionEnabled && !_automaticPassThrough;
    private bool _placementCheckPending;
    private bool _topmostCheckQueued;
    private DispatcherTimer? _topmostMonitor;
    private ScaleAnchor _scaleAnchor = new(0.5, 0.91);
    private Rect _artworkBounds = new(0, 0, 1, 1);
    private double _artworkScale = 1;
    private int _effectPadding;
    private bool _windowsDarkTheme;
    private (int Outline, int Shadow) _artworkEffects;

    public PetWindow() : this(0)
    {
    }

    internal PetWindow(int placementSlot, string? voiceRoot = null, PortalArtwork? portalArtwork = null)
    {
        _placementSlot = placementSlot;
        _portalArtwork = portalArtwork;
        _movement = new PetMovement(IsWithinReach);
        InitializeComponent();
        _player = new FramePlayer(CharacterImage, Breeze);
        _movement.GoalStopped += RestAfterGoal;
        _player.ManualActionChanged += NotifyManualActionChanged;
        _voice = new PetVoicePlayer(SetVoiceSubtitle, voiceRoot);
        ContextMenu.Opened += (_, _) =>
        {
            CancelPortalTrip();
            PauseRoaming();
            ClearMusicRhythm();
            RefreshManualActionMenu();
        };
        ConfigurePinMenu(PinWindowItem);
        VoiceBubble.CustomPopupPlacementCallback = PlaceVoiceBubble;
        MusicPopup.CustomPopupPlacementCallback = PlaceMusicPopup;
        LocationChanged += (_, _) => RepositionOverlays();
        SizeChanged += (_, _) => RepositionOverlays();

        IsVisibleChanged += UpdateVisibility;

        ApplySettings(Settings);
        _player.SetMovementModes(WalkEnabled, Settings.PhysicsModeEnabled);
    }

    private PetSettings Settings { get; set; } = new();

    internal void ApplySettings(PetSettings settings)
    {
        bool interactionChanged = Settings.InteractionEnabled != settings.InteractionEnabled;
        bool languageChanged = Settings.VoiceLanguage != settings.VoiceLanguage ||
            Settings.SubtitleLanguage != settings.SubtitleLanguage;
        bool physicsModeChanged = Settings.PhysicsModeEnabled != settings.PhysicsModeEnabled;
        bool sizeChanged = Settings.SizePercent != settings.SizePercent;
        bool movementModesChanged = Settings.FreeModeEnabled != settings.FreeModeEnabled || physicsModeChanged;
        if (physicsModeChanged || sizeChanged ||
            (movementModesChanged && _movement.Activity is DesktopActivity.Race or DesktopActivity.Furniture))
        {
            EndDesktopActivity();
            BreakStack();
        }
        Settings = settings;
        if (interactionChanged)
        {
            ApplyInteractionMode();
        }

        if (languageChanged)
        {
            ApplyVoiceSettings();
        }

        ApplySubtitleAppearance();

        RefreshArtworkEffects();

        _voice.SetVolume(settings.VoiceVolumePercent);
        _player.FramesPerSecond = settings.AnimationFps;
        _player.IdleLoopsPerAction = settings.IdleLoopsPerAction;
        ResizePet();
        if (physicsModeChanged)
        {
            ResetPhysicsPosition();
        }

        if (movementModesChanged)
        {
            PauseRoaming();
            _player.SetMovementModes(WalkEnabled, settings.PhysicsModeEnabled);
            RefreshRoaming();
        }
    }

    private void ApplyArtworkEffects(int outline, int shadow)
    {
        OutlineLayer.Effect = outline == 0 ? null : new DropShadowEffect
        {
            Color = Colors.White,
            ShadowDepth = 0,
            BlurRadius = 2 + outline * 2,
            Opacity = 1,
            RenderingBias = RenderingBias.Performance
        };
        ShadowLayer.Effect = shadow == 0 ? null : new DropShadowEffect
        {
            Color = Colors.Black,
            Direction = 270,
            ShadowDepth = 3,
            BlurRadius = 9,
            Opacity = 0.2 + shadow * 0.2,
            RenderingBias = RenderingBias.Performance
        };
    }

    internal void SetWindowsDarkTheme(bool dark)
    {
        _windowsDarkTheme = dark;
        if (Settings.FollowWindowsAppearance && RefreshArtworkEffects())
        {
            ResizePet();
        }
    }

    private bool RefreshArtworkEffects()
    {
        (int outline, int shadow) = Settings.FollowWindowsAppearance
            ? (_windowsDarkTheme ? (3, 1) : (1, 3)) : (Settings.OutlineLevel, Settings.ShadowLevel);
        if (_artworkEffects == (outline, shadow))
        {
            return false;
        }
        _artworkEffects = (outline, shadow);
        ApplyArtworkEffects(outline, shadow);
        return true;
    }

    private void ApplyInteractionMode()
    {
        bool enabled = EffectiveInteractionEnabled;
        ContextMenuService.SetIsEnabled(this, enabled);

        if (_handle != IntPtr.Zero)
        {
            NativeMethods.SetPassiveInput(_handle, !enabled);
        }

        if (!enabled)
        {
            StopGesture();
            ContextMenu.IsOpen = false;
            _voice.Stop();
            _player.CancelReaction();
        }
    }

    internal void SetVoiceCharacter(string characterId)
    {
        if (_voiceCharacterId != characterId)
        {
            _voiceCharacterId = characterId;
            ApplyVoiceSettings();
        }
    }

    internal event Action<string, PetVoicePlayer.VoiceLine> VoicePlayed
    {
        add => _voice.LinePlayed += value;
        remove => _voice.LinePlayed -= value;
    }

    internal void ApplyVoiceFavorites(PetSettings settings) => Settings = Settings with
    {
        VoiceFavorites = settings.VoiceFavorites,
        PreferFavoriteVoices = settings.PreferFavoriteVoices
    };

    internal void StopVoice() => _voice.Stop();

    private void ApplyVoiceSettings()
    {
        _voice.Configure(_voiceCharacterId, Settings.VoiceLanguage, Settings.SubtitleLanguage);
    }

    internal void SetOutfit(LoadedOutfit outfit)
    {
        EndDesktopActivity();
        BreakStack();
        EndAutoYield(restore: true);
        CancelGoalWalk();
        WakeIdleCompanion();
        ClearActivityBubble(_activityBubbleToken);
        ClearMusicRhythm();
        ScaleAnchor previousAnchor = GetResizeAnchor();
        ResetPhysicsPosition();
        _scaleAnchor = outfit.Anchor;
        Rect artwork = outfit.RestingBounds;
        _artworkBounds = artwork.IsEmpty ? new Rect(0, 0, 1, 1) : artwork;
        // Limit canvas growth for sparse assets and fit wide idle poses within one placement slot.
        _artworkScale = artwork.IsEmpty ? 1 : Math.Min(MaxArtworkScale,
            Math.Min(DefaultRestingHeightDip / (DefaultSizeDip * artwork.Height), 1 / artwork.Width));
        ResizePet(previousAnchor);

        _player.SetOutfit(outfit, IsVisible);
        RefreshRoaming();
        if (IsVisible)
        {
            QueuePlacementCheck();
        }
    }

    internal void AddWardrobeCommand(Action open)
    {
        WardrobeItem.Visibility = Visibility.Visible;
        WardrobeItem.Click += (_, _) => open();
    }

    internal void AddMainInterfaceCommand(Action open) => MainInterfaceItem.Click += (_, _) => open();

    internal void AddSettingsCommand(Action open) => SettingsItem.Click += (_, _) => open();

    internal void AddTreatCommands(Action<TreatKind> drop)
    {
        OriginiumTreatItem.Click += (_, _) => drop(TreatKind.Originium);
        SanityTreatItem.Click += (_, _) => drop(TreatKind.Sanity);
        SnackTreatItem.Click += (_, _) => drop(TreatKind.Snack);
    }

    internal void AddPetCommands(Action add, Action? remove)
    {
        AddPetItem.Click += (_, _) => add();
        if (remove is not null)
        {
            RemovePetItem.Visibility = Visibility.Visible;
            RemovePetItem.Click += (_, _) => remove();
        }
    }

    internal bool IsFlipped => FacingTransform.ScaleX < 0;

    internal void TurnAround() => SetFlipped(!IsFlipped);

    internal void SetFlipped(bool flipped)
    {
        if (IsFlipped == flipped)
        {
            return;
        }
        PauseRoaming();
        FacingTransform.ScaleX = flipped ? -1 : 1;
        ApplyPinnedPlacement();
        RepositionMusicPopup();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TurnPet(object sender, RoutedEventArgs e) => TurnAround();

    internal bool HasOutfit => _player.HasOutfit;

    internal void SetScenario(DesktopScenario scenario, bool automaticPassThrough = false)
    {
        if (_automaticPassThrough != automaticPassThrough)
        {
            _automaticPassThrough = automaticPassThrough;
            ApplyInteractionMode();
            if (automaticPassThrough)
            {
                EndDesktopActivity();
                BreakStack();
            }
        }

        if (_scenario == scenario)
        {
            return;
        }

        _scenario = scenario;
        if (scenario != DesktopScenario.Daily)
        {
            ClearMusicRhythm();
            _player.CancelBattle();
            EndDesktopActivity();
            BreakStack();
            EndAutoYield(restore: true);
        }
        if (scenario == DesktopScenario.Focus)
        {
            ClearActivityBubble(_activityBubbleToken);
            StopVoice();
        }
        _player.SetMovementModes(WalkEnabled, Settings.PhysicsModeEnabled);
        PauseRoaming();
        RefreshRoaming();
        ApplyPetVisibility();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void SetVisibilityPreference(bool visible)
    {
        if (visible && HasOutfit)
        {
            ShowPet();
            return;
        }

        WantsVisible = visible;
        if (!visible)
        {
            EndAutoYield(restore: true);
        }
        ApplyPetVisibility();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ShowPet(bool resetPosition = false)
    {
        if (!_player.HasOutfit)
        {
            return;
        }

        WantsVisible = true;
        StopGesture();
        PauseRoaming();
        new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetPassiveInput(_handle, !EffectiveInteractionEnabled);
        if (resetPosition)
        {
            ResetPrimaryCornerPlacement();
        }

        ApplyPetVisibility(bringForward: true);
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void MoveToPrimaryCorner()
    {
        if (HasOutfit)
        {
            new WindowInteropHelper(this).EnsureHandle();
        }

        StopGesture();
        PauseRoaming();
        ResetPrimaryCornerPlacement();
        ApplyPetVisibility();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ResetPrimaryCornerPlacement()
    {
        EndDesktopActivity(restore: false);
        BreakStack();
        EndScreenEdgeActivity(restore: false);
        ClearWindowPin();
        EndAutoYield(restore: false);
        CancelGoalWalk();
        _atPrimaryCorner = true;
        ResetPhysicsPosition();
        RefreshRoaming();
        RecoverPlacement();
    }

    private void ApplyPetVisibility(bool bringForward = false)
    {
        if (!WantsVisible || ScenarioHidden || PinHidesPet)
        {
            EndDesktopActivity();
            BreakStack();
            if (IsVisible)
            {
                Hide();
            }
            return;
        }

        if (!HasOutfit || (IsVisible && !bringForward))
        {
            return;
        }

        if (!IsVisible)
        {
            new WindowInteropHelper(this).EnsureHandle();
            RecoverPlacement();
            Show();
        }
        RecoverPlacement();
        NativeMethods.EnsureTopmost(_handle, Topmost);
        NativeMethods.BringForward(_handle, Topmost);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_handle);
        _source.AddHook(WindowMessage);
        NativeMethods.SetPassiveInput(_handle, !EffectiveInteractionEnabled);
        SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        _topmostMonitor?.Stop();
        _player.ManualActionChanged -= NotifyManualActionChanged;
        EndDesktopActivity(restore: false);
        ClearWindowPin();
        StopGesture();
        StopRoaming();
        _voice.Stop();
        ClearActivityBubble(_activityBubbleToken);
        ClearMusicRhythm();
        _player.Stop();
        SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
        _source?.RemoveHook(WindowMessage);
        _handle = IntPtr.Zero;
        base.OnClosed(e);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == TopmostProperty)
        {
            QueueTopmostCheck();
            UpdateTopmostMonitor();
            DesktopStateChanged?.Invoke(this, EventArgs.Empty);
            if (VoiceBubble?.IsOpen == true)
            {
                ConfigureVoiceBubble(this, EventArgs.Empty);
            }
            if (MusicPopup?.IsOpen == true)
            {
                ConfigureMusicPopup(this, EventArgs.Empty);
            }
        }
    }

    private void UpdateTopmostMonitor()
    {
        if (!IsVisible || !Topmost)
        {
            _topmostMonitor?.Stop();
            return;
        }

        if (_topmostMonitor is null)
        {
            _topmostMonitor = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _topmostMonitor.Tick += CheckTopmostOrder;
        }
        _topmostMonitor.Start();
    }

    private void CheckTopmostOrder(object? sender, EventArgs e)
    {
        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return;
        }

        // Another window can move ahead without changing this window's WS_EX_TOPMOST flag.
        Rect artwork = GetArtworkRect(bounds);
        var pixels = System.Drawing.Rectangle.FromLTRB((int)Math.Floor(artwork.Left), (int)Math.Floor(artwork.Top),
            (int)Math.Ceiling(artwork.Right), (int)Math.Ceiling(artwork.Bottom));
        if (!NativeMethods.IsTopmost(_handle) || NativeMethods.IsCoveredByTopmostWindow(_handle, pixels))
        {
            NativeMethods.BringForward(_handle, topmost: true);
        }
    }

    private void QueueTopmostCheck()
    {
        if (_topmostCheckQueued || _handle == IntPtr.Zero || !IsVisible ||
            NativeMethods.IsTopmost(_handle) == Topmost)
        {
            return;
        }

        // Let WPF and Win32 finish the current z-order change before restoring the requested state.
        _topmostCheckQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            if (_handle != IntPtr.Zero && IsVisible)
            {
                NativeMethods.EnsureTopmost(_handle, Topmost);
            }

            _topmostCheckQueued = false;
        });
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.MouseActivate)
        {
            handled = true;
            return NativeMethods.NoActivate;
        }

        if (message == NativeMethods.WindowPositionChanged)
        {
            QueueTopmostCheck();
        }

        if ((message == NativeMethods.DpiChanged && _press is null) ||
            (message == NativeMethods.SettingChange && wParam == NativeMethods.SetWorkArea))
        {
            QueuePlacementCheck();
        }

        return IntPtr.Zero;
    }

    private void DisplaySettingsChanged(object? sender, EventArgs e) => QueuePlacementCheck();

    private void QueuePlacementCheck()
    {
        // WPF applies the suggested DPI size before the queued placement check runs.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_handle == IntPtr.Zero || !IsVisible)
            {
                DesktopStateChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (_press is null)
            {
                PauseRoaming();
                RecoverPlacement();
            }
            else
            {
                _placementCheckPending = true;
            }
            DesktopStateChanged?.Invoke(this, EventArgs.Empty);
            RepositionOverlays();
        });
    }

    private void RepositionOverlays()
    {
        RepositionVoiceBubble();
        RepositionMusicPopup();
    }

    private void RecoverPlacement()
    {
        if (IsPinned)
        {
            ApplyPinnedPlacement();
            return;
        }

        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return;
        }

        if (!_atPrimaryCorner && ArtworkOverlapsDisplay(bounds))
        {
            return;
        }

        if (Screen.PrimaryScreen is { } primary)
        {
            // Keep the corner anchor through the DPI change if this move crosses monitors.
            _atPrimaryCorner = true;
            double dpiScale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
            int gap = (int)Math.Round(CornerMarginDip * dpiScale);
            double padding = _effectPadding * dpiScale;
            int slotSize = (int)Math.Ceiling(BaseSizeDip * dpiScale + 2 * padding);
            int stride = slotSize + gap;
            var work = NativeMethods.GetWorkingArea(primary.Bounds.Location) ?? primary.WorkingArea;
            int columns = Math.Max(1, (work.Width - gap) / stride);
            int rows = Math.Max(1, (work.Height - gap) / stride);
            double slotCenterX = Math.Max(work.Left, work.Right - (_placementSlot % columns + 1) * stride) + slotSize / 2.0;
            double slotCenterY = Math.Max(work.Top, work.Bottom - (_placementSlot / columns % rows + 1) * stride) + slotSize / 2.0;

            // Center visible artwork in each shared slot regardless of the canvas size.
            double artworkCenterX = _artworkBounds.X + _artworkBounds.Width / 2;
            double artworkCenterY = _artworkBounds.Y + _artworkBounds.Height / 2;
            if (FacingTransform.ScaleX < 0)
            {
                artworkCenterX = 1 - artworkCenterX;
            }

            int x = (int)Math.Round(slotCenterX - padding - artworkCenterX * (bounds.Width - 2 * padding));
            int y = (int)Math.Round(slotCenterY - padding - artworkCenterY * (bounds.Height - 2 * padding));
            MovePet(bounds, x, y);
        }
    }

    private Rect GetArtworkRect(WindowBounds bounds)
    {
        double padding = _effectPadding * NativeMethods.GetDpiForWindow(_handle) / 96.0;
        double width = bounds.Width - 2 * padding;
        double height = bounds.Height - 2 * padding;
        double artworkX = FacingTransform.ScaleX < 0 ? 1 - _artworkBounds.Right : _artworkBounds.X;
        return new Rect(bounds.Left + padding + artworkX * width,
            bounds.Top + padding + _artworkBounds.Y * height,
            _artworkBounds.Width * width, _artworkBounds.Height * height);
    }

    private bool ArtworkOverlapsDisplay(WindowBounds bounds)
    {
        Rect artwork = GetArtworkRect(bounds);
        return Screen.AllScreens.Any(screen =>
        {
            var display = screen.Bounds;
            return artwork.Left < display.Right && artwork.Right > display.Left &&
                artwork.Top < display.Bottom && artwork.Bottom > display.Top;
        });
    }

    private double BaseSizeDip => DefaultSizeDip * Settings.SizePercent / PetSettings.DefaultSize;

    private ScaleAnchor GetResizeAnchor() => new(
        FacingTransform.ScaleX < 0 ? 1 - _scaleAnchor.X : _scaleAnchor.X,
        Settings.PhysicsModeEnabled ? _artworkBounds.Bottom : _scaleAnchor.Y);

    private void ResizePet(ScaleAnchor? previousAnchor = null)
    {
        int padding = _artworkEffects.Outline > 0 || _artworkEffects.Shadow > 0 ? EffectPaddingDip : 0;
        double windowSize = BaseSizeDip * _artworkScale + 2 * padding;
        if (previousAnchor is null && Width == windowSize && Height == windowSize && _effectPadding == padding)
        {
            return;
        }

        StopGesture();
        PauseRoaming();
        _voice.Stop();
        WindowBounds previous = default;
        bool keepAnchor = !_atPrimaryCorner && NativeMethods.GetWindowRect(_handle, out previous);

        int oldPadding = _effectPadding;
        _effectPadding = padding;
        ArtworkCanvas.Margin = new Thickness(padding);
        Width = windowSize;
        Height = windowSize;

        if (keepAnchor && NativeMethods.GetWindowRect(_handle, out WindowBounds resized))
        {
            ScaleAnchor anchor = GetResizeAnchor();
            ScaleAnchor oldAnchor = previousAnchor ?? anchor;
            double dpiScale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
            double oldPaddingPixels = oldPadding * dpiScale;
            double paddingPixels = padding * dpiScale;
            int x = previous.Left + (int)Math.Round(oldPaddingPixels + (previous.Width - 2 * oldPaddingPixels) * oldAnchor.X
                - paddingPixels - (resized.Width - 2 * paddingPixels) * anchor.X);
            int y = previous.Top + (int)Math.Round(oldPaddingPixels + (previous.Height - 2 * oldPaddingPixels) * oldAnchor.Y
                - paddingPixels - (resized.Height - 2 * paddingPixels) * anchor.Y);
            MovePet(resized, x, y);
        }

        if (_handle != IntPtr.Zero)
        {
            RecoverPlacement();
        }
    }

    private void MovePet(WindowBounds bounds, int x, int y)
    {
        if (x != bounds.Left || y != bounds.Top)
        {
            NativeMethods.MoveWindow(_handle, x, y);
        }
    }

    private void StartGesture(object sender, MouseButtonEventArgs e)
    {
        if (!EffectiveInteractionEnabled || _handle == IntPtr.Zero || _press is not null ||
            !NativeMethods.GetCursorPos(out Point cursor))
        {
            return;
        }

        CancelPortalTrip();
        _player.CancelBattle();
        uint dpi = NativeMethods.GetDpiForWindow(_handle);
        int primaryButton = NativeMethods.GetSystemMetrics(NativeMethods.SwapButton) == 0
            ? NativeMethods.LeftButton : NativeMethods.RightButton;

        var press = new Press(cursor, primaryButton,
            NativeMethods.GetSystemMetricsForDpi(NativeMethods.DragWidth, dpi),
            NativeMethods.GetSystemMetricsForDpi(NativeMethods.DragHeight, dpi));
        _press = press;
        ClearMusicRhythm();
        WakeIdleCompanion();

        // Poll screen coordinates even when the pointer outruns the visible part of the window.
        _gestureTimer = new Timer(_ => QueueGestureUpdate(press), null, 0, GesturePollIntervalMs);
        e.Handled = true;
    }

    private void QueueGestureUpdate(Press press)
    {
        // Coalesce timer ticks so a busy UI always reads the latest cursor position.
        if (Interlocked.Exchange(ref press.UpdateQueued, 1) == 0)
        {
            Dispatcher.InvokeAsync(() => PollGesture(press), DispatcherPriority.Render);
        }
    }

    private async void PollGesture(Press press)
    {
        Volatile.Write(ref press.UpdateQueued, 0);
        if (!ReferenceEquals(press, _press))
        {
            return;
        }

        if (!NativeMethods.GetCursorPos(out Point cursor))
        {
            StopGesture();
            return;
        }

        if (NativeMethods.GetAsyncKeyState(press.PrimaryButton) >= 0)
        {
            await CompleteGestureAsync(press, cursor);
            return;
        }

        UpdateDrag(press, cursor);
    }

    private async void EndGesture(object sender, MouseButtonEventArgs e)
    {
        if (_press is { } press && NativeMethods.GetCursorPos(out Point cursor))
        {
            e.Handled = true;
            await CompleteGestureAsync(press, cursor);
        }
    }

    private async Task CompleteGestureAsync(Press press, Point cursor)
    {
        UpdateDrag(press, cursor);
        bool dragged = _dragging;
        bool touched = !dragged && NativeMethods.WindowFromPoint(cursor) == _handle;
        StopGesture();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);

        if (dragged)
        {
            bool hasVelocity = press.Motion.TryGetVelocity(out double x, out double y);
            if (TryPlaceOnPet(hasVelocity ? Math.Sqrt(x * x + y * y) : 0) ||
                !hasVelocity || !TryStartThrow(x, y))
            {
                DragCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
        if (touched && _player.HasOutfit)
        {
            PetTouched?.Invoke(this, EventArgs.Empty);
            _player.React(keepWalking: _movement.KeepWalkingOnTap(_walk is not null, _player.CanWalk));
            if (_scenario != DesktopScenario.Focus)
            {
                await _voice.PlayRandomAsync(Settings.PreferFavoriteVoices
                    ? Settings.VoiceFavorites
                    : [], trustRank: GetTrustVoiceRank?.Invoke() ?? 0);
            }
        }
    }

    private void UpdateDrag(Press press, Point cursor)
    {
        if (!_dragging && (Math.Abs(cursor.X - press.Start.X) >= press.DragWidth ||
            Math.Abs(cursor.Y - press.Start.Y) >= press.DragHeight))
        {
            _dragging = true;
            PauseRoaming();
            EndDesktopActivity(restore: false);
            BreakStack();
            if (ClearWindowPin() is not null)
            {
                RefreshRoaming();
            }
            EndAutoYield(restore: false);
            CancelGoalWalk();
            ResetPhysicsPosition();
            if (Settings.PhysicsModeEnabled)
            {
                _player.SetRoamingAction(RoamingAction.Idle);
            }
        }

        if (_dragging && NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            // Continue from the position WPF applied if a per-monitor DPI change resized the window.
            int x = bounds.Left + (cursor.X - press.LastCursor.X);
            int y = bounds.Top + (cursor.Y - press.LastCursor.Y);
            if (cursor != press.LastCursor && NativeMethods.MoveWindow(_handle, x, y, deferErase: true))
            {
                _atPrimaryCorner = false;
                press.LastCursor = cursor;
            }
            if (Settings.PhysicsModeEnabled && NativeMethods.GetWindowRect(_handle, out WindowBounds moved))
            {
                press.Motion.Record(GetFeet(moved), NativeMethods.GetDpiForWindow(_handle));
            }
        }
    }

    private void StopGesture()
    {
        _gestureTimer?.Dispose();
        _gestureTimer = null;
        _press = null;
        _dragging = false;
        if (_placementCheckPending)
        {
            _placementCheckPending = false;
            QueuePlacementCheck();
        }
    }

    private void UpdateVisibility(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateTopmostMonitor();
        if (IsVisible)
        {
            _player.Start();
        }
        else
        {
            WakeIdleCompanion();
            StopGesture();
            _voice.Stop();
            ClearActivityBubble(_activityBubbleToken);
            ClearMusicRhythm();
            _player.Stop();
        }

        RefreshRoaming();
    }

    private void HidePet(object sender, RoutedEventArgs e) => SetVisibilityPreference(false);

    private sealed record Press(Point Start, int PrimaryButton, int DragWidth, int DragHeight)
    {
        internal Point LastCursor { get; set; } = Start;
        internal DragMotion Motion { get; } = new();
        internal int UpdateQueued;
    }
}
