using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Media;

internal enum RoamingAction
{
    Idle,
    Walk,
    Sleep,
    Sit
}

internal sealed class FramePlayer
{
    private const double ActionTransitionSeconds = 0.16;
    private const double TouchTransitionSeconds = 0.10;
    private const double PresentationToleranceFrames = 0.125;
    private const int PlaybackSizeStep = 16;
    private const int MaximumPlaybackSize = 1024;
    private readonly PetAnimationSurface _image;
    private readonly FrameworkElement _breeze;
    private LoadedOutfit? _outfit;
    private SpinePlayback? _spine;
    private int _requestedPlaybackSize;
    private long _playbackSizeChanged;
    private FrameClip? _clip;
    private FrameTransition? _transition;
    private TimeSpan? _lastRenderingTime;
    private TimeSpan? _clipRenderingStart;
    private long _clipStartedAt;
    private long _elapsedSourceFrames;
    private long? _breezeStarted;
    private bool _playingTouch;
    private bool _playingManualInteraction;
    private bool _suspendManualAction;
    private ManualPetAction _manualAction;
    private RoamingAction _roamingAction;
    private bool _freeMode;
    private bool _physicsMode;
    private int _index;
    private int _idleClipIndex;
    private int _idleLoopsPerAction = PetSettings.DefaultIdleLoopsPerAction;
    private long _nextIdleChoiceLoop;

    internal FramePlayer(PetAnimationSurface image, FrameworkElement breeze)
    {
        _image = image;
        _breeze = breeze;
    }

    internal bool HasOutfit => _outfit is not null;
    internal bool HasManualLoop => _manualAction != ManualPetAction.Free;
    private bool IsManualLoopActive => HasManualLoop && !_suspendManualAction;
    internal ManualPetAction SelectedManualAction => _playingManualInteraction
        ? ManualPetAction.Interact : _manualAction;
    internal event EventHandler? ManualActionChanged;
    internal Point? HeadTop => _clip?.HeadTop ?? _outfit?.Idle.HeadTop;
    internal bool HasTouchAnimation => _outfit?.Touch is not null;
    internal bool HasBattleAnimation => _outfit is { Attack: not null } or { Skill: not null };
    internal bool IsPlayingBattle => _playingTouch && !_playingManualInteraction && _clip is not null &&
        (ReferenceEquals(_clip, _outfit?.Attack) || ReferenceEquals(_clip, _outfit?.Skill));
    internal bool CanWalk => _outfit?.Move is not null;
    internal bool CanSleep => _outfit?.Sleep is not null;
    internal bool CanSit => _outfit?.Sit is not null;
    internal bool IsRestingPose => _roamingAction is RoamingAction.Sit or RoamingAction.Sleep;
    internal bool IsPlayingReactionClip => _playingTouch;
    internal bool IsReacting => _playingTouch || _breezeStarted is not null;
    internal bool MoveFacesLeft => _outfit?.Definition.MoveFacesLeft == true;
    internal int FramesPerSecond { get; set; } = PetSettings.DefaultAnimationFps;
    internal int IdleLoopsPerAction
    {
        get => _idleLoopsPerAction;
        set
        {
            if (_idleLoopsPerAction == value)
            {
                return;
            }

            _idleLoopsPerAction = value;
            if (_clip is { } clip && !_playingTouch && !IsManualLoopActive && !_freeMode && !_physicsMode)
            {
                long completedLoops = _elapsedSourceFrames / clip.Frames.Length;
                _nextIdleChoiceLoop = completedLoops + PickIdleLoopCount();
            }
        }
    }

    internal void SetMovementModes(bool freeMode, bool physicsMode)
    {
        _freeMode = freeMode;
        _physicsMode = physicsMode;
        if ((physicsMode || freeMode) && _outfit is { } outfit && _idleClipIndex != 0)
        {
            _idleClipIndex = 0;
            if (!_playingTouch && _clip is not null)
            {
                BeginClip(GetManualClip(outfit) ?? outfit.Idle, playingTouch: false, Stopwatch.GetTimestamp());
            }
        }
    }

