package dev.cofob.projector;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;

/** One worker serializes MPD commands and status reads. Audio comes from the httpd output. */
final class MpdClient implements AutoCloseable {
    enum Command { PLAY, PAUSE, PREVIOUS, NEXT }
    interface Listener { void changed(String state, String track); }
    private final String host, password;
    private final int port;
    private final Listener listener;
    private final ScheduledExecutorService worker = Executors.newSingleThreadScheduledExecutor();
    private volatile Socket socket;
    private BufferedReader input;
    private Writer output;

    MpdClient(String host, int port, String password, Listener listener) {
        this.host = host;
        this.port = port;
        this.password = password;
        this.listener = listener;
    }

    void start() { worker.scheduleWithFixedDelay(() -> update(null), 0, 2, TimeUnit.SECONDS); }
    void send(Command command) { worker.execute(() -> update(command)); }

    static String quote(String text) {
        if (text.indexOf('\n') >= 0 || text.indexOf('\r') >= 0 || text.indexOf(0) >= 0)
            throw new IllegalArgumentException("Invalid MPD password");
        return "\"" + text.replace("\\","\\\\").replace("\"","\\\"") + "\"";
    }

    static Map<String,String> response(BufferedReader reader) throws IOException {
        Map<String,String> fields = new HashMap<>();
        for (int i = 0; i < 512; i++) {
            String line = reader.readLine();
            if (line == null) throw new EOFException();
            if (line.equals("OK")) return fields;
            if (line.startsWith("ACK ")) throw new ProtocolException("MPD rejected command");
            int sep = line.indexOf(": ");
            if (sep > 0) fields.put(line.substring(0, sep), line.substring(sep + 2));
        }
        throw new IOException("Too many MPD tags");
    }

    static String title(Map<String,String> tags) {
        String title = tags.getOrDefault("Title", tags.getOrDefault("Name", ""));
        if (title.isEmpty()) {
            String file = tags.getOrDefault("file", "");
            if (!file.contains("://")) title = file.substring(file.lastIndexOf('/') + 1);
        }
        String artist = tags.getOrDefault("Artist", "");
        return artist.isEmpty() ? title : artist + " — " + title;
    }

    private Map<String,String> request(String line) throws IOException {
        output.write(line + "\n");
        output.flush();
        return response(input);
    }

    private void update(Command command) {
        try {
            if (socket == null) {
                Socket s = new Socket();
                socket = s;
                if (worker.isShutdown()) { s.close(); return; }
                s.connect(new InetSocketAddress(host, port), 4000);
                s.setSoTimeout(3500);
                input = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8));
                output = new OutputStreamWriter(s.getOutputStream(), StandardCharsets.UTF_8);
                String greeting = input.readLine();
                if (greeting == null || !greeting.startsWith("OK MPD ")) throw new IOException();
                if (!password.isEmpty()) request("password " + quote(password));
            }
            if (command != null)
                request(command == Command.PAUSE ? "pause 1" : command.name().toLowerCase(Locale.ROOT));
            String state = request("status").get("state");
            if (state == null) throw new IOException();
            listener.changed(state, title(request("currentsong")));
        } catch (IOException e) {
            drop();
            listener.changed("error", e instanceof ProtocolException
                ? "MPD rejected a command. Check password and permissions."
                : "MPD unavailable. Check host and port. Retrying…");
        }
    }

    private void drop() {
        Socket s = socket;
        socket = null;
        if (s != null) try { s.close(); } catch (IOException ignored) {}
    }
    public void close() {
        worker.shutdownNow();
        drop();
    }
}
