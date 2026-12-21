package dev.cofob.projector;

import android.app.Activity;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.media.*;
import android.net.nsd.*;
import android.os.*;
import android.view.*;
import android.widget.*;
import java.io.*;
import java.security.*;
import java.security.cert.*;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.*;
import okhttp3.*;
import okio.ByteString;
import org.json.*;

public final class Receiver extends Activity {
    private final Handler ui = new Handler(Looper.getMainLooper());
    private SharedPreferences prefs;
    private Display display;
    private TextView overlay, status;
    private EditText address, pin, code;
    private LinearLayout form;
    private NsdManager discovery;
    private NsdManager.DiscoveryListener scan;
    private volatile WebSocket socket;
    private OkHttpClient client;
    private boolean running, playing, diagnostics;
    private int retry = 1;
    private String hash = "", rendered = "", metrics = "", caption = "";
    private JSONObject state;
    private AudioTrack audio;
    private long lastStamp;
    private volatile long lastPacket;
    private long lastReady;
    private volatile long clockOffset = Long.MIN_VALUE;
    private long lastSync;
    private final Runnable sleep =
        () -> getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

    @Override
    public void onCreate(Bundle b) {
        super.onCreate(b);
        prefs = getSharedPreferences("projector", MODE_PRIVATE);
        FrameLayout root = new FrameLayout(this);
        display = new Display(this);
        root.addView(display);
        root.addView(display.classic);
        overlay = new TextView(this);
        overlay.setTextColor(Color.WHITE);
        overlay.setTextSize(26);
        overlay.setGravity(Gravity.CENTER_HORIZONTAL | Gravity.BOTTOM);
        overlay.setShadowLayer(5, 1, 1, Color.BLACK);
        overlay.setPadding(20, 0, 20, 40);
        root.addView(overlay);
        form = new LinearLayout(this);
        form.setOrientation(LinearLayout.VERTICAL);
        form.setBackgroundColor(0xee101218);
        form.setPadding(30, 8, 30, 8);
        status = new TextView(this);
        status.setText("MusicSync  •  Projector settings on your computer");
        status.setTextColor(Color.WHITE);
        form.addView(status);
        address = field("Computer IP address or hostname", "host");
        pin = field("Certificate prefix", "pin");
        code = field("Pairing code", "");
        code.setInputType(android.text.InputType.TYPE_CLASS_NUMBER);
        Button pair = new Button(this);
        pair.setText("Connect");
        pair.setOnClickListener(v -> {
            String prefix = pin.getText().toString().trim().toLowerCase(java.util.Locale.US);
            String host = address.getText().toString().trim();
            if (!prefix.matches("[a-f0-9]{12}|[a-f0-9]{64}") || !host.matches("[a-zA-Z0-9.:-]+")) {
                status.setText("Check the computer address and certificate prefix");
                return;
            }
            if (!prefix.equals(prefs.getString("pin", "")) || code.length() > 0)
                prefs.edit().remove("token").apply();
            prefs.edit().putString("host", host).putString("pin", prefix).apply();
            disconnect();
            connect();
        });
        form.addView(pair);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(form);
        root.addView(scroll,
            new FrameLayout.LayoutParams(
                Math.min(getResources().getDisplayMetrics().widthPixels, 880), -2, Gravity.CENTER));
        setContentView(root);
        root.setOnClickListener(v -> options());
        discovery = getSystemService(NsdManager.class);
        new Thread(this::textures, "Textures").start();
    }

    private EditText field(String hint, String key) {
        EditText edit = new EditText(this);
        edit.setHint(hint);
        edit.setSingleLine();
        edit.setText(prefs.getString(key, ""));
        form.addView(edit);
        return edit;
    }

    private void textures() {
        File dir = new File(getFilesDir(), "textures");
        dir.mkdirs();
        try {
            for (String name : getAssets().list("")) {
                if (!name.matches("(?i).*\\.(png|jpe?g|bmp|tga|dds)"))
                    continue;
                File file = new File(dir, name);
                if (file.exists())
                    continue;
                try (InputStream in = getAssets().open(name); OutputStream out = new FileOutputStream(file)) {
                    byte[] buf = new byte[16384];
                    for (int n; (n = in.read(buf)) > 0;) out.write(buf, 0, n);
                }
            }
        } catch (IOException ignored) {
        }
    }