    internal bool SupportsManualAction(ManualPetAction action) =>
        _outfit is { } outfit && PetActionOption.GetClip(outfit, action) is not null;

    internal IEnumerable<PetActionOption> ManualActions => _outfit is { } outfit
        ? PetActionOption.ForOutfit(outfit, includeFree: true) : [];

    internal void SetManualLoop(ManualPetAction action)
    {
        ManualPetAction previous = SelectedManualAction;
        if (previous == action)
        {
            return;
        }

        _manualAction = action;
        _idleClipIndex = 0;
        if (_clip is not null && _outfit is { } outfit)
        {
            FrameClip clip = GetRestingClip(outfit);
            if (_playingTouch || !ReferenceEquals(_clip, clip))
            {
                BeginClip(clip, playingTouch: false, Stopwatch.GetTimestamp());
            }
        }
        NotifyManualActionChanged(previous);
    }

    internal bool PlayManualInteraction()
    {
        if (_clip is null || _outfit?.Touch is not { } touch)
        {
            return false;
        }
        if (_playingManualInteraction)
        {
            return true;
        }

        ManualPetAction previous = SelectedManualAction;
        BeginClip(touch, playingTouch: true, Stopwatch.GetTimestamp(), manualInteraction: true);
        NotifyManualActionChanged(previous);
        return true;
    }

    internal void SuspendManualAction(bool suspended)
    {
        if (_suspendManualAction == suspended)
        {
            return;
        }

        ManualPetAction previous = SelectedManualAction;
        _suspendManualAction = suspended;
        if ((HasManualLoop || _playingManualInteraction) &&
            _clip is not null && _outfit is { } outfit && (!_playingTouch || _playingManualInteraction))
        {
            FrameClip clip = GetRestingClip(outfit);
            if (_playingManualInteraction || !ReferenceEquals(_clip, clip))
            {
                BeginClip(clip, playingTouch: false, Stopwatch.GetTimestamp());
            }
        }
        NotifyManualActionChanged(previous);
    }

