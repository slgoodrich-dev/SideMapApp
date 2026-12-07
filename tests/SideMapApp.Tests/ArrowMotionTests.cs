using SideMapApp;
using Xunit;

public class ArrowMotionTests
{
    static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void TheFirstReadingIsPlacedNotSlidTo()
    {
        var m = new ArrowMotion();
        m.MoveTo(500, 300, 90, 0, Ms(0), jump: 20);
        Assert.Equal((500.0, 300.0, 90.0), m.At(Ms(0)));
    }

    [Fact]
    public void GlidesToEachReadingByItsTimeOnTheSchedule()
    {
        var m = new ArrowMotion();
        m.MoveTo(100, 100, 0, 0, Ms(0), jump: 20);
        m.MoveTo(102, 104, 40, 1, Ms(100), jump: 20); // due 150 ms after its time on the schedule, 100: at 250
        var (x, y, angle) = m.At(Ms(175));
        Assert.Equal(101, x, 6);
        Assert.Equal(102, y, 6);
        Assert.Equal(20, angle, 6);
        Assert.True(m.Moving(Ms(249)));
        Assert.Equal((102.0, 104.0, 40.0), m.At(Ms(250)));
        Assert.False(m.Moving(Ms(250)));
    }

    [Fact]
    public void TurnsTheShortWayThroughNorth()
    {
        var m = new ArrowMotion();
        m.MoveTo(100, 100, 350, 0, Ms(0), jump: 20);
        m.MoveTo(100, 100, 10, 1, Ms(100), jump: 20);
        Assert.Equal(360, m.At(Ms(175)).Angle, 6); // halfway is north, not south
    }

    [Fact]
    public void TurnsTheShortWayTheOtherWay()
    {
        var m = new ArrowMotion();
        m.MoveTo(100, 100, 10, 0, Ms(0), jump: 20);
        m.MoveTo(100, 100, -10, 1, Ms(100), jump: 20);
        Assert.Equal(0, m.At(Ms(175)).Angle, 6);
    }

    [Fact]
    public void ANewReadingMidGlideStartsFromWhereTheArrowIs()
    {
        var m = new ArrowMotion();
        m.MoveTo(100, 100, 0, 0, Ms(0), jump: 20);
        m.MoveTo(110, 100, 0, 1, Ms(100), jump: 20); // 100 to 110 from 100 ms to 250
        m.MoveTo(110, 100, 0, 2, Ms(175), jump: 20); // the arrow is at 105; read 25 ms early, so the schedule moves up: due at 325
        Assert.Equal(107.5, m.At(Ms(250)).X, 6);
        Assert.Equal(110, m.At(Ms(325)).X, 6);
    }

    [Fact]
    public void UnevenReadsStillMoveAtAnEvenPace()
    {
        // Running east 10 a reading, the addon sending every 100 ms, the app reading each 0 to 50 ms late; the
        // counter goes round past 255 on the way.
        var m = new ArrowMotion();
        double[] late = [0, 40, 5, 50, 0, 30, 10, 45, 0, 20, 50, 0, 35, 5, 50, 15, 0, 40, 25, 50];
        var reads = Enumerable.Range(0, 40).Select(k => (Counter: (250 + k) % 256, At: k * 100 + late[k % late.Length], X: 10.0 * k)).ToList();
        int next = 0;
        double? before = null;
        for (double t = 0; t < 3800; t += 5)
        {
            while (next < reads.Count && reads[next].At <= t)
            {
                m.MoveTo(reads[next].X, 0, 90, reads[next].Counter, Ms(reads[next].At), jump: 1000);
                next++;
            }
            double x = m.At(Ms(t)).X;
            if (t >= 800 && before is { } b) Assert.InRange(x - b, 0.49, 0.51); // 10 per 100 ms: 0.5 per 5 ms, every step
            before = x;
        }
    }

    [Fact]
    public void AfterAHitchTheScheduleMovesLater()
    {
        // Steady, then the game stalls 300 ms; from there the updates come 300 ms later than the schedule said.
        var m = new ArrowMotion();
        for (int k = 0; k < 10; k++) m.MoveTo(10 * k, 0, 90, k, Ms(100 * k), jump: 1000);
        m.MoveTo(100, 0, 90, 10, Ms(1300), jump: 1000);
        Assert.True(m.Moving(Ms(1399))); // a full update's glide, not a snap
        Assert.Equal(100, m.At(Ms(1400)).X, 6);
        m.MoveTo(110, 0, 90, 11, Ms(1400), jump: 1000); // on the new schedule: an update's glide (and the half ms it creeps)
        Assert.Equal(105, m.At(Ms(1450.25)).X, 6);
        Assert.Equal(110, m.At(Ms(1500.5)).X, 6);
    }

    [Fact]
    public void AfterALongGapTheScheduleStartsOver()
    {
        // A loading screen: two seconds with nothing, then the counter has moved on by only one.
        var m = new ArrowMotion();
        for (int k = 0; k < 5; k++) m.MoveTo(10 * k, 0, 90, k, Ms(100 * k), jump: 1000);
        m.MoveTo(50, 0, 90, 5, Ms(2400), jump: 1000);
        Assert.True(m.Moving(Ms(2549)));
        Assert.Equal(50, m.At(Ms(2550)).X, 6); // as a first reading on time: there 150 ms on
    }

    [Fact]
    public void AHearthSnaps()
    {
        var m = new ArrowMotion();
        m.MoveTo(100, 100, 0, 0, Ms(0), jump: 20);
        m.MoveTo(800, 500, 45, 1, Ms(100), jump: 20);
        Assert.Equal((800.0, 500.0, 45.0), m.At(Ms(100)));
        Assert.False(m.Moving(Ms(100)));
    }

    [Fact]
    public void AfterAResetTheNextReadingSnaps()
    {
        var m = new ArrowMotion();
        m.MoveTo(100, 100, 0, 0, Ms(0), jump: 20);
        m.Reset();
        m.MoveTo(105, 100, 90, 1, Ms(100), jump: 20);
        Assert.Equal((105.0, 100.0, 90.0), m.At(Ms(100)));
    }
}
