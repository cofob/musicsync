package dev.cofob.projector;

import static org.junit.Assert.*;
import org.junit.Test;

public final class VideoReceiverTest {
    @Test public void smoothDesktopJitterWithoutHidingDiscontinuities() {
        VideoReceiver.Cadence cadence = new VideoReceiver.Cadence();
        long target = 2000000000L;
        assertEquals(target,cadence.present(target));
        for (int i=0;i<300;i++) {
            target += 33333333L;
            long presented = cadence.present(target + (i%2 == 0 ? 6000000 : -6000000));
            assertTrue(Math.abs(presented-target) < 1000000);
        }
        assertEquals(target+500000000L,cadence.present(target+500000000L));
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