    private void options() {
        form.setVisibility(form.getVisibility() == View.VISIBLE ? View.GONE : View.VISIBLE);
        if (form.isShown())
            address.requestFocus();
        else
            hideKeyboard();
    }
    private void hideKeyboard() {
        form.clearFocus();
        getWindow().getInsetsController().hide(WindowInsets.Type.ime() | WindowInsets.Type.systemBars());
    }
    @Override
    public boolean onKeyDown(int k, KeyEvent event) {
        if (k == KeyEvent.KEYCODE_MENU || (!form.isShown() && k == KeyEvent.KEYCODE_DPAD_CENTER)) {
            options();
            return true;
        }
        if (k == KeyEvent.KEYCODE_INFO) {
            diagnostics = !diagnostics;
            label();
            return true;
        }
        return super.onKeyDown(k, event);
    }
    @Override
    protected void onResume() {
        super.onResume();
        running = true;
        display.onResume();
        getWindow().getInsetsController().hide(WindowInsets.Type.systemBars());
        if (prefs.contains("token")) {
            form.setVisibility(View.GONE);
            connect();
        } else
            discover();
    }
    @Override
    protected void onPause() {
        running = false;
        stopScan();
        disconnect();
        display.onPause();
        super.onPause();
    }
    @Override
    public void onTrimMemory(int level) {
        super.onTrimMemory(level);
        if (running && level >= TRIM_MEMORY_RUNNING_LOW)
            display.memoryPressure();
    }
    private void discover() {
        if (scan != null)
            return;
        scan = new NsdManager.DiscoveryListener() {
            public void onDiscoveryStarted(String t) {}
            public void onDiscoveryStopped(String t) {}
            public void onStartDiscoveryFailed(String t, int e) {}
            public void onStopDiscoveryFailed(String t, int e) {}
            public void onServiceLost(NsdServiceInfo s) {}
            public void onServiceFound(NsdServiceInfo s) {
                discovery.resolveService(s, new NsdManager.ResolveListener() {
                    public void onResolveFailed(NsdServiceInfo i, int e) {}
                    public void onServiceResolved(NsdServiceInfo i) {
                        ui.post(() -> {
                            if (address.length() == 0 && i.getHost() != null)
                                address.setText(i.getHost().getHostAddress());
                        });
                    }
                });
            }
        };
        discovery.discoverServices("_msprojector._tcp.", NsdManager.PROTOCOL_DNS_SD, scan);
    }
    private void stopScan() {
        if (scan != null) {
            try {
                discovery.stopServiceDiscovery(scan);
            } catch (IllegalArgumentException ignored) {
            }
            scan = null;
        }
    }

    private final Runnable reconnect = this::connect;
    private void connect() {
        if (!running || socket != null)
            return;
        ui.removeCallbacks(reconnect);
        String expected = prefs.getString("pin", "");
        String auth = prefs.getString("token", code.getText().toString().trim());
        status.setText("Connecting…");
        try {
            Pin trust = new Pin(expected);
            SSLContext tls = SSLContext.getInstance("TLS");
            tls.init(null, new TrustManager[] {trust}, null);
            client = new OkHttpClient.Builder()
                         .sslSocketFactory(tls.getSocketFactory(), trust)
                         .hostnameVerifier((name, session) -> trust.full != null)
                         .proxy(java.net.Proxy.NO_PROXY)
                         .followRedirects(false)
                         .pingInterval(5, TimeUnit.SECONDS)
                         .build();
            HttpUrl endpoint =
                new HttpUrl.Builder().scheme("https").host(prefs.getString("host", "")).port(8687).build();
            socket =
                client.newWebSocket(new Request.Builder().url(endpoint).build(), new WebSocketListener() {
                    @Override
                    public void onOpen(WebSocket ws, Response r) {
                        ws.send(new JSONObjectBuilder()
                                    .add("type", "hello")
                                    .add("v", 1)
                                    .add("auth", auth)
                                    .add("name", Build.MODEL)
                                    .toString());
                    }
                    @Override
                    public void onMessage(WebSocket ws, String text) {
                        if (socket != ws)
                            return;
                        try {
                            JSONObject msg = new JSONObject(text);
                            if ("asset".equals(msg.optString("type")))
                                savePreset(msg);
                            ui.post(() -> {
                                if (socket == ws)
                                    receive(msg, trust.full);
                            });
                        } catch (Exception ex) {
                            ws.cancel();
                        }
                    }
                    @Override
                    public void onMessage(WebSocket ws, ByteString bytes) {
                        if (socket == ws && bytes.size() == 3856)
                            pcm(ws, bytes.toByteArray());
                    }
                    @Override
                    public void onFailure(WebSocket ws, Throwable e, Response response) {
                        lost(ws, e.getMessage());
                    }
                    @Override
                    public void onClosing(WebSocket ws, int c, String reason) {
                        lost(ws, reason);
                    }
                });
        } catch (Exception ex) {
            status.setText(ex.getMessage());
            form.setVisibility(View.VISIBLE);
        }
    }

