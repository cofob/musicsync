package dev.cofob.projector;

import static org.junit.Assert.*;
import org.junit.Test;

public class SyncClockTest {
    @Test public void bufferAbsorbsBurstsWithoutMovingPresentation() {
        SyncClock c = new SyncClock();
        assertTrue(c.sample(100000,10012,100024));
        assertEquals(300,c.buffer(101000));
        assertEquals(101300,c.deadline(11000,11300,101270));
        assertEquals(480,c.buffer(102000));
        assertEquals(102850,c.deadline(12000,12850,102420,1000));
        assertEquals(300,c.buffer(140000));
    }

    @Test public void delayedPacketsMeetOneDeadline() {
        SyncClock c = new SyncClock();
        // Receiver uptime is 90 s ahead. Each direction takes 12 ms.
        assertTrue(c.sample(100000, 10012, 100024));
        for (int ms : new int[]{12, 38, 6, 55, 10}) {
            long arrival = 101000 + ms;
            assertEquals(ms, c.age(11000, arrival));
            assertEquals(101120, c.deadline(11000, 11120, arrival));
        }
        assertFalse(c.sample(102000, 12012, 102320));
        assertEquals(103100, c.deadline(13000, 13100, 103012));
    }

    @Test public void jitterAndAudioIncreaseLookahead() {
        SyncClock c = new SyncClock();
        c.sample(2000, 10010, 2020);
        int base = c.lead(16, 0);
        assertTrue(c.lead(16, 90) > base);
        for (int i = 0; i < 50; i++)
            c.deadline(11000+i*20,11100+i*20,3010+i*20+(i%2)*30);
        assertTrue(c.lead(16, 0) > base);
        assertEquals(240, c.lead(16, 200));
        for (int i = 0; i < 150; i++)
            c.deadline(13000+i*20,13100+i*20,5010+i*20);
        assertTrue(c.lead(16, 0) <= base + 3);
    }

    @Test public void missingAndExpiredClocksPreserveRelativeLead() {
        SyncClock c = new SyncClock();
        assertEquals(2100, c.deadline(8000, 8100, 2000));
        assertFalse(c.sample(1200, 10000, 1000));
        assertTrue(c.sample(2000, 8010, 2020));
        assertFalse(c.valid(32020));
        assertEquals(35100, c.deadline(44000, 44100, 35000));
        assertEquals(35500, c.deadline(44000, 990000, 35000));
    }

    @Test public void timestampsAccountForOutputHardwareAndDrift() {
        assertEquals(35, SyncClock.tail(4800, 4000, 2880, 995000000, 1000000000), .001);
        assertEquals(20, SyncClock.tail(4800, 3840, -1, 0, 1000000000), .001);
        assertEquals(960, SyncClock.correctedFrames(.9));
        assertEquals(951, SyncClock.correctedFrames(-200));
        assertEquals(969, SyncClock.correctedFrames(200));
    }
}
