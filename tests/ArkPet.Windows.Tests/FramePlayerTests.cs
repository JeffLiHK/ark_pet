using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Core;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class FramePlayerTests
{
    [STATestMethod]
    public void ChaseAndInteractionBothReturnToTheSelectedSitLoop()
    {
        var idle = Clip(10);
        var sit = Clip(20);
        var move = Clip(30);
        var touch = Clip(40);
        var definition = new OutfitDefinition("base", "Base", null, null, null, null, null, null);
        var outfit = new LoadedOutfit(definition, [idle], touch, default, default, null, Move: move, Sit: sit);
        var image = new PetAnimationSurface();
        var player = new FramePlayer(image, new Border());
        var movement = new PetMovement<int>(_ => true);
        long now = Stopwatch.GetTimestamp();
        var renderingTime = System.TimeSpan.Zero;
        void Advance()
        {
            now = System.Math.Max(now, Stopwatch.GetTimestamp()) + Stopwatch.Frequency;
            renderingTime += System.TimeSpan.FromSeconds(1);
            player.AdvanceFrame(now, renderingTime);
        }

        try
        {
            player.SetOutfit(outfit, visible: true);
            player.SetManualLoop(ManualPetAction.Sit);
            Advance();
            Assert.AreSame(sit.Frames[0], image.Frame);

            Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
            player.SuspendManualAction(movement.SuspendsManualAction);
            player.SetRoamingAction(RoamingAction.Walk);
            Advance();
            Assert.AreSame(move.Frames[0], image.Frame);

            Assert.IsTrue(movement.EndActivity(DesktopActivity.Chase));
            player.SetRoamingAction(RoamingAction.Idle);
            player.SuspendManualAction(movement.SuspendsManualAction);
            Advance();
            Assert.AreSame(sit.Frames[0], image.Frame);

            Assert.IsTrue(player.PlayManualInteraction());
            Assert.AreEqual(ManualPetAction.Interact, player.SelectedManualAction);
            Advance();
            Assert.AreEqual(ManualPetAction.Sit, player.SelectedManualAction);
            Advance();
            Assert.AreSame(sit.Frames[0], image.Frame);
        }
        finally
        {
            player.Stop();
        }
    }

    [STATestMethod]
    public void PhotoLayerPreservesThePreviewAndSamplesTheContinuousVideoTimeline()
    {
        var clip = Clip(10, 20, 30, 40, 50);
        var layer = new PhotoLayer(clip.Frames[3], clip, default, 0, Flipped: false, HoldLastFrame: false);
        Assert.AreSame(clip.Frames[3], layer.FrameAt(0, 0));
        Assert.AreSame(clip.Frames[1], layer.FrameAt(3, 30));
        Assert.AreSame(clip.Frames[4], (layer with { HoldLastFrame = true }).FrameAt(3, 30));
    }

    private static FrameClip Clip(params byte[] colors)
    {
        var frames = System.Array.ConvertAll(colors, color => BitmapSource.Create(1, 1, 96, 96,
            PixelFormats.Pbgra32, null, new byte[] { color, 0, 0, 255 }, 4));
        return new FrameClip(60, frames, null, default, default);
    }
}
