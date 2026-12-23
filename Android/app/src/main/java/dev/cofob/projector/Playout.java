package dev.cofob.projector;

import android.media.AudioTimestamp;
import android.media.AudioTrack;
import android.os.Handler;
import android.os.SystemClock;
import java.util.ArrayDeque;

/** Confined to the receiver UI looper. All AudioTrack writes are nonblocking. */
final class Playout {
    private static final class Block {
        final byte[] pcm;
        final int offset;
        long at;
        Block(byte[] pcm, int offset, long at) {
            this.pcm = pcm;
            this.offset = offset;
            this.at = at;
        }
    }

    final SyncClock clock = new SyncClock();
    private final Handler ui;
    private final Display display;
    private final Runnable ready;
    private final ArrayDeque<Block> video = new ArrayDeque<>(), sound = new ArrayDeque<>();
    private final AudioTimestamp timestamp = new AudioTimestamp();
    private final byte[] adjusted = new byte[970 * 4], silence = new byte[4800 * 4];
    private final Runnable retry = this::pump;
    private AudioTrack audio;
    private long written, last = -1;
    private double hardware = 15, drift;
    private int start, end;
    private boolean primed, retryPending;

    Playout(Handler ui, Display display, Runnable ready) {
        this.ui = ui;
        this.display = display;
        this.ready = ready;
    }

    void reset(AudioTrack track) {
        ui.removeCallbacks(retry);
        retryPending = false;
        sound.clear();
        video.clear();
        display.flush();
        last = -1;
        start = end = 0;
        written = 0;
        primed = false;
        drift = 0;
        audio = track;
        if (audio != null) {
            audio.pause();
            audio.flush();
            audio.play();
        }
    }

    private boolean visualize = true;

    void visualize(boolean value) {
        visualize = value;
        if (!value) {
            video.clear();
            display.flush();
        }
    }

    void packet(byte[] data, int offset, long stamp, long at) {
        if ((last >= 0 && stamp - last != 960) || video.size() >= 48 || sound.size() >= 48)
            reset(audio);
        last = stamp;
        Block block = new Block(data, offset, at);
        if (visualize) video.add(block);
        if (audio != null) {
            sound.add(block);
            if (!retryPending) pump();
        }
    }

    void frame(long now) {
        long target = now + display.renderDelay();
        while (!video.isEmpty() && video.peek().at <= target) {
            Block block = video.remove();
            display.push(block.pcm, block.offset);
        }
    }

    int audioDelay() { return audio == null ? 0 : (int) Math.round(hardware) + 35; }

    // Positive when the estimated speaker output trails its deadline.
    Integer audioSkew() { return audio != null && primed ? (int) Math.round(-drift) : null; }

    private double tail() {
        long head = Integer.toUnsignedLong(audio.getPlaybackHeadPosition());
        boolean valid = audio.getTimestamp(timestamp);
        double delay = SyncClock.tail(written, head, valid ? timestamp.framePosition : -1,
                                      timestamp.nanoTime, System.nanoTime());
        if (valid && head <= written) {
            double device = delay - (written - head) / 48.0;
            hardware += (Math.max(0, Math.min(180, device)) - hardware) * .1;
        }
        return delay;
    }

    private void retryAfter(long delay) {
        retryPending = ui.postDelayed(retry, delay);
    }

    private void pump() {
        retryPending = false;
        while (audio != null && !sound.isEmpty()) {
            Block block = sound.peek();
            if (end == 0) {
                long now = SystemClock.elapsedRealtime();
                double queued = tail();
                double error = block.at - now - queued;
                if (error > 85 || queued > 85 + hardware) {
                    double wait = Math.max(error - 80, queued - hardware - 80);
                    retryAfter(Math.max(2, Math.min(20, (long) wait)));
                    return;
                }
                if (error < -60 && sound.size() > 1) {
                    sound.remove();
                    continue;
                }
                if ((!primed && error > 1) || error > 30) {
                    int padding = Math.min(silence.length, 4 * (int) Math.round(error * 48));
                    int n = audio.write(silence, 0, padding, AudioTrack.WRITE_NON_BLOCKING);
                    if (n < 0) { fail(); return; }
                    written += n / 4;
                    if (n < padding) { retryAfter(4); return; }
                    queued += n / 192.0;
                    error -= n / 192.0;
                }
                primed = true;
                drift += (error - drift) * .12;
                // Visuals follow the Android speaker when it cannot meet the
                // desktop deadline (e.g. a high latency Bluetooth endpoint).
                block.at = now + Math.round(queued);
                int frames = block.offset == 16 ? 960 : SyncClock.correctedFrames(drift);
                convert(block.pcm, block.offset, frames);
                end = frames * 4;
            }
            int n = audio.write(adjusted, start, end - start, AudioTrack.WRITE_NON_BLOCKING);
            if (n < 0) { fail(); return; }
            start += n;
            written += n / 4;
            if (start < end) { retryAfter(4); return; }
            start = end = 0;
            sound.remove();
            ready.run();
        }
    }

    private void fail() {
        // Stop acknowledgements so the sender restores its local output.
        sound.clear();
        start = end = 0;
        audio = null;
    }

    private void convert(byte[] src, int offset, int frames) {
        if (frames == 960) {
            System.arraycopy(src, offset, adjusted, 0, 3840);
            return;
        }
        for (int i = 0; i < frames; i++) {
            int position = i * 959, index = position / (frames - 1);
            int fraction = position % (frames - 1);
            for (int c = 0; c < 4; c += 2) {
                int p = offset + index * 4 + c, q = index == 959 ? p : p + 4;
                int a = (src[p] & 255) | src[p+1] << 8, b = (src[q] & 255) | src[q+1] << 8;
                int value = a + (b - a) * fraction / (frames - 1);
                adjusted[i*4+c] = (byte) value;
                adjusted[i*4+c+1] = (byte) (value >> 8);
            }
        }
    }
}
