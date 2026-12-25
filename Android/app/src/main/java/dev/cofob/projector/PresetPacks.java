package dev.cofob.projector;

import java.io.*;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLConnection;
import java.nio.charset.StandardCharsets;
import java.security.DigestInputStream;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.*;
import java.util.zip.*;
import org.json.*;

/**
 * Presets of the Cream of the Crop collection. Another computer translated their shaders, so they load faster than .milk files.
 * PresetCatalog.swift describes the list. The folder has the list and the downloaded parts. A preset is unpacked when it shows.
 * All methods but the getters read files or the network, so call them on a worker.
 */
final class PresetPacks {
    static final String ADDRESS = "https://musicsync-cache.cfb.wtf/milkdrop/";
    /** As in MilkDropKit/CacheVersion.swift. A set for another renderer has other shaders. */
    static final int FORMAT = 1, RENDERER = 6;
    /** The built-in presets, which the app has as files. */
    private static final String BUILT_IN = "Built-in";
    private static final int LARGEST_PART = 64 << 20, LARGEST_PRESET = 4 << 20;

    static final class Preset {
        final String category, name;
        final boolean broken;
        private final String part;
        private final int offset, length;
        Preset(String category, String name, boolean broken, String part, int offset, int length) {
            this.category = category;
            this.name = name;
            this.broken = broken;
            this.part = part;
            this.offset = offset;
            this.length = length;
        }
        String title() { return category + " · " + name; }
    }

    static final class Category {
        final String name;
        final List<Preset> presets = new ArrayList<>();
        final Set<String> parts = new LinkedHashSet<>();
        long size;
        Category(String name) { this.name = name; }
    }

    interface Progress { void at(int percent); }

    private final File folder;
    private final String address;
    private volatile Map<String, Category> saved = Collections.emptyMap();

    PresetPacks(File folder, String address) {
        this.folder = folder;
        this.address = address;
    }

    /** The downloaded categories. */
    Map<String, Category> saved() { return saved; }

    /** Reads the downloaded categories. Those of another version of the app do not work, so they go away. */
    void open() {
        Map<String, Category> all = Collections.emptyMap();
        File list = new File(folder, "gles.json.gz");
        if (list.isFile()) {
            try (InputStream in = new FileInputStream(list)) { all = parse(all(in, LARGEST_PART)); }
            catch (IOException | JSONException ignored) {}
        }
        keep(all);
    }

    /** What the server has for this version of the app, or null for nothing. */
    byte[] fetch() throws IOException {
        try {
            JSONObject index = new JSONObject(new String(get("index.json"), StandardCharsets.UTF_8));
            if (index.getInt("format") != FORMAT) return null;
            String id = index.getJSONObject("latest").optString(String.valueOf(RENDERER));
            JSONArray sets = index.getJSONArray("datasets");
            for (int i = 0; i < sets.length(); i++) {
                JSONObject set = sets.getJSONObject(i), lists = set.optJSONObject("catalogs");
                if (set.getString("id").equals(id) && lists != null && lists.has("gles")) return get(lists.getString("gles"));
            }
            return null;
        } catch (JSONException e) { throw new IOException(e); }
    }

    /** The categories of a list, sorted. Empty for another version. */
    static Map<String, Category> parse(byte[] list) throws IOException, JSONException {
        JSONObject json;
        try (InputStream in = new GZIPInputStream(new ByteArrayInputStream(list))) {
            json = new JSONObject(new String(all(in, LARGEST_PART), StandardCharsets.UTF_8));
        }
        Map<String, Category> result = new TreeMap<>();
        if (json.getInt("format") != FORMAT || json.getInt("renderer") != RENDERER) return result;
        JSONArray names = json.getJSONArray("categories"), parts = json.getJSONArray("chunks"), presets = json.getJSONArray("presets");
        for (int i = 0; i < presets.length(); i++) {
            JSONObject preset = presets.getJSONObject(i);
            JSONArray place = preset.optJSONArray("gles");
            String category = names.getString(preset.getInt("category"));
            if (place == null || preset.has("error") || category.equals(BUILT_IN)) continue;
            String part = parts.getString(place.getInt(0));
            int offset = place.getInt(1), length = place.getInt(2);
            if (!part.matches("[0-9a-f]{64}") || offset < 0 || length < 1 || length > LARGEST_PRESET) throw new IOException("Damaged list of presets");
            Category group = result.get(category);
            if (group == null) result.put(category, group = new Category(category));
            JSONArray defects = preset.optJSONArray("defects");
            group.presets.add(new Preset(category, preset.getString("name"), defects != null && defects.length() > 0, part, offset, length));
            group.parts.add(part);
            group.size += length;
        }
        return result;
    }

