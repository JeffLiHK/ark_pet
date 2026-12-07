using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ArkPet.Windows.Prts;

namespace ArkPet.Windows.Desktop;

internal partial class PrtsTerminalWindow : Window
{
    private static readonly TimeSpan TypewriterInterval = TimeSpan.FromMilliseconds(32);

    private readonly DispatcherTimer _typewriterTimer;
    private IReadOnlyList<string> _lines = [];
    private int _lineIndex;
    private int _visibleChars;
    private bool _positioned;

    internal PrtsTerminalWindow()
    {
        InitializeComponent();
        _typewriterTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TypewriterInterval
        };
        _typewriterTimer.Tick += TypewriterTick;
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) => _typewriterTimer.Stop();
    }

    internal void ShowSession(PrtsDialogueSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _lines = session.Lines;
        _lineIndex = 0;

        SlotMetaText.Text = string.IsNullOrEmpty(session.AudioSlot)
            ? $"NODE // {session.NodeId}"
            : $"NODE // {session.NodeId}";

        if (!_positioned)
        {
            PositionNearWorkAreaCorner();
            _positioned = true;
        }

        StartCurrentLine();
        if (!IsVisible)
        {
            Show();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            NativeMethods.SetPassiveInput(handle, passThrough: false);
        }
    }

    private void PositionNearWorkAreaCorner()
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left + 16, workArea.Right - Width - 28);
        Top = Math.Max(workArea.Top + 16, workArea.Bottom - 220);
    }

    private void StartCurrentLine()
    {
        _typewriterTimer.Stop();
        if (_lines.Count == 0 || _lineIndex >= _lines.Count)
        {
            DialogueText.Text = string.Empty;
            ContinueHint.Visibility = Visibility.Collapsed;
            return;
        }

        _visibleChars = 0;
        DialogueText.Text = string.Empty;
        UpdateContinueHint();
        _typewriterTimer.Start();
    }

    private void TypewriterTick(object? sender, EventArgs e)
    {
        if (_lineIndex >= _lines.Count)
        {
            _typewriterTimer.Stop();
            return;
        }

        string line = _lines[_lineIndex];
        if (_visibleChars < line.Length)
        {
            _visibleChars++;
            DialogueText.Text = line[.._visibleChars];
            if (_visibleChars >= line.Length)
            {
                _typewriterTimer.Stop();
                UpdateContinueHint();
            }
        }
        else
        {
            _typewriterTimer.Stop();
            UpdateContinueHint();
        }
    }

    private void UpdateContinueHint()
    {
        if (_lineIndex >= _lines.Count)
        {
            ContinueHint.Visibility = Visibility.Collapsed;
            return;
        }

        string line = _lines[_lineIndex];
        bool isTyping = _visibleChars < line.Length;
        bool hasNext = _lineIndex + 1 < _lines.Count;

        if (isTyping)
        {
            ContinueHint.Text = "點擊顯示全文 ▸";
            ContinueHint.Visibility = Visibility.Visible;
        }
        else if (hasNext)
        {
            ContinueHint.Text = "點擊繼續 ▸";
            ContinueHint.Visibility = Visibility.Visible;
        }
        else
        {
            ContinueHint.Text = "連線待機中";
            ContinueHint.Visibility = Visibility.Visible;
        }
    }

    private void HeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void DialogueAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        e.Handled = true;
        if (_lineIndex >= _lines.Count)
        {
            return;
        }

        string line = _lines[_lineIndex];
        if (_visibleChars < line.Length)
        {
            _typewriterTimer.Stop();
            _visibleChars = line.Length;
            DialogueText.Text = line;
            UpdateContinueHint();
            return;
        }

        if (_lineIndex + 1 < _lines.Count)
        {
            _lineIndex++;
            StartCurrentLine();
        }
    }

    private void CloseButtonClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
