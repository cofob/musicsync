package dev.cofob.projector;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.util.Arrays;

/** Timeline shared by the decoder and GL thread. The decoder may be far ahead of the speaker. */
final class StreamPcm {
    private static final int CAPACITY = 131072;
    private final short[] ring = new short[CAPACITY * 2];
    private int rate, channels;
    private long startUs, written, positionUs = Long.MIN_VALUE;

    synchronized void format(int sampleRate, int count) {
        rate = sampleRate;
        channels = count;
        written = 0;
        positionUs = Long.MIN_VALUE;
    }

    synchronized void position(long us) { positionUs = us; }

    synchronized void append(ByteBuffer data, long pts) {
        if (rate <= 0 || channels <= 0) return;
        if (written == 0 || Math.abs(pts - startUs - written * 1000000L / rate) > 50000) {
            startUs = pts;
            written = 0;
        }
        ByteBuffer b = data.duplicate().order(ByteOrder.LITTLE_ENDIAN);
        int stride = channels * 2;
        for (int p = b.position(); p <= b.limit() - stride; p += stride) {
            int index = (int) (written++ & (CAPACITY - 1)) * 2;
            ring[index] = b.getShort(p);
            ring[index + 1] = channels == 1 ? ring[index] : b.getShort(p + 2);
        }
    }

    // MilkDrop and the classic spectrum consume stereo at 48 kHz.
    synchronized void read(short[] dst, int leadMs) {
        if (written == 0 || positionUs == Long.MIN_VALUE) {
            Arrays.fill(dst, (short) 0);
            return;
        }
        double end = Math.min(written, (positionUs - startUs + leadMs * 1000L) * rate / 1e6);
        long first = Math.max(0, written - CAPACITY);
        for (int i = 0; i < dst.length; i += 2) {
            double at = end - ((dst.length - i) / 2) * (rate / 48000.0);
            if (at < first || at >= written) {
                dst[i] = dst[i + 1] = 0;
                continue;
            }
            int a = ((int) (long) at & (CAPACITY - 1)) * 2;
            int b = (long) at + 1 < written ? (a + 2) % ring.length : a;
            double f = at - (long) at;
            for (int c = 0; c < 2; c++)
                dst[i+c] = (short) (ring[a+c] + (ring[b+c] - ring[a+c]) * f);
        }
    }
}
