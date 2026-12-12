using System;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace ArkPet.Core.Tests;

[TestClass]
public sealed class FrameSamplingTests
{
    [TestMethod]
    [DataRow(5, 1)]
    [DataRow(6, 0)]
    public void OnlyDesktopSamplingRestartsAtEachLoop(int frames, int continuousIndex)
    {
        var sampling = new FrameSampling(frames, 60, 30);

        Assert.AreEqual(0, sampling.DesktopFrame(sampling.DesktopSourceFrame(TimeSpan.FromSeconds(0.1)), playOnce: false));
        Assert.AreEqual(continuousIndex, sampling.PreviewFrame(0.1, holdLast: false));
        Assert.AreEqual(continuousIndex, sampling.VideoFrame(3, holdLast: false));
    }

    [TestMethod]
    public void CompletedInteractionReleasesDesktopAndHoldsTheLastPreviewAndVideoFrame()
    {
        var sampling = new FrameSampling(5, 60, 30);
        Assert.AreEqual(4, sampling.DesktopFrame(4, playOnce: true));
        Assert.IsNull(sampling.DesktopFrame(5, playOnce: true));
        Assert.AreEqual(4, sampling.PreviewFrame(0.1, holdLast: true));
        Assert.AreEqual(4, sampling.VideoFrame(3, holdLast: true));
    }

    [TestMethod]
    [DataRow(30)]
    [DataRow(60)]
    public void ASecondOfDesktopPlaybackRespectsTheConfiguredRate(int fps)
    {
        var sampling = new FrameSampling(60, 60, fps);
        int? last = null;
        int updates = 0;
        for (int tick = 0; tick < 120; tick++)
        {
            long sourceFrame = sampling.DesktopSourceFrame(TimeSpan.FromSeconds(tick / 120.0));
            int? current = sampling.DesktopFrame(sourceFrame, playOnce: false);
            if (current != last)
            {
                updates++;
                last = current;
            }
        }
        Assert.AreEqual(fps, updates);
        Assert.AreEqual(60 / fps, sampling.DesktopStep);
    }

    [TestMethod]
    public void DesktopAbsorbsSmallPresentationJitterWithoutAdvancingHalfwayThroughAFrame()
    {
        var sampling = new FrameSampling(60, 60, 60);
        Assert.AreEqual(0L, sampling.DesktopSourceFrame(TimeSpan.FromSeconds(0.5 / 60)));
        Assert.AreEqual(1L, sampling.DesktopSourceFrame(TimeSpan.FromSeconds(0.9 / 60)));
    }
}
