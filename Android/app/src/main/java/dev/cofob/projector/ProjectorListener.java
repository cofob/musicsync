package dev.cofob.projector;

import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicBoolean;
import javax.net.ssl.*;
import okio.ByteString;
import org.json.JSONObject;

/** Only the foreground receiver listens. TLS proves possession of each private
 * key. The UI compares both certificate fingerprints before trusting a peer. */
final class ProjectorListener implements AutoCloseable {
    static final int PORT = 8687;
    static final String SERVICE = "_msdisplay._tcp.";
    private static final String ALIAS = "MusicSync.display.v2";

    interface Events {
        void listening();
        void request(Link link, String computer, String pin, String code);
        void message(Link link, JSONObject message) throws Exception;
        void audio(Link link, byte[] block);
        void video(Link link, byte[] frame,long sent,long at);
        void closed(Link link);
        void unavailable();
    }

    private final Events events;
    private volatile SSLServerSocket server;
    private volatile boolean stopped;
    private volatile Link active;
    ProjectorListener(Events events) { this.events = events; }

    private static SSLContext identity() throws GeneralSecurityException, IOException {
        KeyStore keys = KeyStore.getInstance("AndroidKeyStore");
        keys.load(null);
        // Android 11 Conscrypt signs a precomputed TLS digest via NONEwithECDSA.
        // Replace only legacy keys whose immutable authorizations exclude that operation.
        boolean generate = !keys.containsAlias(ALIAS);
        if (!generate) {
            PrivateKey key = (PrivateKey) keys.getKey(ALIAS, null);
            android.security.keystore.KeyInfo info = KeyFactory.getInstance("EC", "AndroidKeyStore")
                .getKeySpec(key, android.security.keystore.KeyInfo.class);
            generate = !java.util.Arrays.asList(info.getDigests()).contains(KeyProperties.DIGEST_NONE);
        }
        if (generate) {
            KeyPairGenerator generator = KeyPairGenerator.getInstance("EC", "AndroidKeyStore");
            generator.initialize(new KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
                .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_NONE).build());
            generator.generateKeyPair();
        }
        KeyManagerFactory managers = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        managers.init(keys, null);
        // No public CA. The app checks the pinned leaf after the TLS handshake,
        // before any player messages can reach the renderer.
        X509TrustManager trust = new X509TrustManager() {
            public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
            public void checkClientTrusted(X509Certificate[] chain, String auth) throws CertificateException {
                if (chain == null || chain.length == 0) throw new CertificateException("Client identity required");
            }
            public void checkServerTrusted(X509Certificate[] chain, String auth) throws CertificateException {
                throw new CertificateException();
            }
        };
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(managers.getKeyManagers(), new TrustManager[] {trust}, null);
        return tls;
    }

    void start() { new Thread(this::listen, "Projector TLS").start(); }

    private void listen() {
        try (SSLServerSocket s = (SSLServerSocket) identity().getServerSocketFactory().createServerSocket()) {
            server = s;
            if (stopped) return;
            s.setReuseAddress(true);
            s.setNeedClientAuth(true);
            s.setEnabledProtocols(new String[] {"TLSv1.3", "TLSv1.2"});
            s.bind(new InetSocketAddress(PORT), 3);
            events.listening();
            while (!stopped) {
                SSLSocket socket = (SSLSocket) s.accept();
                InetAddress ip = socket.getInetAddress();
                if (stopped || active != null || !(ip.isSiteLocalAddress() || ip.isLoopbackAddress() ||
                        ip.isLinkLocalAddress() || (ip instanceof Inet6Address && (ip.getAddress()[0] & 254) == 252))) {
                    socket.close();
                    continue;
                }
                Link link = new Link(socket);
                active = link;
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
        final SSLSocket socket;
        final ArrayBlockingQueue<String> outbound = new ArrayBlockingQueue<>(64);
        final CountDownLatch decision = new CountDownLatch(1);
        private final AtomicBoolean closing = new AtomicBoolean();
        volatile boolean accepted;
        volatile Thread writer;
        Link(SSLSocket socket) { this.socket = socket; }
        void decide(boolean allow) { accepted = allow; decision.countDown(); }
        void send(String text) {
            if (!outbound.offer(text)) cancel();
        }
        void cancel() {
            decision.countDown();
            if (writer != null) writer.interrupt();
            if (!closing.compareAndSet(false, true)) return;
            // Conscrypt writes a TLS close alert even when cancel is called from onPause.
            new Thread(() -> {
                try { socket.close(); } catch (IOException ignored) {}
            }, "Projector TLS close").start();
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
        try (SSLSocket socket = link.socket) {
            socket.setTcpNoDelay(true);
            socket.setSoTimeout(7000);
            socket.startHandshake();
            SSLSession tls = socket.getSession();
            byte[] desktop = tls.getPeerCertificates()[0].getEncoded();
            byte[] receiver = tls.getLocalCertificates()[0].getEncoded();
            String pin = ByteString.of(desktop).sha256().hex();
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            digest.update(desktop);
            String code = ByteString.of(digest.digest(receiver)).hex().substring(0, 12).toUpperCase(java.util.Locale.US);
            DataInputStream in = new DataInputStream(new BufferedInputStream(socket.getInputStream()));
            DataOutputStream out = new DataOutputStream(new BufferedOutputStream(socket.getOutputStream()));
            JSONObject hello = new JSONObject(new String(read(in, in.readInt(), false), StandardCharsets.UTF_8));
            if (!"hello".equals(hello.optString("type")) || hello.optInt("v") != 2 || hello.optInt("sync") != 1) return;
            String name = hello.optString("name", "Computer").replaceAll("[\\p{Cc}\\p{Cf}]", "");
            events.request(link, name.substring(0, Math.min(64, name.length())), pin, code);
            if (!link.decision.await(45, TimeUnit.SECONDS) || !link.accepted) {
                text(out, "{\"type\":\"denied\"}");
                return;
            }
            text(out, new JSONObject().put("type","hello").put("v",2).put("sync",1).put("prepare",1).put("avc",1).put("buffered",1)
                .put("name", android.os.Build.MODEL).toString());
            socket.setSoTimeout(20000);
            link.writer = new Thread(() -> link.write(out), "Projector writer");
            link.writer.start();
            while (!stopped) {
                int length = in.readInt();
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
            // TLS errors, invalid frames and timeouts all discard this session.
        } finally {
            link.cancel();
            events.closed(link);
            active = null;
        }
    }
}
