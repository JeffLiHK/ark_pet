using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private long _musicBubbleToken;
    internal bool IsVoicePlaying => _voice.IsPlaying;

    internal void ShowMusicRhythm(bool showNote, bool beat)
    {
        if (!IsVisible || !HasOutfit || _scenario != DesktopScenario.Daily || _press is not null)
        {
            return;
        }

        if (showNote)
        {
            _musicBubbleToken = ShowActivityBubble("♪", TimeSpan.FromMilliseconds(800));
        }
        if (beat)
        {
            var pulse = new DoubleAnimation(-2, 0, new Duration(TimeSpan.FromMilliseconds(220)))
            {
                FillBehavior = FillBehavior.Stop,
                DecelerationRatio = 0.5
            };
            MusicOffset.BeginAnimation(TranslateTransform.YProperty, pulse);
        }
    }

    internal void ClearMusicRhythm()
    {
        ClearActivityBubble(_musicBubbleToken);
        _musicBubbleToken = 0;
        MusicOffset.BeginAnimation(TranslateTransform.YProperty, null);
    }
}
