package dev.cofob.projector;

import java.io.*;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.*;
import okio.ByteString;

/** Keep a bounded, content-addressed cache. Publish each preset last. */
final class Assets {
    private static void write(File file, ByteBuffer buffer, int limit) throws IOException {
        int length = buffer.getInt();
        if (length < 1 || length > limit || length > buffer.remaining())
            throw new IOException("Asset size");
        try (FileOutputStream stream = new FileOutputStream(file)) {
            stream.write(buffer.array(), buffer.position(), length);
        }
        buffer.position(buffer.position() + length);
    }

    static void store(File preset, byte[] bytes) throws IOException {
        String id = ByteString.of(bytes).sha256().hex();
        if (bytes.length > 2097152 || !preset.getName().equals(id + ".milk"))
            throw new IOException("Invalid asset");
        File root = preset.getParentFile();
        File[] files = root.listFiles((dir, n) -> n.matches("[a-f0-9]{64}\\.milk"));
        if (files != null && files.length >= 16) {
            Arrays.sort(files, Comparator.comparingLong(File::lastModified));
            for (int i = 0; i <= files.length - 16; i++) {
                File dir = new File(files[i].getPath() + ".textures");
                File[] children = dir.listFiles();
                if (children != null)
                    for (File child : children) child.delete();
                dir.delete();
                files[i].delete();
            }
        }
        ByteBuffer b = ByteBuffer.wrap(bytes);
        File temp = new File(root, id + ".part");
        write(temp, b, 1048576);
        for (int i = 0; b.hasRemaining(); i++) {
            int length = b.getInt();
            if (i >= 8 || length < 5 || length > 84 || length > b.remaining())
                throw new IOException("Texture header");
            String name = new String(bytes, b.position(), length, StandardCharsets.US_ASCII);
            if (!name.matches("[a-z0-9_]{1,80}\\.png"))
                throw new IOException("Texture name");
            b.position(b.position() + length);
            File dir = new File(root, preset.getName() + ".textures");
            dir.mkdirs();
            write(new File(dir, name), b, 2097152);
        }
        if (!temp.renameTo(preset))
            throw new IOException("Cannot publish preset");
    }
}
