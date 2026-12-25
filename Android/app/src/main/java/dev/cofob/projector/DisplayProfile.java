package dev.cofob.projector;

/** The projector protocol uses -1 for automatic and 0..5 for manual quality. */
final class DisplayProfile {
    private static final int[] MAX_EDGE = {426, 640, 854, 1280, 1920, 4096};
    static final int NATIVE = MAX_EDGE.length - 1;
    private static final long MAX_PIXELS = 3840L * 2160;
    private long next;
    private long lastPanelFrame = -1;
    final boolean panel30;

    DisplayProfile() { this("", ""); }

    DisplayProfile(String device, String model) {
        // This projector reports a 60 Hz compositor in front of a 30 Hz panel.
        panel30 = "rk3326_rgo".equals(device) && "Projector".equals(model);
    }

    /**
     * The render profile of a state: 0 performance, 1 the order of MilkDrop's operations, 2 every pixel of MilkDrop.
     * Older computers send only `exact`. The engines other than MilkDrop have one profile.
     */
    static int renderer(org.json.JSONObject state, int compat) {
        int profile = state.optInt("renderProfile", state.optBoolean("exact", false) ? 2 : 0);
        return compat != 0 || profile < 0 || profile > 2 ? 0 : profile;
    }

    float goal(float hz) { return Math.min(hz, panel30 ? 30 : 60); }
    /** The frames per second that due() lets through, except above 720p on a cool device. */
    int rate(float hz, boolean hot) {
        return Math.round(Math.min(goal(hz), heat >= 3 ? 10 : heat >= 2 ? 20 : hot ? 24 : 60));
    }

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

    // A value of 1 means severe throttling. NaN means the forecast is unavailable.
    static boolean hot(int status, float headroom, boolean wasHot) {
        return status >= android.os.PowerManager.THERMAL_STATUS_SEVERE
            || (Float.isFinite(headroom) && headroom >= (wasHot ? .75f : .85f));
    }

    // Temperatures in millidegrees. These thresholds apply only to the 30 Hz
    // Rockchip projector. Reduce pixels before sacrificing the panel cadence.
    static int thermalTier(int previous, int temperature) {
        if (temperature < 1000 || temperature > 150000) return previous;
        if (temperature >= 79500 || (previous >= 3 && temperature >= 76500)) return 3;
        if (temperature >= 78000 || (previous >= 2 && temperature >= 74500)) return 2;
        if (temperature >= 74500 || (previous >= 1 && temperature >= 71500)) return 1;
        return 0;
    }

    // Newer P720 firmware exposes the SoC through the Android thermal HAL.
    // MODERATE already occurs before the firmware's overheat alarm.
    static int systemTier(int status) {
        if (status >= android.os.PowerManager.THERMAL_STATUS_CRITICAL) return 3;
        if (status >= android.os.PowerManager.THERMAL_STATUS_SEVERE) return 2;
        if (status >= android.os.PowerManager.THERMAL_STATUS_MODERATE) return 1;
        return 0;
    }

    int heat;
    /** The highest quality that Automatic tries. The floor that the computer asks for can be above the usual one. */
    int ceiling(int floor) { return Math.max(floor, panel30 ? 1 : 4); }
    int first(int floor) { return Math.max(floor, panel30 ? 0 : 1); }
    static boolean missesBudget(int frames, long elapsedMs, float refresh) {
        return frames * 1000L < Math.min(34f, refresh * .92f) * elapsedMs;
    }

    // Schedule on display ticks. At 59.94 and 119.88 Hz, allow a little
    // jitter so an almost-on-time frame never incurs a full extra refresh.
    boolean due(long vsync, int quality, boolean hot) {
        if (panel30 && !hot && heat < 2) {
            // Use every other 60 Hz tick. Do not accumulate phase error or
            // submit a catch-up frame on the tick following a missed deadline.
            next = 0;
            if (lastPanelFrame >= 0 && vsync >= lastPanelFrame && vsync-lastPanelFrame < 25_000_000L)
                return false;
            lastPanelFrame = vsync;
            return true;
        }
        lastPanelFrame = -1;
        int cap = heat >= 3 ? 10 : heat >= 2 ? 20 : hot ? 24 : quality <= 2 ? 60 : 0;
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
