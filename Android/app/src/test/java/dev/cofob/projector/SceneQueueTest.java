package dev.cofob.projector;

import static org.junit.Assert.*;
import org.junit.Test;

public class SceneQueueTest {
    private static SceneQueue queue() {
        SceneQueue q = new SceneQueue();
        q.enable(true);
        return q;
    }
    private static byte[] bytes(int n) { return new byte[n]; }

    @Test public void showsEachFrameOnceAtItsTime() {
        SceneQueue q = queue();
        for (int i = 0; i < 12; i++) q.add(bytes(i + 1), 1000 + i * 33);
        assertNull(q.take(900, 834));
        for (int i = 0; i < 12; i++) assertEquals(i + 1, q.take(1000 + i * 33, 934 + i * 33).bytes.length);
        assertNull(q.take(1400, 1334));
        assertTrue(q.live());
        assertEquals(0, q.late());
    }

    @Test public void smoothsJitterAndSkipsOneFrameOfDrift() {
        SceneQueue q = queue();
        for (int i = 0; i < 30; i++) q.add(bytes(i + 1), 1000 + i * 33 + (i % 2) * 9);
        for (int i = 0; i < 10; i++) assertEquals(i + 1, q.take(1005 + i * 33, i * 33).bytes.length);
        assertEquals(12, q.take(1005 + 10 * 33 + 30, 330).bytes.length);
        assertEquals(1, q.late());
    }

    @Test public void computesItselfAfterAGapAndReturnsAfterThreeFrames() {
        SceneQueue q = queue();
        for (int i = 0; i < 3; i++) q.add(bytes(1), 1000 + i * 33);
        for (int i = 0; i < 3; i++) assertNotNull(q.take(1000 + i * 33, 1000 + i * 33));
        assertNull(q.take(1500, 1500));
        assertTrue(q.live());
        assertNull(q.take(1600, 1600));
        assertFalse(q.live());
        q.add(bytes(1), 1700);
        q.add(bytes(1), 1733);
        assertNull(q.take(1700, 1700));
        q.add(bytes(1), 1766);
        assertNotNull(q.take(1700, 1700));
        assertTrue(q.live());
    }

    @Test public void dropsAnOldTimeLineAndLimitsMemory() {
        SceneQueue q = queue();
        for (int i = 0; i < 5; i++) q.add(bytes(1), 5000 + i * 33);
        q.add(bytes(2), 1000);
        assertEquals(1, q.size());
        for (int i = 0; i < 100; i++) q.add(bytes(390000), 2000 + i);
        assertTrue(q.size() <= 21);
        q.enable(false);
        assertEquals(0, q.size());
        q.add(bytes(1), 9000);
        assertEquals(0, q.size());
    }

    @Test public void computesThePresetWhenFramesCannotBeDrawn() {
        SceneQueue q = queue();
        for (int i = 0; i < 40; i++) q.add(bytes(1), 1000 + i * 33);
        assertNotNull(q.take(1000, 1000));
        for (int i = 0; i < 14; i++) q.drawn(false);
        q.drawn(true);
        for (int i = 0; i < 14; i++) q.drawn(false);
        assertTrue(q.live());
        q.drawn(false);
        assertFalse(q.live());
        q.add(bytes(1), 5000);
        assertEquals(0, q.size());
        q.retry();
        q.add(bytes(1), 5000);
        assertEquals(1, q.size());
    }

    @Test public void missingPacketsAreNoLoad() {
        assertEquals(30, SceneQueue.load(10, 10, 30));
        assertEquals(15, SceneQueue.load(5, 10, 30));
        assertEquals(30, SceneQueue.load(0, 0, 30));
    }

    @Test public void namesCaptionsAsTheComputerDoes() {
        assertEquals(0xE40C292C, SceneQueue.name("a"));
        assertEquals(SceneQueue.name("Песня"), SceneQueue.name("Песня"));
    }
}
