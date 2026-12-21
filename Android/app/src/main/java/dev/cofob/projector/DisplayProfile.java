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

    // Leave headroom for transitions and GPU contention.
    // Avoid dropping a 24 Hz display below its native cadence.
    static boolean overloaded(int quality, float goal, int fps) {
        float threshold = quality > 2 ? goal * .75f
            : Math.min(38, goal * .95f);
        return fps < threshold;
    }

    // Frame cap, 0 for display refresh. A weak device (frames slow even at
    // the lowest automatic size) runs at 30 FPS to keep the SoC cooler.
    static int cap(int quality, boolean hot, boolean weak) {
        return hot ? 24 : weak ? 30 : quality <= 2 ? 60 : 0;
    }

    // Thermal headroom: 1 means severe throttling, NaN means unknown (many
    // projectors have no thermal HAL). Step down before the SoC throttles.
    static boolean hot(int status, float headroom, boolean wasHot) {
        return status >= android.os.PowerManager.THERMAL_STATUS_SEVERE
            || headroom >= (wasHot ? .75f : .85f);
    }

    // Schedule on display ticks. At 59.94 and 119.88 Hz, allow a little
    // jitter so an almost-on-time frame never incurs a full extra refresh.
    boolean due(long vsync, int cap) {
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
