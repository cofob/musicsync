package dev.cofob.projector;

import static org.junit.Assert.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.security.MessageDigest;
import java.util.*;
import java.util.zip.*;
import org.junit.*;
import org.junit.rules.TemporaryFolder;

public final class PresetPacksTest {
    @Rule public TemporaryFolder temporary = new TemporaryFolder();
    private Path server;
    private File device;

    private static byte[] deflate(String text) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        Deflater raw = new Deflater(9, true);
        try (OutputStream to = new DeflaterOutputStream(out, raw)) { to.write(text.getBytes(StandardCharsets.UTF_8)); }
        return out.toByteArray();
    }

    private String part(byte[] bytes) throws Exception {
        StringBuilder name = new StringBuilder();
        for (byte b : MessageDigest.getInstance("SHA-256").digest(bytes)) name.append(String.format("%02x", b));
        Files.write(server.resolve("chunks/" + name + ".bin"), bytes);
        return name.toString();
    }

    /** Two presets in Dancer, one in Fractal, and one that the app has itself. */
    private void publish(String set, int renderer, String version) throws Exception {
        byte[] a = deflate("a" + version), b = deflate("b" + version), c = deflate("c" + version);
        byte[] both = Arrays.copyOf(a, a.length + b.length);
        System.arraycopy(b, 0, both, a.length, b.length);
        String json = "{\"format\":1,\"renderer\":" + renderer + ",\"categories\":[\"Built-in\",\"Fractal\",\"Dancer\"],\"chunks\":[\"" + part(both) + "\",\"" + part(c)
            + "\"],\"presets\":[{\"name\":\"Known\",\"category\":0,\"gles\":[0,0,1]},{\"name\":\"C / slash\",\"category\":1,\"gles\":[1,0," + c.length
            + "]},{\"name\":\"A\",\"category\":2,\"gles\":[0,0," + a.length + "]},{\"name\":\"B\",\"category\":2,\"defects\":[\"code\"],\"gles\":[0," + a.length + ","
            + b.length + "]},{\"name\":\"No picture\",\"category\":2,\"error\":\"it does not load\"}]}";
        Files.createDirectories(server.resolve("datasets/" + set));
        try (OutputStream out = new GZIPOutputStream(Files.newOutputStream(server.resolve("datasets/" + set + "/gles.json.gz")))) {
            out.write(json.getBytes(StandardCharsets.UTF_8));
        }
        Files.write(server.resolve("index.json"), ("{\"format\":1,\"latest\":{\"2\":\"old\",\"" + renderer + "\":\"" + set + "\"},\"datasets\":[{\"id\":\"old\",\"manifest\":\"x\"},"
            + "{\"id\":\"" + set + "\",\"catalogs\":{\"gles\":\"datasets/" + set + "/gles.json.gz\"}}]}").getBytes(StandardCharsets.UTF_8));
    }

    private PresetPacks packs() {
        PresetPacks packs = new PresetPacks(device, server.toUri().toString());
        packs.open();
        return packs;
    }

    private String text(PresetPacks packs, PresetPacks.Preset preset) throws IOException {
        File file = temporary.newFile();
        packs.unpack(preset, file);
        return new String(Files.readAllBytes(file.toPath()), StandardCharsets.UTF_8);
    }

    @Before public void serve() throws Exception {
        server = temporary.newFolder("server").toPath();
        Files.createDirectories(server.resolve("chunks"));
        device = new File(temporary.getRoot(), "device");
        publish("one", PresetPacks.RENDERER, "1");
    }

    @Test public void downloadsWholeCategories() throws Exception {
        PresetPacks packs = packs();
        assertTrue(packs.saved().isEmpty());
        byte[] list = packs.fetch();
        assertEquals(Arrays.asList("Dancer", "Fractal"), new ArrayList<>(PresetPacks.parse(list).keySet()));
        List<Integer> progress = new ArrayList<>();
        packs.install(list, Collections.singleton("Dancer"), progress::add);
        assertEquals(100, (int) progress.get(progress.size() - 1));

        // Another start of the app reads them from the device.
        PresetPacks again = packs();
        assertEquals(Collections.singleton("Dancer"), again.saved().keySet());
        List<PresetPacks.Preset> presets = again.saved().get("Dancer").presets;
        assertEquals("Dancer · A", presets.get(0).title());
        assertEquals("a1", text(again, presets.get(0)));
        assertEquals("b1", text(again, presets.get(1)));
        assertFalse(presets.get(0).broken);
        assertTrue(presets.get(1).broken);

        // A category without its mark goes away with its file.
        again.install(list, Collections.singleton("Fractal"), percent -> {});
        assertEquals(Collections.singleton("Fractal"), again.saved().keySet());
        assertEquals("c1", text(again, again.saved().get("Fractal").presets.get(0)));
        assertEquals(2, device.list().length);
        again.install(list, Collections.emptySet(), percent -> {});
        assertEquals(0, device.list().length);
    }

    @Test public void aNewSetReplacesTheParts() throws Exception {
        PresetPacks packs = packs();
        packs.install(packs.fetch(), Collections.singleton("Dancer"), percent -> {});
        publish("two", PresetPacks.RENDERER, "2");
        packs.install(packs.fetch(), Collections.singleton("Dancer"), percent -> {});
        assertEquals("a2", text(packs, packs.saved().get("Dancer").presets.get(0)));
        assertEquals(2, device.list().length);
    }

    @Test public void refusesOtherVersionsAndDamage() throws Exception {
        PresetPacks packs = packs();
        byte[] list = packs.fetch();
        try (DirectoryStream<Path> parts = Files.newDirectoryStream(server.resolve("chunks"))) {
            for (Path part : parts) Files.write(part, new byte[]{1, 2, 3});
        }
        assertThrows(IOException.class, () -> packs.install(list, Collections.singleton("Dancer"), percent -> {}));
        assertTrue(packs.saved().isEmpty());
        publish("next", PresetPacks.RENDERER + 1, "1");
        assertNull(packs.fetch());
    }
}
