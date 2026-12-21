package dev.cofob.projector;

import static org.junit.Assert.*;
import org.junit.Test;

public final class DisplayProfileTest {
    @Test public void fitsTheActualSurface() {
        assertArrayEquals(new int[] {1280, 960}, DisplayProfile.dimensions(1600, 1200, 3));
        assertArrayEquals(new int[] {640, 268}, DisplayProfile.dimensions(3440, 1440, 1));
        assertArrayEquals(new int[] {720, 1280}, DisplayProfile.dimensions(720, 1280, 4));
        assertArrayEquals(new int[] {3440, 1440}, DisplayProfile.dimensions(3440, 1440, 5));
        assertArrayEquals(new int[] {3840, 2160}, DisplayProfile.dimensions(7680, 4320, 5));
    }
    @Test public void targetsStableCadenceBeforeReducingResolution() {
        assertTrue(DisplayProfile.overloaded(2, 60, 26));
        assertTrue(DisplayProfile.overloaded(2, 60, 30));
        assertFalse(DisplayProfile.overloaded(1, 60, 40));
        assertFalse(DisplayProfile.overloaded(2, 24, 24));
        assertTrue(DisplayProfile.overloaded(1, 30, 26));
        assertTrue(DisplayProfile.overloaded(3, 60, 42));
    }
    @Test public void schedulesOnVsyncWithoutDrift() {
        for (int q = 0; q <= 5; q++) {
            DisplayProfile profile = new DisplayProfile();
            int rendered = 0;
            for (int tick = 0; tick < 1200; tick++)
                if (profile.due(1234567890L + tick * 8_333_333L, DisplayProfile.cap(q, false, false))) rendered++;
            assertEquals(new int[]{600,600,600,1200,1200,1200}[q], rendered);
            assertTrue(profile.due(99000000000L, DisplayProfile.cap(q, true, false)));
            assertFalse(profile.due(99008000000L, DisplayProfile.cap(q, true, false)));
        }
    }
    @Test public void capsWeakAndHotDevices() {
        assertEquals(30, DisplayProfile.cap(1, false, true));
        assertEquals(30, DisplayProfile.cap(4, false, true));
        assertEquals(24, DisplayProfile.cap(4, true, true));
        assertEquals(0, DisplayProfile.cap(4, false, false));
    }
    @Test public void usesHeadroomOnlyWhenKnown() {
        assertFalse(DisplayProfile.hot(0, Float.NaN, true));
        assertTrue(DisplayProfile.hot(3, Float.NaN, false));
        assertTrue(DisplayProfile.hot(0, .9f, false));
        assertFalse(DisplayProfile.hot(0, .8f, false));
        assertTrue(DisplayProfile.hot(0, .8f, true));
        assertFalse(DisplayProfile.hot(0, .7f, true));
    }
}
