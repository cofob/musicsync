package dev.cofob.projector;

import static org.junit.Assert.*;
import org.junit.Test;

public final class VideoReceiverTest {
    @Test public void smoothDesktopJitterWithoutHidingDiscontinuities() {
        VideoReceiver.Cadence cadence = new VideoReceiver.Cadence(new RefreshClock());
        long target = 2000000000L;
        assertEquals(target,cadence.present(target));
        for (int i=0;i<300;i++) {
            target += 33333333L;
            long presented = cadence.present(target + (i%2 == 0 ? 6000000 : -6000000));
            assertTrue(Math.abs(presented-target) < 1000000);
        }
        assertEquals(target+500000000L,cadence.present(target+500000000L));
    }

    /** 60.38 Hz, as the rk3326_rgo projector has. */
    private static final double REFRESH = 1332 * 746 / 60e6 * 1e9;
    private static RefreshClock panel() {
        RefreshClock clock = new RefreshClock();
        java.util.Random random = new java.util.Random(1);
        // Every refresh at first, then two per second as during video.
        long tick = 100;
        for (int i=0;i<200;i++) {
            clock.sample(Math.round(tick * REFRESH) + random.nextInt(200000) - 100000,60);
            tick += i < 60 ? 1 : 30;
        }
        assertEquals(REFRESH,clock.period(),200);
        return clock;
    }
    // The refreshes between two pictures, as the compositor shows them.
    private static int uneven(double frame,int jitterMs) {
        VideoReceiver.Cadence cadence = new VideoReceiver.Cadence(panel());
        java.util.Random random = new java.util.Random(2);
        long before = 0;
        int result = 0;
        for (int i=0;i<9000;i++) {
            // The receiver knows its deadline in whole milliseconds.
            long target = Math.round((80000 + i * frame / 1e6) + (random.nextDouble() - .5) * 2 * jitterMs) * 1000000;
            long shown = (long) Math.ceil(cadence.present(target) / REFRESH);
            assertTrue(Math.abs(shown * REFRESH - target) < 25000000);
            if (i > 0 && shown - before != 2) result++;
            before = shown;
        }
        return result;
    }
    @Test public void everyPictureStaysForTwoRefreshes() {
        assertEquals(0,uneven(2 * REFRESH,3));
        // 30 FPS on this panel needs a third refresh every 2.6 seconds. No more than that.
        assertEquals(114,uneven(1e9 / 30,3),3);
    }

    @Test public void aLostPictureKeepsTheRhythm() {
        VideoReceiver.Cadence cadence = new VideoReceiver.Cadence(panel());
        java.util.Random random = new java.util.Random(3);
        long before = 0, last = 0;
        for (int i=0;i<9000;i++) {
            if (i % 97 == 5) continue;
            long target = Math.round((80000 + i * 2 * REFRESH / 1e6) + (random.nextDouble() - .5) * 16) * 1000000;
            long shown = (long) Math.ceil(cadence.present(target) / REFRESH);
            if (i > 0) assertEquals(2 * (i - last),shown - before);
            before = shown;
            last = i;
        }
    }

    @Test public void resumeOnlyFromAnIndependentPictureAfterCooling() {
        VideoReceiver.Gate gate = new VideoReceiver.Gate();
        byte[] key = {0,0,1,7,0,0,0,1,0x65};
        byte[] delta = {0,0,1,0x41};
        assertFalse(gate.accept(delta,0));
        assertTrue(gate.accept(key,0));
        assertTrue(gate.accept(delta,2));
        assertFalse(gate.accept(delta,3));
        assertTrue(gate.accept(key,3));
        assertFalse(gate.accept(delta,2));
        assertTrue(gate.accept(key,2));
        assertTrue(gate.accept(delta,1));
    }
}
