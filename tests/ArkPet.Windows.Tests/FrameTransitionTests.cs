using System;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class FrameTransitionTests
{
    [TestMethod]
    public void BlendingMatchesScalarRoundingForEveryChannelPairAndWeight()
    {
        // Exercise every byte pair plus a partial vector at the end.
        var outgoing = new byte[256 * 256 + 3];
        var incoming = new byte[outgoing.Length];
        var expected = new byte[outgoing.Length];
        var actual = new byte[outgoing.Length];
        for (int index = 0; index < outgoing.Length; index++)
        {
            outgoing[index] = (byte)(index >> 8);
            incoming[index] = (byte)(255 - (index & 255));
        }

        for (int weight = 0; weight <= 256; weight++)
        {
            for (int index = 0; index < expected.Length; index++)
            {
                int sum = outgoing[index] * (256 - weight) + incoming[index] * weight;
                expected[index] = (byte)((sum + 128) >> 8);
            }

            FrameTransition.BlendPixels(outgoing, incoming, actual, weight);
            Assert.IsTrue(expected.AsSpan().SequenceEqual(actual), $"Mismatch at weight {weight}.");
        }
    }

    [STATestMethod]
    public void InterruptedFadeStartsFromTheDisplayedPremultipliedPixel()
    {
        var start = Pixel(0, 0, 0, 0);
        var first = Pixel(1, 255, 64, 255);
        var second = Pixel(255, 0, 64, 255);
        var transition = new FrameTransition(start);
        long halfway = Stopwatch.Frequency / 2;
        transition.Begin(start, 0, 1);
        BitmapSource blended = transition.Blend(first, halfway);
        AssertPixel(blended, 1, 128, 32, 128);

        transition.Begin(blended, halfway, 1);
        AssertPixel(transition.Blend(second, halfway), 1, 128, 32, 128);
        AssertPixel(transition.Blend(second, halfway * 2), 128, 64, 48, 192);
        Assert.AreSame(second, transition.Blend(second, halfway + Stopwatch.Frequency));
        Assert.IsFalse(transition.IsActive);
    }

    private static BitmapSource Pixel(params byte[] channels) =>
        BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, channels, 4);

    private static void AssertPixel(BitmapSource frame, params byte[] expected)
    {
        var actual = new byte[4];
        frame.CopyPixels(actual, 4, 0);
        CollectionAssert.AreEqual(expected, actual);
    }
}
