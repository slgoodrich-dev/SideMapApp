namespace SideMapApp;

/// <summary>
/// Glides the arrow to each new reading, so it moves at the game's pace rather than jumping ten times a second. The
/// addon sends an update every 100 ms, but they're read 30 to 140 ms apart (the game's frames, the screen copy), and a
/// glide timed from each read stops and starts with them. So each reading is due by the addon's own schedule instead:
/// its number times 100 ms after the earliest read, plus <see cref="Behind"/>. The arrow trails the game by that much.
/// A big jump (hearth, teleport, the arrow coming back) snaps instead of sliding across the map.
/// </summary>
public sealed class ArrowMotion
{
    static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100); // between the addon's updates
    static readonly TimeSpan Behind = TimeSpan.FromMilliseconds(150); // after its time on the schedule, the arrow is at a reading: one update, and 50 ms for reading it late
    static readonly TimeSpan Creep = TimeSpan.FromMilliseconds(0.5); // the schedule drifts this much later each update unless a read comes earlier: one early read doesn't fix it for good
    static readonly TimeSpan Lost = TimeSpan.FromSeconds(1); // nothing read for longer (a loading screen): the schedule starts over

    double fromX, fromY, fromAngle, toX, toY, toAngle;
    TimeSpan start, end; // the glide
    TimeSpan first; // when update 0 went out, by the schedule
    TimeSpan? last; // when the last reading came in
    long number; // updates since the schedule started
    int counter;
    bool placed;

    /// <summary>Heads for a new reading. <paramref name="jump"/> is the distance, in map units, that snaps.</summary>
    /// <param name="angle">Degrees clockwise from north, as the screen turns.</param>
    /// <param name="counter">The update's counter, 0 to 255 and round again.</param>
    public void MoveTo(double x, double y, double angle, int counter, TimeSpan now, double jump)
    {
        var (cx, cy, ca) = At(now);
        ca = Normalize(ca);
        if (last is { } before && now - before <= Lost) number += (counter - this.counter + 256) % 256;
        else (number, first) = (0, now);
        (this.counter, last) = (counter, now);
        var onTime = now - number * Step; // the schedule, were this one read the moment it went out
        first = Max(Min(first + Creep, onTime), onTime - (Behind - Step)); // the earliest read sets it; none is over 50 ms late
        start = now;
        end = first + number * Step + Behind; // an update to 150 ms from now
        if (!placed || Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) > jump)
        {
            placed = true;
            end = now;
            (fromX, fromY, fromAngle) = (toX, toY, toAngle) = (x, y, Normalize(angle));
            return;
        }
        (fromX, fromY, fromAngle) = (cx, cy, ca);
        (toX, toY) = (x, y);
        toAngle = ca + Turn(ca, angle); // the short way round: 350 to 10 goes through north, not back through south
    }

    /// <summary>Forgets where the arrow was, so the next reading snaps: a new map, or the arrow was hidden.</summary>
    public void Reset() => placed = false;

    /// <summary>Whether it's been placed since the last <see cref="Reset"/>: before, <see cref="At"/> is the old map's.</summary>
    public bool Placed => placed;

    /// <summary>Where to draw the arrow now.</summary>
    public (double X, double Y, double Angle) At(TimeSpan now)
    {
        double t = end > start ? Math.Clamp((now - start) / (end - start), 0, 1) : 1;
        return (fromX + (toX - fromX) * t, fromY + (toY - fromY) * t, fromAngle + (toAngle - fromAngle) * t);
    }

    /// <summary>Whether the arrow is still on its way, so the window keeps drawing frames.</summary>
    public bool Moving(TimeSpan now) => now < end;

    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    static double Normalize(double angle) => (angle % 360 + 360) % 360;

    static double Turn(double from, double to)
    {
        double d = Normalize(to) - Normalize(from);
        return d > 180 ? d - 360 : d < -180 ? d + 360 : d;
    }
}
