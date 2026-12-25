package dev.cofob.projector;

/** The real refresh of the panel. Android only names a nominal rate: rk3326_rgo says 60 Hz and has 60.38.
 * Times are nanoseconds of System.nanoTime(). */
final class RefreshClock {
    private long first, last, count;
    private double period;
    private boolean measured, settled;

    /** The time of a frame callback, at least once per second. */
    synchronized void sample(long at, float hz) {
        double nominal = 1e9 / Math.max(24, hz);
        boolean other = Math.abs(period / nominal - 1) > .02;
        long gap = at - last;
        // After a longer gap the number of refreshes in it is not certain. The period stays.
        if (last == 0 || other || gap < 0 || gap > 1_000_000_000L) {
            first = last = at;
            count = 0;
            if (other) {
                period = nominal;
                measured = settled = false;
            }
            return;
        }
        count += Math.round(gap / period);
        last = at;
        if (count < (settled ? 600 : 30)) return;
        period = (at - first) / (double) count;
        measured = true;
        settled |= count >= 600;
    }

    /** Nanoseconds, or 0 while it is not known. */
    synchronized double period() { return measured ? period : 0; }

    /** The refresh nearest to a time. Only with a known period. */
    synchronized long nearest(long at) { return last + Math.round(Math.round((at - last) / period) * period); }
}
