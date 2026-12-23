package dev.cofob.projector;

import static org.junit.Assert.*;
import java.io.*;
import java.net.ProtocolException;
import java.nio.*;
import java.util.*;
import org.junit.Test;

public final class StationTest {
    @Test public void acceptsOnlyWebStreams() {
        assertEquals("https://radio.example/live.m3u8", Station.streamUrl(" https://radio.example/live.m3u8 "));
        assertEquals("http://[::1]:8000/", Station.streamUrl("http://[::1]:8000/"));
        for (String bad : new String[]{"file:///tmp/x", "http://user:pass@example.com/", "mpd://box", "http:///path", "http://box:65536"})
            assertThrows(IllegalArgumentException.class, () -> Station.streamUrl(bad));
    }

    @Test public void passwordIsOneArgument() {
        assertEquals("\"a\\\"b\\\\c\"", MpdClient.quote("a\"b\\c"));
        assertThrows(IllegalArgumentException.class, () -> MpdClient.quote("p\nstop"));
        assertThrows(IllegalArgumentException.class, () -> MpdClient.quote("\r"));
    }

    @Test public void readsOneResponseAtATime() throws IOException {
        BufferedReader in = new BufferedReader(new StringReader(
            "state: play\nOK\nArtist: A\nTitle: B: C\nOK\nACK [4@0] {play} denied\n"));
        assertEquals("play", MpdClient.response(in).get("state"));
        assertEquals("A — B: C", MpdClient.title(MpdClient.response(in)));
        assertThrows(ProtocolException.class, () -> MpdClient.response(in));
        assertThrows(EOFException.class, () -> MpdClient.response(in));
        assertEquals("title.flac", MpdClient.title(Collections.singletonMap("file","folder/title.flac")));
    }

    @Test public void usesSpeakerClockInsteadOfNewestBuffer() {
        StreamPcm pcm = new StreamPcm();
        pcm.format(48000, 2);
        ByteBuffer b = ByteBuffer.allocate(480 * 4).order(ByteOrder.LITTLE_ENDIAN);
        for (short i = 1; i <= 480; i++) b.putShort(i).putShort((short) -i);
        b.flip();
        pcm.append(b, 1000000);
        assertEquals(0, b.position());
        short[] frame = new short[4];
        pcm.read(frame, 0);
        assertArrayEquals(new short[4], frame);
        pcm.position(1002000);
        pcm.read(frame, 1);
        assertArrayEquals(new short[]{143,-143,144,-144}, frame);
        pcm.append(b, 5000000);
        pcm.read(frame, 0);
        assertArrayEquals(new short[4], frame);
    }

    @Test public void resamplesMonoAndClearsHistoryOnChange() {
        StreamPcm pcm = new StreamPcm();
        pcm.format(24000, 1);
        pcm.append(ByteBuffer.wrap(new byte[]{10,0,20,0,30,0}), 0);
        pcm.position(125);
        short[] frame = new short[8];
        pcm.read(frame, 0);
        assertArrayEquals(new short[]{20,20,25,25,30,30,30,30}, frame);
        pcm.format(44100, 2);
        pcm.read(frame, 0);
        assertArrayEquals(new short[8], frame);
    }
}
