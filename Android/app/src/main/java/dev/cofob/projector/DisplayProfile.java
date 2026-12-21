package dev.cofob.projector;

/** The projector protocol uses -1 for automatic and 0..5 for manual quality. */
final class DisplayProfile {
    private static final int[] MAX_EDGE = {426, 640, 854, 1280, 1920, 4096};
    static final int NATIVE = MAX_EDGE.length - 1;
    private static final long MAX_PIXELS = 3840L * 2160;
    private long next;

    static int[] dimensions(int width, int height, int quality) {
        double scale = Math.min(1.0, MAX_EDGE[quality] / (double) Math.max(width, height));
        scale = Math.min(scale, Math.sqrt(MAX_PIXELS / ((double) width * height)));
        return new int[] {Math.max(1, (int) Math.round(width * scale)),
                          Math.max(1, (int) Math.round(height * scale))};
    }

    // Schedule on display ticks. At 59.94 and 119.88 Hz, allow a little
    // jitter so an almost-on-time frame never incurs a full extra refresh.
    boolean due(long vsync, int quality, boolean hot) {
        int cap = hot ? 24 : quality == 0 ? 24 : quality == 1 ? 30 : quality == 2 ? 60 : 0;
        if (cap == 0) {
            next = 0;
            return true;
        }
        long period = 1_000_000_000L / cap;
        if (vsync + 1_000_000L < next && next - vsync <= period)
            return false;
        if (vsync - next > period || next - vsync > period)
            next = vsync;
        next += period;
        return true;
    }
}