    /** Downloads the missing parts of `wanted`, and removes the other categories. */
    void install(byte[] list, Set<String> wanted, Progress progress) throws IOException {
        Map<String, Category> all;
        try { all = parse(list); } catch (JSONException e) { throw new IOException(e); }
        if (!all.keySet().containsAll(wanted)) throw new IOException("Unknown category");
        if (!folder.isDirectory() && !folder.mkdirs()) throw new IOException("No folder for presets");
        Set<String> parts = new LinkedHashSet<>();
        long total = 0, done = 0;
        for (String name : wanted) {
            Category category = all.get(name);
            for (String part : category.parts) if (!file(part).isFile()) parts.add(part);
            if (!has(category)) total += category.size;
        }
        if (folder.getUsableSpace() < total + (32 << 20)) throw new IOException("Not enough space on this device");
        for (String part : parts) {
            done += download(part, done, total, progress);
            if (Thread.interrupted()) throw new InterruptedIOException();
        }
        write(new File(folder, "gles.json.gz"), list);
        all.keySet().retainAll(wanted);
        keep(all);
    }

    /** The file of a downloaded preset for the renderer. */
    void unpack(Preset preset, File target) throws IOException {
        byte[] packed = new byte[preset.length];
        try (RandomAccessFile in = new RandomAccessFile(file(preset.part), "r")) {
            in.seek(preset.offset);
            in.readFully(packed);
        }
        Inflater raw = new Inflater(true);
        try (InputStream in = new InflaterInputStream(new ByteArrayInputStream(packed), raw)) { write(target, all(in, LARGEST_PRESET)); }
        finally { raw.end(); }
    }

    private File file(String part) { return new File(folder, part + ".bin"); }

    private boolean has(Category category) {
        for (String part : category.parts) if (!file(part).isFile()) return false;
        return true;
    }

    /** Shows the complete categories of `all`, and removes the files that they do not need. */
    private void keep(Map<String, Category> all) {
        Map<String, Category> complete = new TreeMap<>();
        Set<String> files = new HashSet<>();
        for (Category category : all.values()) {
            if (!has(category)) continue;
            complete.put(category.name, category);
            for (String part : category.parts) files.add(part + ".bin");
        }
        if (!complete.isEmpty()) files.add("gles.json.gz");
        saved = complete;
        File[] present = folder.listFiles();
        if (present != null) for (File file : present) if (!files.contains(file.getName())) file.delete();
    }

    private InputStream connect(String path) throws IOException {
        URLConnection connection = new URL(address + path).openConnection();
        connection.setConnectTimeout(8000);
        connection.setReadTimeout(20000);
        if (connection instanceof HttpURLConnection && ((HttpURLConnection) connection).getResponseCode() != 200)
            throw new IOException("The server answered " + ((HttpURLConnection) connection).getResponseCode());
        return connection.getInputStream();
    }

    private byte[] get(String path) throws IOException {
        try (InputStream in = connect(path)) { return all(in, LARGEST_PART); }
    }

    /** The name of a part is the hash of its bytes. */
    private long download(String part, long before, long total, Progress progress) throws IOException {
        File temporary = new File(folder, "download");
        MessageDigest hash;
        try { hash = MessageDigest.getInstance("SHA-256"); } catch (NoSuchAlgorithmException e) { throw new IOException(e); }
        long size = 0;
        int shown = -1;
        try (InputStream in = new DigestInputStream(connect("chunks/" + part + ".bin"), hash); OutputStream out = new FileOutputStream(temporary)) {
            byte[] bytes = new byte[65536];
            for (int n; (n = in.read(bytes)) > 0;) {
                if ((size += n) > LARGEST_PART || Thread.interrupted()) throw new InterruptedIOException();
                out.write(bytes, 0, n);
                int percent = (int) Math.min(100, 100 * (before + size) / Math.max(1, total));
                if (percent != shown) progress.at(shown = percent);
            }
        }
        StringBuilder name = new StringBuilder();
        for (byte b : hash.digest()) name.append(String.format(Locale.ROOT, "%02x", b));
        if (!name.toString().equals(part)) throw new IOException("A download is damaged");
        if (!temporary.renameTo(file(part))) throw new IOException("Cannot save the presets");
        return size;
    }

    private static void write(File target, byte[] bytes) throws IOException {
        File temporary = new File(target.getPath() + ".part");
        try (OutputStream out = new FileOutputStream(temporary)) { out.write(bytes); }
        if (!temporary.renameTo(target)) throw new IOException("Cannot write " + target.getName());
    }

    private static byte[] all(InputStream in, int most) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] bytes = new byte[65536];
        for (int n; (n = in.read(bytes)) > 0;) {
            out.write(bytes, 0, n);
            if (out.size() > most) throw new IOException("A file of the preset cache is too large");
        }
        return out.toByteArray();
    }
}