    private static final class Pin implements X509TrustManager {
        final String expected;
        volatile String full;
        Pin(String prefix) {
            expected = prefix;
        }
        public X509Certificate[] getAcceptedIssuers() {
            return new X509Certificate[0];
        }
        public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException {
            throw new CertificateException();
        }
        public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
            String digest = ByteString.of(chain[0].getEncoded()).sha256().hex();
            if (expected.length() < 12 || !digest.startsWith(expected))
                throw new CertificateException("Certificate mismatch");
            full = digest;
        }
    }
    private void lost(WebSocket ws, String reason) {
        ui.post(() -> {
            if (socket != ws)
                return;
            disconnect();
            status.setText("Disconnected • " + reason);
            if (running && prefs.contains("token")) {
                ui.postDelayed(reconnect, retry * 1000L);
                retry = Math.min(30, retry * 2);
            } else
                form.setVisibility(View.VISIBLE);
        });
    }
    private void disconnect() {
        ui.removeCallbacks(reconnect);
        WebSocket old = socket;
        socket = null;
        clockOffset = Long.MIN_VALUE;
        if (old != null)
            old.cancel();
        if (client != null) {
            client.connectionPool().evictAll();
            client.dispatcher().executorService().shutdown();
            client = null;
        }
        state = null;
        hash = "";
        idle();
    }

    private File preset(String id) {
        return new File(getCacheDir(), id + ".milk");
    }
    private void savePreset(JSONObject msg) throws Exception {
        byte[] bytes = android.util.Base64.decode(msg.getString("data"), android.util.Base64.DEFAULT);
        String id = msg.getString("id");
        if (!id.matches("[a-f0-9]{64}"))
            throw new IOException("Invalid digest");
        Assets.store(preset(id), bytes);
    }

    private void receive(JSONObject msg, String fingerprint) {
        switch (msg.optString("type")) {
            case "denied":
                prefs.edit().remove("token").apply();
                disconnect();
                form.setVisibility(View.VISIBLE);
                status.setText("Pair again on the computer");
                return;
            case "clock": {
                long now = SystemClock.elapsedRealtime(), sent = msg.optLong("sent");
                if (now >= sent && now - sent < 150)
                    clockOffset = (sent + now) / 2 - msg.optLong("mac");
                return;
            }
            case "hello":
                SharedPreferences.Editor edit = prefs.edit().putString("pin", fingerprint);
                if (msg.has("token"))
                    edit.putString("token", msg.optString("token"));
                edit.apply();
                pin.setText(fingerprint);
                code.setText("");
                status.setText("Connected • Menu to hide");
                hideKeyboard();
                form.setVisibility(View.GONE);
                syncClock();
                retry = 1;
                stopScan();
                return;
            case "asset":
                if (state != null && hash.equals(msg.optString("id")))
                    apply();
                return;
            case "state":
                state = msg;
                hash = msg.optString("id", "");
                if (!hash.matches("[a-f0-9]{64}"))
                    hash = "";
                if (!hash.isEmpty() && !preset(hash).exists())
                    socket.send(new JSONObjectBuilder().add("type", "asset").add("id", hash).toString());
                apply();
        }
    }
    private void apply() {
        if (!state.optBoolean("playing")) {
            idle();
            return;
        }
        ui.removeCallbacks(sleep);
        if (state.optBoolean("awake", true))
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else
            getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        File file = preset(hash);
        if (!hash.isEmpty() && !file.isFile() && playing)
            return;
        rendered = hash;
        display.configure(state, !hash.isEmpty() && file.isFile() ? file.getPath() : "");
        caption = state.optString("mode").equals("milkdrop") ? "" : state.optString("caption");
        label();
        boolean audible = state.optBoolean("audio");
        sound(audible, (float) state.optDouble("volume", 1));
        if (!playing) {
            playing = true;
            lastPacket = SystemClock.elapsedRealtime();
            display.resetStats(3);
            Choreographer.getInstance().postFrameCallback(frame);
            ui.postDelayed(stats, 1000);
        }
    }
    private void idle() {
        boolean wasPlaying = playing;
        playing = false;
        Choreographer.getInstance().removeFrameCallback(frame);
        ui.removeCallbacks(stats);
        display.stopRendering();
        display.flush();
        sound(false, 0);
        ui.removeCallbacks(sleep);
        if (state != null && wasPlaying && state.optBoolean("awake", true))
            ui.postDelayed(sleep, state.optInt("idle", 60) * 1000L);
        else
            sleep.run();
        caption = "";
        label();
    }
    private void syncClock() {
        lastSync = SystemClock.elapsedRealtime();
        socket.send(new JSONObjectBuilder().add("type", "clock").add("sent", lastSync).toString());
    }
    private void label() {
        overlay.setText(diagnostics ? metrics + "\n" + caption : caption);
    }
    private final Choreographer.FrameCallback frame = new Choreographer.FrameCallback() {
        public void doFrame(long vsync) {
            if (!playing) return;
            display.tick(vsync);
            Choreographer.getInstance().postFrameCallback(this);
        }
    };
    private final Runnable stats = new Runnable() {
        public void run() {
            if (!playing)
                return;
            if (SystemClock.elapsedRealtime() - lastPacket > 4500) {
                socket.cancel();
                return;
            }
            if (SystemClock.elapsedRealtime() - lastSync > 10000 || clockOffset == Long.MIN_VALUE)
                syncClock();
            display.measure();
            ui.postDelayed(this, 2000);
        }
    };
    void report(int fps, int width, boolean heavy, boolean failed, int memoryMiB, int thermal) {
        metrics = "MilkDropKit GLES  •  " + width + " px • " + fps + " FPS • " + memoryMiB + " MiB" + (failed ? " • Preset failed" : "");
        label();
        if (socket != null)
            socket.send(new JSONObjectBuilder()
                            .add("type", "performance")
                            .add("id", rendered)
                            .add("fps", fps)
                            .add("memoryMiB", memoryMiB)
                            .add("thermal", thermal)
                            .add("width", width)
                            .add("heavy", heavy)
                            .add("failed", failed)
                            .toString());
    }
    private synchronized void sound(boolean enabled, float volume) {
        if (!enabled && audio != null) {
            audio.pause();
            audio.flush();
            audio.release();
            audio = null;
        }
        if (enabled && audio == null) {
            try {
                audio = new AudioTrack.Builder()
                            .setAudioFormat(new AudioFormat.Builder()
                                                .setSampleRate(48000)
                                                .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                                                .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                                                .build())
                            .setBufferSizeInBytes(Math.max(19200, AudioTrack.getMinBufferSize(48000, 12, 2)))
                            .build();
                audio.play();
            } catch (RuntimeException error) {
                audio = null;
            }
        }
        if (audio != null)
            audio.setVolume(volume);
    }
    private synchronized void pcm(WebSocket ws, byte[] packet) {
        if (ws != socket)
            return;
        java.nio.ByteBuffer header = java.nio.ByteBuffer.wrap(packet);
        long stamp = header.getLong(), sent = header.getLong(), offset = clockOffset;
        if (offset != Long.MIN_VALUE && SystemClock.elapsedRealtime() - sent - offset > 200)
            return;
        if (stamp - lastStamp != 960) {
            display.flush();
            if (audio != null) {
                audio.pause();
                audio.flush();
                audio.play();
            }
        }
        lastStamp = stamp;
        lastPacket = SystemClock.elapsedRealtime();
        display.push(packet, 16);
        if (audio != null && audio.write(packet, 16, 3840, AudioTrack.WRITE_NON_BLOCKING) == 3840
            && lastPacket - lastReady >= 500) {
            lastReady = lastPacket;
            ws.send("{\"type\":\"ready\"}");
        }
    }

    private static final class JSONObjectBuilder extends JSONObject {
        JSONObjectBuilder add(String k, Object v) {
            try {
                put(k, v);
            } catch (JSONException e) {
                throw new IllegalArgumentException(e);
            }
            return this;
        }
    }
}