    private void NotifyManualActionChanged(ManualPetAction previous)
    {
        if (SelectedManualAction != previous)
        {
            ManualActionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void SetRoamingAction(RoamingAction action)
    {
        if (_roamingAction == action || _clip is null || _outfit is not { } outfit)
        {
            return;
        }

        _roamingAction = action;
        _idleClipIndex = 0;
        FrameClip clip = GetRestingClip(outfit);
        if (!_playingTouch && !ReferenceEquals(_clip, clip))
        {
            BeginClip(clip, playingTouch: false, Stopwatch.GetTimestamp());
        }
    }

    private FrameClip? GetManualClip(LoadedOutfit outfit) => IsManualLoopActive
        ? PetActionOption.GetClip(outfit, _manualAction) : null;

    private FrameClip GetRestingClip(LoadedOutfit outfit) => GetManualClip(outfit) ?? (_roamingAction switch
    {
        RoamingAction.Walk => outfit.Move ?? outfit.Idle,
        RoamingAction.Sleep => outfit.Sleep ?? outfit.Sit ?? outfit.Idle,
        RoamingAction.Sit => outfit.Sit ?? outfit.Idle,
        _ => outfit.IdleClips[_idleClipIndex]
    });

    internal void CancelReaction()
    {
        _breezeStarted = null;
        _breeze.Opacity = 0;
        if (_playingTouch)
        {
            ManualPetAction previous = SelectedManualAction;
            StopAnimation();
            Start();
            NotifyManualActionChanged(previous);
        }
    }

    internal void SetOutfit(LoadedOutfit outfit, bool visible)
    {
        ManualPetAction previous = SelectedManualAction;
        StopPlayback();
        _outfit = outfit;
        if (!SupportsManualAction(_manualAction))
        {
            _manualAction = ManualPetAction.Free;
        }
        _idleClipIndex = 0;
        if (visible)
        {
            Start();
        }
        else
        {
            _image.ShowFrame(outfit.Idle.Frames[0]);
        }
        NotifyManualActionChanged(previous);
    }

    internal void Start()
    {
        if (_clip is null && _outfit is { } outfit)
        {
            _idleClipIndex = 0;
            BeginClip(GetRestingClip(outfit), playingTouch: false, Stopwatch.GetTimestamp());
            CompositionTarget.Rendering += UpdateFrame;
        }
    }

    internal void Stop()
    {
        ManualPetAction previous = SelectedManualAction;
        StopPlayback();
        NotifyManualActionChanged(previous);
    }

    private void StopPlayback()
    {
        StopAnimation();
        _spine?.Dispose();
        _spine = null;
        _requestedPlaybackSize = 0;
    }

    private void StopAnimation()
    {
        if (_clip is not null)
        {
            CompositionTarget.Rendering -= UpdateFrame;
        }

        _clip = null;
        _lastRenderingTime = null;
        _transition = null;
        _playingTouch = false;
        _playingManualInteraction = false;
        _roamingAction = RoamingAction.Idle;
        _breezeStarted = null;
        _breeze.Opacity = 0;
        _image.ShowFrame(_outfit?.Idle.Frames[0]);
    }

    internal void React(bool keepWalking = false)
    {
        if (_clip is null || _outfit is null || _playingTouch || _breezeStarted is not null)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (!keepWalking && _outfit.Touch is { } touch)
        {
            BeginClip(touch, playingTouch: true, now);
        }
        else
        {
            _breezeStarted = now;
            _breeze.Opacity = 1;
        }
    }

    internal bool PlayBattle(bool sparring)
    {
        FrameClip? clip = sparring ? _outfit?.Skill ?? _outfit?.Attack : _outfit?.Attack ?? _outfit?.Skill;
        if (clip is null || _clip is null || IsReacting)
        {
            return false;
        }

        BeginClip(clip, playingTouch: true, Stopwatch.GetTimestamp());
        return true;
    }

    internal void CancelBattle()
    {
        if (IsPlayingBattle && _outfit is { } outfit)
        {
            BeginClip(GetRestingClip(outfit), playingTouch: false, Stopwatch.GetTimestamp());
        }
    }

    private void BeginClip(FrameClip clip, bool playingTouch, long now, TimeSpan? renderingTime = null,
        bool manualInteraction = false)
    {
        if (_clip is { } previous && _image.Frame is { } displayed)
        {
            // Transitions use poses on the same canvas, including when live rendering is still warming up.
            BitmapSource outgoing = displayed.PixelWidth == previous.Frames[_index].PixelWidth
                ? displayed : previous.Frames[_index];
            double duration = _playingTouch || playingTouch ? TouchTransitionSeconds : ActionTransitionSeconds;
            // Leave time for even very short clips to reach full opacity.
            duration = Math.Min(duration, (double)clip.Frames.Length / clip.Fps / 3);
            (_transition ??= new FrameTransition(outgoing)).Begin(outgoing, now, duration);
        }
        else
        {
            _image.ShowFrame(clip.Frames[0]);
        }

        _clip = clip;
        _index = 0;
        _playingTouch = playingTouch;
        _playingManualInteraction = manualInteraction;
        _clipRenderingStart = renderingTime;
        _clipStartedAt = now;
        _elapsedSourceFrames = 0;
        _nextIdleChoiceLoop = PickIdleLoopCount();
    }

    private int PickIdleLoopCount()
    {
        int spread = Math.Max(1, IdleLoopsPerAction / 4);
        int minimum = Math.Max(PetSettings.MinIdleLoopsPerAction, IdleLoopsPerAction - spread);
        int maximum = Math.Min(PetSettings.MaxIdleLoopsPerAction, IdleLoopsPerAction + spread);
        return Random.Shared.Next(minimum, maximum + 1);
    }

    private void UpdateFrame(object? sender, EventArgs e)
    {
        if (_clip is not { } clip || _outfit is not { } outfit || e is not RenderingEventArgs rendering ||
            _lastRenderingTime == rendering.RenderingTime)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        TimeSpan renderingTime = rendering.RenderingTime;
        if (_clipRenderingStart is null)
        {
            // Input can start a clip before a presentation is available. Keep it in sync with its reaction audio.
            _elapsedSourceFrames = SampleSourceFrame(Stopwatch.GetElapsedTime(_clipStartedAt, now), clip.Fps);
        }
        if (_clipRenderingStart is null || _lastRenderingTime > renderingTime)
        {
            _clipRenderingStart = renderingTime - TimeSpan.FromSeconds((double)_elapsedSourceFrames / clip.Fps);
        }
        _lastRenderingTime = renderingTime;
        _elapsedSourceFrames = SampleSourceFrame(renderingTime - _clipRenderingStart.Value, clip.Fps);

        if (_breezeStarted is { } start)
        {
            _breeze.Opacity = Math.Max(0, 1 - Stopwatch.GetElapsedTime(start, now).TotalMilliseconds / 500);
            if (_breeze.Opacity == 0)
            {
                _breezeStarted = null;
            }
        }

        int frameCount = clip.Frames.Length;
        if (_playingTouch && _elapsedSourceFrames >= frameCount)
        {
            ManualPetAction previous = SelectedManualAction;
            BeginClip(GetRestingClip(outfit), playingTouch: false, now, renderingTime);
            NotifyManualActionChanged(previous);
            return;
        }

        if (!_playingTouch && !IsManualLoopActive && !_physicsMode && !_freeMode &&
            _roamingAction == RoamingAction.Idle && outfit.IdleClips.Count > 1 &&
            _elapsedSourceFrames >= frameCount * _nextIdleChoiceLoop)
        {
            // The default idle has two entries in the draw. Every clip can repeat.
            int nextIndex = Math.Max(0, Random.Shared.Next(outfit.IdleClips.Count + 1) - 1);
            if (nextIndex != _idleClipIndex)
            {
                _idleClipIndex = nextIndex;
                BeginClip(outfit.IdleClips[nextIndex], playingTouch: false, now, renderingTime);
                return;
            }

            // Keep the frame clock running if the same animation was selected.
            _nextIdleChoiceLoop = _elapsedSourceFrames / frameCount + PickIdleLoopCount();
        }

        int playbackRate = Math.Min(FramesPerSecond, clip.Fps);
        // Sample each loop from its first frame, including clips with an odd frame count at half rate.
        int sourceFramesInLoop = (int)(_elapsedSourceFrames % frameCount);
        int displayedFrame = sourceFramesInLoop * playbackRate / clip.Fps;
        int index = displayedFrame * clip.Fps / playbackRate;
        BitmapSource? liveFrame = GetSpineFrame(outfit, clip, index, clip.Fps / playbackRate, now);
        if (_transition is { IsActive: true } transition)
        {
            _image.ShowFrame(transition.Blend(clip.Frames[index], now));
        }
        else
        {
            _image.ShowFrame(liveFrame ?? clip.Frames[index], live: liveFrame is not null);
        }
        _index = index;
    }

    // A small tolerance absorbs timestamp jitter without advancing at the midpoint on a 120 Hz display.
    private static long SampleSourceFrame(TimeSpan elapsed, int fps) =>
        (long)Math.Floor(elapsed.TotalSeconds * fps + PresentationToleranceFrames);

    private BitmapSource? GetSpineFrame(LoadedOutfit outfit, FrameClip clip, int index, int step, long now)
    {
        if (outfit.SpineSource is not { } source)
        {
            return null;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(_image);
        double pixels = Math.Max(_image.RenderSize.Width * dpi.DpiScaleX, _image.RenderSize.Height * dpi.DpiScaleY);
        int size = pixels > source.Width
            ? Math.Min(MaximumPlaybackSize, (int)Math.Ceiling(pixels / PlaybackSizeStep) * PlaybackSizeStep) : 0;
        if (size != _requestedPlaybackSize)
        {
            _requestedPlaybackSize = size;
            _playbackSizeChanged = now;
        }

        if ((_spine?.Size ?? 0) != size &&
            (size == 0 || Stopwatch.GetElapsedTime(_playbackSizeChanged, now).TotalMilliseconds >= 200))
        {
            _spine?.Dispose();
            _spine = size == 0 ? null : new SpinePlayback(outfit, source, size);
        }
        return _spine?.GetFrame(clip, index, step);
    }
}
