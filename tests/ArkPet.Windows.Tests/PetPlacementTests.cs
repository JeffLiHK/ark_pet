using System.Drawing;
using ArkPet.Windows.Desktop;
using Rect = System.Windows.Rect;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class PetPlacementTests
{
    [TestMethod]
    public void EveryZoomLevelScalesVisibleHeightAndRespectsCanvasLimits()
    {
        var pose = new Rect(0.2, 0.15, 0.6, 0.5);
        foreach (int zoom in PetSettings.Sizes)
        {
            double canvas = PetPlacement.BaseSizeDip(zoom) * PetPlacement.ArtworkScale(pose);
            Assert.AreEqual(90 * zoom / 100d, canvas * pose.Height, 0.001);
        }
        Assert.AreEqual(1, PetPlacement.ArtworkScale(Rect.Empty));
        Assert.AreEqual(1.5, PetPlacement.ArtworkScale(new Rect(0, 0, 0.1, 0.1)));
        Assert.AreEqual(1, PetPlacement.ArtworkScale(new Rect(0, 0, 1, 0.2)));
    }

    [TestMethod]
    public void GroundedPetAtDisplaySeamUsesTheMonitorContainingItsBody()
    {
        var artwork = new Rect(-80.25, -91.5, 80.5, 91.75);
        var feet = new PointF(0.25f, 0.25f);
        Point pixel = PetPlacement.DisplayPoint(feet, artwork);
        Assert.AreEqual(new Point(-1, -1), pixel);
        Assert.IsTrue(new Rectangle(-1280, -720, 1280, 720).Contains(pixel));
        Assert.AreEqual(new Point(-24, -15), PetPlacement.DisplayPoint(new PointF(-24, -15), artwork));
    }

    [TestMethod]
    [DataRow(-3000, -2000)]
    [DataRow(450, 800)]
    [DataRow(-700, -320)]
    public void ReturnToCornerFitsTheWholePoseAndIsStableAfterRounding(int x, int y)
    {
        var area = new Rectangle(-960, -540, 480, 270);
        var artwork = new Rect(130.7, 42.8, 88.4, 112.5);
        var feet = new PointF(159.75f, 155.3f);
        Point delta = PetPlacement.FitToArea(area, artwork, feet, x, y);
        artwork.Offset(delta.X, delta.Y);
        feet += new Size(delta.X, delta.Y);
        Assert.IsTrue(artwork.Left >= area.Left && artwork.Right <= area.Right);
        Assert.IsTrue(artwork.Top >= area.Top && artwork.Bottom <= area.Bottom);
        Assert.AreEqual(Point.Empty, PetPlacement.FitToArea(area, artwork, feet, x, y));
        if (area.Contains(x, y))
        {
            Assert.AreEqual(x, feet.X, 0.5);
            Assert.AreEqual(y, feet.Y, 0.5);
        }
    }

    [TestMethod]
    public void OversizedPoseKeepsTheAnchorWithinEvenATinyWorkArea()
    {
        var area = new Rectangle(50, 30, 50, 20);
        var artwork = new Rect(0, 0, 200, 150);
        var feet = new PointF(100, 150);
        Point delta = PetPlacement.FitToArea(area, artwork, feet, -1000, -1000);
        Assert.AreEqual(75, feet.X + delta.X);
        Assert.AreEqual(area.Bottom, feet.Y + delta.Y);
    }
}
