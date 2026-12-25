package dev.cofob.projector;

import java.util.ArrayDeque;

/** Frames that the computer has computed, in display order. Times are monotonic milliseconds.
 * Without frames for half a second the projector computes its own. */
final class SceneQueue {
    /** The range of lengths of this message, below those of timed H.264. */
    static final int BASE = 4194304, LIMIT = 393216;
    private static final int CAPACITY = 64, MEMORY = 8 * 1024 * 1024;
    // One frame per refresh until the two clocks are this far apart. Then skip or repeat one frame.
    private static final int SLACK = 25;
    private static final int GAP = 500, RETURN = 3, FAILURES = 15;

    static final class Frame {
        final byte[] bytes;
        final long at;
        Frame(byte[] bytes, long at) { this.bytes = bytes; this.at = at; }
    }

    private final ArrayDeque<Frame> frames = new ArrayDeque<>();
    private int memory, late, failures;
    private long shown;
    private boolean enabled, live;

    synchronized void enable(boolean value) {
        if (enabled == value) return;
        enabled = value;
        live = false;
        failures = 0;
        clear();
    }

    private void clear() {
        frames.clear();
        memory = 0;
    }

    synchronized void add(byte[] bytes, long at) {
        if (!enabled || failures >= FAILURES) return;
        // A seek or a new clock estimate can move the time line back.
        while (!frames.isEmpty() && frames.peekLast().at >= at) memory -= frames.pollLast().bytes.length;
        while (!frames.isEmpty() && (frames.size() >= CAPACITY || memory + bytes.length > MEMORY)) {
            memory -= frames.poll().bytes.length;
            late++;
        }
        frames.add(new Frame(bytes, at));
        memory += bytes.length;
    }

    /** The frame to draw for the picture of time target, or null to keep the last one or, when !live(), to compute one. */
    synchronized Frame take(long target, long now) {
        if (!enabled) return null;
        while (!frames.isEmpty() && frames.peek().at < target - SLACK) {
            memory -= frames.poll().bytes.length;
            late++;
        }
        if (!live && frames.size() >= RETURN) {
            live = true;
            shown = now;
        }
        if (live && now - shown > GAP) live = false;
        if (!live || frames.isEmpty() || frames.peek().at > target + SLACK) return null;
        Frame frame = frames.poll();
        memory -= frame.bytes.length;
        shown = now;
        return frame;
    }

    /** Whether the last frame could be drawn. After many that could not, this device computes the rest of the preset. */
    synchronized void drawn(boolean ok) {
        if (failures >= FAILURES) return;
        failures = ok ? 0 : failures + 1;
        if (failures < FAILURES) return;
        live = false;
        clear();
    }
    /** Another preset. */
    synchronized void retry() { failures = 0; }

    /** The computer's frames are on screen. */
    synchronized boolean live() { return live; }
    synchronized boolean enabled() { return enabled; }
    synchronized int size() { return frames.size(); }
    /** Frames dropped since the last call. */
    synchronized int late() {
        int result = late;
        late = 0;
        return result;
    }

    /** FNV-1a, by which a frame names the caption it needs. */
    static int name(String caption) {
        int hash = 0x811c9dc5;
        for (byte b : caption.getBytes(java.nio.charset.StandardCharsets.UTF_8)) hash = (hash ^ (b & 255)) * 0x01000193;
        return hash;
    }

    /** The frames per second that would have been drawn had every wanted frame arrived. Only the rest is this device's load. */
    static int load(int drawn, int wanted, int expected) {
        return wanted == 0 ? expected : Math.min(expected, Math.round((float) drawn * expected / wanted));
    }
}
