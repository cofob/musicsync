package dev.cofob.projector;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicBoolean;
import org.json.JSONObject;

/** Only the foreground receiver listens. The link is plain TCP without encryption. The saved
 * identifier only tells the paired computer from others, so use it on a trusted network. */
final class ProjectorListener implements AutoCloseable {
    static final int PORT = 8687;
    /** 3: plain TCP and random identifiers. 2 used TLS certificates. */
    private static final int VERSION = 3;
    static final String SERVICE = "_msdisplay._tcp.";

    interface Events {
        void listening();
        void request(Link link, String computer, String id, String code);
        void message(Link link, JSONObject message) throws Exception;
        void audio(Link link, byte[] block);
        void video(Link link, byte[] frame,long sent,long at);
        void scene(Link link, byte[] frame,long sent,long at);
        void closed(Link link);
        void unavailable();
    }

    private final Events events;
    private final String id;
    private final int scene;
    private volatile ServerSocket server;
    private volatile boolean stopped;
    private volatile Link active;
    /** scene: the version of the frames that this device can draw. */
    ProjectorListener(String id, int scene, Events events) { this.id = id; this.scene = scene; this.events = events; }

    void start() { new Thread(this::listen, "Projector listener").start(); }

    private void listen() {
        try (ServerSocket s = new ServerSocket()) {
            server = s;
            if (stopped) return;
            s.setReuseAddress(true);
            s.bind(new InetSocketAddress(PORT), 3);
            events.listening();
            while (!stopped) {
                Socket socket = s.accept();
                InetAddress ip = socket.getInetAddress();
                if (stopped || !(ip.isSiteLocalAddress() || ip.isLoopbackAddress() ||
                        ip.isLinkLocalAddress() || (ip instanceof Inet6Address && (ip.getAddress()[0] & 254) == 252))) {
                    socket.close();
                    continue;
                }
                Link old = active;
                if (old != null) {
                    // The paired computer is back after a break that this side has not noticed yet.
                    if (!old.accepted || !old.socket.getInetAddress().equals(ip)) {
                        socket.close();
                        continue;
                    }
                    old.cancel();
                }
                Link link = new Link(socket);
                synchronized (this) { active = link; }
                if (stopped) link.cancel();
                new Thread(() -> serve(link), "Projector reader").start();
            }
        } catch (Exception ex) {
            if (!stopped) events.unavailable();
        }
    }

    public void close() {
        stopped = true;
        Link link = active;
        if (link != null) link.cancel();
        try { if (server != null) server.close(); } catch (IOException ignored) {}
    }

    static final class Link {
        final Socket socket;
        final ArrayBlockingQueue<String> outbound = new ArrayBlockingQueue<>(64);
        final CountDownLatch decision = new CountDownLatch(1);
        private final AtomicBoolean closing = new AtomicBoolean();
        volatile boolean accepted;
        volatile Thread writer;
        Link(Socket socket) { this.socket = socket; }
        void decide(boolean allow) { accepted = allow; decision.countDown(); }
        void send(String text) {
            if (!outbound.offer(text)) cancel();
        }
        void cancel() {
            decision.countDown();
            if (writer != null) writer.interrupt();
            if (!closing.compareAndSet(false, true)) return;
            try { socket.close(); } catch (IOException ignored) {}
        }
        private void write(DataOutputStream out) {
            try {
                while (!socket.isClosed()) text(out, outbound.take());
            } catch (Exception ignored) {
                cancel();
            }
        }
    }

    static void text(DataOutputStream out, String text) throws IOException {
        byte[] bytes = text.getBytes(StandardCharsets.UTF_8);
        out.writeInt(bytes.length);
        out.write(bytes);
        out.flush();
    }

    static byte[] read(DataInputStream in, int n, boolean approved) throws IOException {
        // Positive lengths carry UTF-8 JSON. Only one fixed-size PCM format
        // is accepted on this protocol, and only after pairing.
        if (n == -3864 && approved) n = 3864;
        else if (n <= 0 || n > (approved ? 3 * 1024 * 1024 : 4096))
            throw new IOException("Invalid frame");
        byte[] bytes = new byte[n];
        in.readFully(bytes);
        return bytes;
    }

    private void serve(Link link) {
        try (Socket socket = link.socket) {
            socket.setTcpNoDelay(true);
            socket.setSoTimeout(7000);
            DataInputStream in = new DataInputStream(new BufferedInputStream(socket.getInputStream()));
            DataOutputStream out = new DataOutputStream(new BufferedOutputStream(socket.getOutputStream()));
            JSONObject hello = new JSONObject(new String(read(in, in.readInt(), false), StandardCharsets.UTF_8));
            if (!"hello".equals(hello.optString("type")) || hello.optInt("v") != VERSION || hello.optInt("sync") != 1) return;
            String desktop = hello.optString("id"), code = hello.optString("code");
            if (!desktop.matches("[a-f0-9]{64}") || !code.matches("[0-9]{6}")) return;
            String name = hello.optString("name", "Computer").replaceAll("[\\p{Cc}\\p{Cf}]", "");
            events.request(link, name.substring(0, Math.min(64, name.length())), desktop, code);
            if (!link.decision.await(45, TimeUnit.SECONDS) || !link.accepted) {
                text(out, "{\"type\":\"denied\"}");
                return;
            }
            text(out, new JSONObject().put("type","hello").put("v",VERSION).put("id",id).put("sync",1).put("prepare",1).put("avc",1).put("buffered",1).put("scene",scene).put("overlap",1).put("titles",1)
                .put("name", android.os.Build.MODEL).toString());
            socket.setSoTimeout(20000);
            link.writer = new Thread(() -> link.write(out), "Projector writer");
            link.writer.start();
            while (!stopped) {
                int length = in.readInt();
                if (length < -SceneQueue.BASE && length >= -SceneQueue.BASE-SceneQueue.LIMIT) {
                    long sent = in.readLong(), at = in.readLong();
                    byte[] scene = new byte[-length-SceneQueue.BASE];
                    in.readFully(scene);
                    events.scene(link,scene,sent,at);
                    continue;
                }
                boolean timed = length < -2097152;
                int base = timed ? 2097152 : 65536;
                if (length < -base && length >= -base-1048576) {
                    long sent = timed ? in.readLong() : 0;
                    long at = timed ? in.readLong() : 0;
                    byte[] video = new byte[-length-base];
                    in.readFully(video);
                    events.video(link,video,sent,at);
                    continue;
                }
                byte[] frame = read(in, length, true);
                if (length < 0) events.audio(link, frame);
                else events.message(link, new JSONObject(new String(frame, StandardCharsets.UTF_8)));
            }
        } catch (Exception ignored) {
            // Network errors, invalid frames and timeouts all discard this session.
        } finally {
            link.cancel();
            events.closed(link);
            synchronized (this) { if (active == link) active = null; }
        }
    }
}
