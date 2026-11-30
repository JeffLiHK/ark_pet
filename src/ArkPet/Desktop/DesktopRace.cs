using System;
using System.Linq;

namespace ArkPet.Windows.Desktop;

internal enum RaceMotion { Idle, Running, Stumble }

internal sealed class DesktopRace(int entrants, double distanceDip, int seed)
{
    private const double SegmentSeconds = 0.5;
    private readonly Lane[] _lanes = BuildLanes(entrants, distanceDip, seed);

    internal double FinishTime(int lane) => _lanes[lane].FinishTime;

    internal (double Distance, RaceMotion Motion) Sample(int lane, double seconds)
    {
        if (seconds < 0)
        {
            return (0, RaceMotion.Idle);
        }
        Lane runner = _lanes[lane];
        if (seconds >= runner.FinishTime)
        {
            return (distanceDip, RaceMotion.Idle);
        }
        int index = (int)(seconds / SegmentSeconds);
        double fraction = seconds / SegmentSeconds - index;
        double step = runner.Distances[index + 1] - runner.Distances[index];
        return (runner.Distances[index] + fraction * step, runner.Motions[index]);
    }

    internal int[] Ranking() => Enumerable.Range(0, _lanes.Length)
        .OrderBy(FinishTime).ThenBy(lane => _lanes[lane].TieOrder).ToArray();

    private static Lane[] BuildLanes(int count, double distance, int seed)
    {
        var random = new Random(seed);
        int[] tieOrder = Enumerable.Range(0, count).ToArray();
        random.Shuffle(tieOrder.AsSpan());
        var lanes = new Lane[count];
        for (int runner = 0; runner < count; runner++)
        {
            var travel = new System.Collections.Generic.List<double> { 0 };
            var motions = new System.Collections.Generic.List<RaceMotion>();
            while (travel[^1] < distance)
            {
                int choice = random.Next(10);
                double velocity = choice switch
                {
                    0 or 1 => 0,
                    2 or 3 => 245,
                    _ => 155
                };
                travel.Add(travel[^1] + velocity * SegmentSeconds);
                motions.Add(choice switch { 0 => RaceMotion.Stumble, 1 => RaceMotion.Idle, _ => RaceMotion.Running });
            }
            double fraction = (distance - travel[^2]) / (travel[^1] - travel[^2]);
            lanes[runner] = new Lane(travel.ToArray(), motions.ToArray(),
                (travel.Count - 2 + fraction) * SegmentSeconds, tieOrder[runner]);
        }
        return lanes;
    }

    private sealed record Lane(double[] Distances, RaceMotion[] Motions, double FinishTime, int TieOrder);
}
