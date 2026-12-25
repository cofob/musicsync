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
    @Test public void usesHeadroomOnlyWhenKnown() {
        assertFalse(DisplayProfile.hot(0, Float.NaN, true));
        assertTrue(DisplayProfile.hot(3, Float.NaN, false));
        assertTrue(DisplayProfile.hot(0, .9f, false));
        assertFalse(DisplayProfile.hot(0, .8f, false));
        assertTrue(DisplayProfile.hot(0, .8f, true));
        assertFalse(DisplayProfile.hot(0, .7f, true));
    }

    @Test public void systemPressureWithoutReadableTemperature() {
        assertEquals(0,DisplayProfile.systemTier(1));
        assertEquals(1,DisplayProfile.systemTier(2));
        assertEquals(2,DisplayProfile.systemTier(3));
        assertEquals(3,DisplayProfile.systemTier(4));
        assertEquals(3,DisplayProfile.systemTier(6));
    }

    @Test public void hysteresisAndEmergencyPacing() {
        DisplayProfile p = new DisplayProfile("rk3326_rgo", "Projector");
        assertEquals(1,DisplayProfile.thermalTier(0,75000));
        assertEquals(2,DisplayProfile.thermalTier(1,78000));
        assertEquals(3,DisplayProfile.thermalTier(2,79800));
        assertEquals(3,DisplayProfile.thermalTier(3,-1));
        assertEquals(3,DisplayProfile.thermalTier(3,77000));
        assertEquals(2,DisplayProfile.thermalTier(3,75500));
        assertEquals(1,DisplayProfile.thermalTier(2,73000));
        assertEquals(0,DisplayProfile.thermalTier(1,71000));
        for (int level=1;level<=3;level++) {
            p.heat = level;
            int frames = 0;
            for (int i=0;i<600;i++)
                if (p.due(level*100000000000L+i*16666667L,0,false)) frames++;
            assertEquals(new int[]{0,300,200,100}[level],frames);
        }
    }

    @Test public void respondsDuringABlend() {
        assertTrue(DisplayProfile.missesBudget(6,400,60));
        assertTrue(DisplayProfile.missesBudget(12,400,60));
        assertFalse(DisplayProfile.missesBudget(15,400,60));
        assertFalse(DisplayProfile.missesBudget(10,400,24));
    }
    @Test public void panelUsesEveryOtherTickEvenAfterAStall() {
        DisplayProfile profile = new DisplayProfile("rk3326_rgo", "Projector");
        assertEquals(30,profile.goal(60),0);
        assertEquals(60,new DisplayProfile("other","Projector").goal(60),0);
        for (int tick = 0; tick < 6000; tick++)
            assertEquals(tick%2 == 0,profile.due(tick*16_555_555L, tick%6, false));
        assertTrue(profile.due(6001*16_555_555L,1,false));
        assertFalse(profile.due(6002*16_555_555L,1,false));
        assertFalse(DisplayProfile.missesBudget(14,500,profile.goal(60)));
        assertTrue(DisplayProfile.missesBudget(12,500,profile.goal(60)));
    }

    @Test public void readsTheRenderProfileOfNewAndOldComputers() throws org.json.JSONException {
        String[] states = {"{}", "{\"exact\":false}", "{\"exact\":true}", "{\"renderProfile\":1,\"exact\":false}",
            "{\"renderProfile\":2,\"exact\":true}", "{\"renderProfile\":0,\"exact\":true}", "{\"renderProfile\":3}", "{\"renderProfile\":-1}"};
        int[] profiles = {0, 0, 2, 1, 2, 0, 0, 0};
        for (int i = 0; i < states.length; i++) {
            assertEquals(states[i], profiles[i], DisplayProfile.renderer(new org.json.JSONObject(states[i]), 0));
            assertEquals(states[i], 0, DisplayProfile.renderer(new org.json.JSONObject(states[i]), 1));
        }
    }

    @Test public void schedulesOnVsyncWithoutDrift() {
        for (int q = 0; q <= 5; q++) {
            DisplayProfile profile = new DisplayProfile();
            int rendered = 0;
            for (int tick = 0; tick < 1200; tick++)
                if (profile.due(1234567890L + tick * 8_333_333L, q, false)) rendered++;
            assertEquals(new int[]{600,600,600,1200,1200,1200}[q], rendered);
            assertTrue(profile.due(99000000000L, q, true));
            assertFalse(profile.due(99008000000L, q, true));
        }
    }

    @Test public void automaticRespectsTheFloorOfTheComputer() {
        DisplayProfile projector = new DisplayProfile("rk3326_rgo", "Projector"), other = new DisplayProfile();
        assertEquals(0, projector.first(0));
        assertEquals(1, projector.ceiling(0));
        assertEquals(2, projector.first(2));
        assertEquals(2, projector.ceiling(2));
        assertEquals(1, other.first(0));
        assertEquals(4, other.ceiling(2));
    }
}
