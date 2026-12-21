package dev.cofob.projector;

import static org.junit.Assert.*;

import java.io.*;
import java.nio.file.Files;
import okio.ByteString;
import org.junit.*;
import org.junit.rules.TemporaryFolder;

public class AssetsTest {
    @Rule public TemporaryFolder cache = new TemporaryFolder();

    private byte[] packet(String name) throws IOException {
        ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        DataOutputStream out = new DataOutputStream(bytes);
        for (String part : new String[] {"[preset00]", name, "image"}) {
            out.writeInt(part.length());
            out.writeBytes(part);
        }
        return bytes.toByteArray();
    }
    private File target(byte[] data) {
        return new File(cache.getRoot(), ByteString.of(data).sha256().hex() + ".milk");
    }
    @Test
    public void extractsPresetAndTexture() throws IOException {
        byte[] data = packet("clouds2.png");
        File file = target(data);
        Assets.store(file, data);
        assertEquals("[preset00]", new String(Files.readAllBytes(file.toPath())));
        assertEquals(5, new File(file + ".textures/clouds2.png").length());
    }
    @Test
    public void rejectsWrongDigestAndTraversal() throws IOException {
        byte[] data = packet("../outside.png");
        File file = target(data);
        assertThrows(IOException.class, () -> Assets.store(file, packet("other.png")));
        assertThrows(IOException.class, () -> Assets.store(file, data));
        assertFalse(file.exists());
        assertFalse(new File(cache.getRoot(), "outside.png").exists());
    }
    @Test
    public void cacheIsBounded() throws IOException {
        for (int i = 0; i < 24; i++) {
            byte[] data = packet("cloud" + i + ".png");
            Assets.store(target(data), data);
        }
        assertEquals(16, cache.getRoot().listFiles((dir, n) -> n.endsWith(".milk")).length);
    }
}
