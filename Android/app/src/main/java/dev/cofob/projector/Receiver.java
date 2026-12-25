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
import android.app.AlertDialog;
import java.net.*;
import java.util.Collections;
import org.json.*;

public final class Receiver extends Activity {
    private final Handler ui = new Handler(Looper.getMainLooper());
    private SharedPreferences prefs;
    private Display display;
    private VideoReceiver video;
    private int videoWidth;
    /** What the computer needs to compute the next frames. id is the preset whose shaders are ready. */
    void sceneReport(String path, int width, int height, int fps, int steps) {
        if (socket == null || !display.scenes.enabled()) return;
        String id = path.isEmpty() ? "" : new File(path).getName().replace(".milk","");
        socket.send(new JSONObjectBuilder().add("type","scene").add("id",id).add("width",width).add("height",height)
            .add("fps",fps).add("steps",steps).add("live",display.scenes.live() ? 1 : 0).add("queued",display.scenes.size()).add("late",display.scenes.late()).toString());
    }
    void videoReport(int width,int fps,int queued,int late) {
        video.heat = display.videoHeat();
        if (socket != null && videoWidth == width)
            socket.send(new JSONObjectBuilder().add("type","avc").add("width",width).add("fps",fps).add("queued",queued).add("late",late).add("heat",display.heat()).toString());
    }
    // The video hides this device's own picture, which is not drawn then.
    private boolean covered;
    // The video is no longer wanted, but stays until the own picture is ready.
    private boolean leaving;
    private final Runnable uncover = this::uncover;
    private void setVideo(int width) {
        if (videoWidth == width) return;
        videoWidth = width;
        if (width != 0) {
            leaving = false;
            ui.removeCallbacks(uncover);
            video.heat = display.videoHeat();
            boolean running = video.visible() && video.streams() == width;
            // The own picture stays on screen and in motion until videoStarted().
            video.configure(width);
            if (running) videoStarted(width);
        } else if (video.visible() && (playing || animatingPause)) {
            leaving = true;
            draw(true);
            display.resetStats(4);
            // A preset that never arrives must not keep the video for ever.
            ui.postDelayed(uncover, 10000);
        } else closeVideo();
    }
    /** The first picture of the stream is in its layer. */
    void videoStarted(int width) {
        if (videoWidth != width) return;
        video.fade(true, () -> {
            if (videoWidth != width) return;
            draw(false);
            shown(width);
        });
    }
    private void uncover() {
        if (!leaving) return;
        ui.removeCallbacks(uncover);
        video.fade(false, () -> { if (leaving) closeVideo(); });
    }
    private void closeVideo() {
        leaving = false;
        ui.removeCallbacks(uncover);
        video.configure(0);
        draw(true);
        shown(0);
    }
    // MediaCodec schedules its own output. No UI vsync callbacks while the video hides the picture.
    private void draw(boolean own) {
        if (covered != own) return;
        covered = !own;
        playout.visualize(own);
        Choreographer.getInstance().removeFrameCallback(frame);
        ui.removeCallbacks(watchRefresh);
        if (own) {
            lastPacket = SystemClock.elapsedRealtime();
            if (playing || animatingPause) Choreographer.getInstance().postFrameCallback(frame);
        } else {
            display.prepare("");
            display.stopRendering();
            watchRefresh.run();
        }
    }
    /** For the video, which has no frame callbacks of its own. */
    final RefreshClock refresh = new RefreshClock();
    private void refreshed(long vsync) {
        android.view.Display panel = display.getDisplay();
        if (panel != null) refresh.sample(vsync, panel.getRefreshRate());
    }
    private final Choreographer.FrameCallback refreshed = this::refreshed;
    private final Runnable watchRefresh = new Runnable() {
        public void run() {
            if (!covered) return;
            Choreographer.getInstance().postFrameCallback(refreshed);
            ui.postDelayed(this, 500);
        }
    };
    private void shown(int width) {
        if (socket != null) socket.send(new JSONObjectBuilder().add("type","picture").add("video",width).toString());
    }
    private TextView overlay, status;
    private Button forget;
    private LinearLayout sources;
    private Station station;
    private LinearLayout form;
    private NsdManager discovery;
    private NsdManager.RegistrationListener registration;
    private ProjectorListener listener;
    private volatile ProjectorListener.Link socket;
    private ProjectorListener.Link pending;
    private AlertDialog confirmation;
    private boolean running, playing, diagnostics;
    private String address = "";
    private long rejectedAt = -10000;
    private String hash = "", rendered = "", metrics = "", caption = "";
    private JSONObject state;
    private AudioTrack audio;
    private volatile Playout playout;
    private boolean scheduled;
    private int probes;
    private volatile long lastPacket;
    private long lastReady;
    private long lastSync;
    private boolean animatingPause;
    private void cancelPause() {
        animatingPause = false;
        ui.removeCallbacks(finishPause);
    }
    private final Runnable finishPause = () -> {
        animatingPause = false;
        Choreographer.getInstance().removeFrameCallback(this.frame);
        display.stopRendering();
        setVideo(0);
        if (leaving) closeVideo();
        getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    };

    @Override
    public void onCreate(Bundle b) {
        super.onCreate(b);
        prefs = getSharedPreferences("projector", MODE_PRIVATE);
        FrameLayout root = new FrameLayout(this);
        display = new Display(this);
        playout = new Playout(ui, display, this::ready);
        root.addView(display);
        root.addView(display.classic);
        video = new VideoReceiver(this);
        root.addView(video);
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
        status.setText("MusicSync  •  Starting projector…");
        status.setTextSize(20);
        status.setTextColor(Color.WHITE);
        status.setPadding(20, 20, 20, 20);
        form.addView(status);
        sources = new LinearLayout(this);
        for (boolean server : new boolean[]{false, true}) {
            Button button = new Button(this);
            button.setText(server ? "MPD" : "Internet radio");
            button.setOnClickListener(v -> Station.setup(this, prefs, server));
            sources.addView(button, new LinearLayout.LayoutParams(0, -2, 1));
        }
        form.addView(sources);
        forget = new Button(this);
        forget.setText("Forget computer");
        forget.setVisibility(View.GONE);
        forget.setOnClickListener(v -> new AlertDialog.Builder(this).setTitle("Forget this computer?")
            .setMessage("Playback will stop. You can then pair another computer.")
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Forget", (dialog, which) -> {
                prefs.edit().remove("desktopId").remove("desktopName").apply();
                disconnect();
                waiting();
            }).show());
        form.addView(forget);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(form);
        root.addView(scroll,
            new FrameLayout.LayoutParams(
                Math.min(getResources().getDisplayMetrics().widthPixels, 880), -2, Gravity.CENTER));
        // Android covers a focused view with a translucent white. These fill the screen, so black would turn gray.
        root.setDefaultFocusHighlightEnabled(false);
        scroll.setDefaultFocusHighlightEnabled(false);
        setContentView(root);
        root.setOnClickListener(v -> options());
        discovery = getSystemService(NsdManager.class);
        new Thread(this::textures, "Textures").start();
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
        if (form.isShown()) form.requestFocus(View.FOCUS_DOWN);
        else hideKeyboard();
    }
    void hideOptions() {
        form.setVisibility(View.GONE);
        hideKeyboard();
    }
    void stationCaption(String text) {
        caption = text;
        label();
    }
    void listen(String url, String host, int port, String password) {
        if (!running) return;
        stopReceiver();
        hideKeyboard();
        form.setVisibility(View.VISIBLE);
        sources.setVisibility(View.GONE);
        forget.setVisibility(View.GONE);
        station = new Station(this, prefs, display, form, status, url, host, port, password);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        playing = true;
        Choreographer.getInstance().postFrameCallback(frame);
        ui.postDelayed(stats, 1000);
    }
    void desktop() {
        if (station == null) return;
        station.close();
        station = null;
        sources.setVisibility(View.VISIBLE);
        idle();
        if (running) {
            waiting();
            startReceiver();
        }
    }
    @Override public void onBackPressed() {
        if (station == null) super.onBackPressed();
        else if (!form.isShown()) options();
        else desktop();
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
        if (station != null && !form.isShown() && station.key(k)) return true;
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
        startReceiver();
    }
    @Override
    protected void onPause() {
        running = false;
        desktop();
        stopReceiver();
        display.onPause();
        super.onPause();
    }
    private void stopReceiver() {
        ui.removeCallbacks(restart);
        if (registration != null) {
            try { discovery.unregisterService(registration); } catch (RuntimeException ignored) {}
            registration = null;
        }
        if (listener != null) listener.close();
        listener = null;
        disconnect();
    }
    @Override
    public void onTrimMemory(int level) {
        super.onTrimMemory(level);
        if (running && level >= TRIM_MEMORY_RUNNING_LOW)
            display.memoryPressure();
    }
    private void waiting() {
        String name = prefs.getString("desktopName", "");
        status.setText("MusicSync   •   " + Build.MODEL + "\n" +
            (name.isEmpty() ? "Open Settings → Projector on your computer.\nChoose this device and compare the code."
                            : "Waiting for " + name) + "\n" + address);
        forget.setVisibility(prefs.contains("desktopId") ? View.VISIBLE : View.GONE);
        form.setVisibility(View.VISIBLE);
    }

    private void advertise() {
        if (registration != null) return;
        NsdServiceInfo service = new NsdServiceInfo();
        service.setServiceType(ProjectorListener.SERVICE);
        service.setServiceName("MusicSync " + Build.MODEL);
        service.setPort(ProjectorListener.PORT);
        service.setAttribute("v","2");
        registration = new NsdManager.RegistrationListener() {
            public void onServiceRegistered(NsdServiceInfo info) {}
            public void onRegistrationFailed(NsdServiceInfo info, int error) {
                ui.post(() -> {
                    if (registration == this) {
                        registration = null;
                        if (running) ui.postDelayed(() -> { if (running && listener != null) advertise(); }, 5000);
                    }
                });
            }
            public void onServiceUnregistered(NsdServiceInfo info) {}
            public void onUnregistrationFailed(NsdServiceInfo info, int error) {}
        };
        try { discovery.registerService(service, NsdManager.PROTOCOL_DNS_SD, registration); }
        catch (RuntimeException ex) { registration = null; }
    }

    private static String addresses() {
        StringBuilder text = new StringBuilder();
        try {
            for (NetworkInterface nic : Collections.list(NetworkInterface.getNetworkInterfaces()))
                for (InetAddress ip : Collections.list(nic.getInetAddresses()))
                    if (ip.isSiteLocalAddress() && ip instanceof Inet4Address) {
                        if (text.length() > 0) text.append("   •   ");
                        text.append(ip.getHostAddress());
                    }
        } catch (Exception ignored) {}
        return text.toString();
    }

    private final Runnable restart = this::startReceiver;
    private void startReceiver() {
        if (!running || station != null || listener != null) return;
        final class Callbacks implements ProjectorListener.Events {
            final ProjectorListener owner = new ProjectorListener(identity(), Display.sceneVersion(), this);
            public void listening() {
                String hosts = addresses();
                ui.post(() -> {
                    if (listener != owner) return;
                    address = hosts;
                    waiting();
                    advertise();
                });
            }
            public void unavailable() {
                ui.post(() -> {
                    if (listener != owner) return;
                    listener = null;
                    status.setText("Unable to start projector. Retrying…");
                    form.setVisibility(View.VISIBLE);
                    ui.postDelayed(restart, 1000);
                });
            }
            public void request(ProjectorListener.Link link, String name, String id, String code) {
                ui.post(() -> {
                    if (listener != owner) { link.decide(false); return; }
                    String saved = prefs.getString("desktopId", "");
                    if (!saved.isEmpty()) {
                        if (saved.equals(id)) accept(link, prefs.getString("desktopName", name), id);
                        else link.decide(false);
                        return;
                    }
                    if (SystemClock.elapsedRealtime() - rejectedAt < 5000) { link.decide(false); return; }
                    pending = link;
                    confirmation = new AlertDialog.Builder(Receiver.this)
                        .setTitle("Pair with " + name + "?")
                        .setMessage("Allow only if your computer shows this code\n\n" +
                            code.substring(0,3) + " " + code.substring(3))
                        .setNegativeButton("Reject", (d, w) -> reject(link))
                        .setPositiveButton("Allow", (d, w) -> accept(link, name, id))
                        .setOnCancelListener(d -> reject(link)).show();
                    confirmation.getButton(AlertDialog.BUTTON_NEGATIVE).requestFocus();
                });
            }
            public void closed(ProjectorListener.Link link) {
                ui.post(() -> {
                    if (pending == link) reject(link);
                    if (socket == link) { disconnect(); waiting(); }
                });
            }
            public void message(ProjectorListener.Link link, JSONObject msg) throws Exception {
                if (socket != link) return;
                long arrival = SystemClock.elapsedRealtime();
                if ("asset".equals(msg.optString("type"))) savePreset(msg);
                if ("ping".equals(msg.optString("type"))) { link.send("{\"type\":\"pong\"}"); return; }
                android.graphics.Bitmap title = "title".equals(msg.optString("type")) ? TitlePictures.decode(msg.optString("data")) : null;
                ui.post(() -> {
                    if (socket != link) return;
                    if (title != null) display.titles.put(msg.optString("id"), title);
                    else receive(msg, arrival);
                });
            }
            public void video(ProjectorListener.Link link, byte[] frame,long sent,long at) {
                long now = SystemClock.elapsedRealtime();
                if (socket == link) video.submit(frame,at == 0 ? now : playout.clock.deadline(sent,at,now,1000));
            }
            public void scene(ProjectorListener.Link link, byte[] frame,long sent,long at) {
                if (socket == link) display.scenes.add(frame,playout.clock.deadline(sent,at,SystemClock.elapsedRealtime(),1000));
            }
            public void audio(ProjectorListener.Link link, byte[] block) {
                long arrival = SystemClock.elapsedRealtime();
                ui.post(() -> {
                    if (socket != link || state == null || !state.optBoolean("playing")) return;
                    if (!playing) apply(); // First packet after a buffering gap.
                    pcm(block, arrival);
                });
            }
        }
        listener = new Callbacks().owner;
        listener.start();
    }

    private void reject(ProjectorListener.Link link) {
        if (pending != link) return;
        pending = null;
        rejectedAt = SystemClock.elapsedRealtime();
        if (confirmation != null) confirmation.dismiss();
        confirmation = null;
        link.decide(false);
    }

    /** Lets a computer notice that another projector answers at the saved address. Not a secret. */
    private String identity() {
        String id = prefs.getString("id", "");
        if (id.isEmpty()) {
            byte[] random = new byte[32];
            new java.security.SecureRandom().nextBytes(random);
            id = okio.ByteString.of(random).hex();
            prefs.edit().putString("id", id).remove("desktopPin").apply();
        }
        return id;
    }

    private void accept(ProjectorListener.Link link, String name, String id) {
        if (!running || link.socket.isClosed() || (pending != link && !prefs.contains("desktopId"))) {
            link.decide(false);
            return;
        }
        pending = null;
        confirmation = null;
        if (socket != null) disconnect(); // Its reader has not reported the break yet.
        prefs.edit().putString("desktopId", id).putString("desktopName", name).apply();
        socket = link;
        scheduled = true;
        lastReady = 0;
        playout = new Playout(ui, display, this::ready);
        status.setText("Connected to " + name + "\n" + address + "\nMenu to hide");
        forget.setVisibility(View.VISIBLE);
        hideKeyboard();
        form.setVisibility(View.GONE);
        link.decide(true);
        probes = 3;
        probe.run();
        usageAt = 0;
        usage.run();
    }

    private void disconnect() {
        if (pending != null) reject(pending);
        ProjectorListener.Link old = socket;
        socket = null;
        scheduled = false;
        ui.removeCallbacks(probe);
        ui.removeCallbacks(usage);
        load = "";
        if (old != null) old.cancel();
        state = null;
        upcoming = "";
        display.prepare("");
        display.scenes.enable(false);
        hash = "";
        idle();
    }

    private String upcoming = "";
    void prepared(String path, boolean ready) {
        if (socket == null || upcoming.isEmpty() || !preset(upcoming).getPath().equals(path)) return;
        socket.send(new JSONObjectBuilder().add("type","prepared").add("id",upcoming)
            .add("ok",ready ? 1 : 0).toString());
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

    private void receive(JSONObject msg, long arrival) {
        switch (msg.optString("type")) {
            case "clock": {
                if (playout.clock.sample(msg.optLong("sent", -1), msg.optLong("mac", -1), arrival))
                    reportTiming();
                return;
            }
            case "prepare": {
                String id = msg.optString("id", "");
                if (!id.matches("[a-f0-9]{64}") || id.equals(hash)) return;
                upcoming = id;
                File file = preset(id);
                display.prepare(file.isFile() ? file.getPath() : "");
                if (!file.isFile()) socket.send(new JSONObjectBuilder().add("type","asset").add("id",id).toString());
                return;
            }
            case "asset":
                if (!upcoming.isEmpty() && upcoming.equals(msg.optString("id")))
                    display.prepare(preset(upcoming).getPath());
                if (state != null && hash.equals(msg.optString("id")))
                    apply();
                return;
            case "state":
                state = msg;
                hash = msg.optString("id", "");
                if (!hash.matches("[a-f0-9]{64}"))
                    hash = "";
                if (hash.equals(upcoming)) {
                    upcoming = "";
                    display.prepare("");
                }
                if (!hash.isEmpty() && !preset(hash).exists())
                    socket.send(new JSONObjectBuilder().add("type", "asset").add("id", hash).toString());
                apply();
        }
    }
    /** The text above the picture. MilkDrop draws its own into it, unless the spectrum replaces the preset. */
    private String plainCaption(boolean replaced) {
        return state != null && (replaced || !state.optString("mode").equals("milkdrop")) ? state.optString("caption") : "";
    }
    void presetFailed() {
        if (station != null || covered) return;
        caption = plainCaption(true);
        label();
    }
    private void apply() {
        if (!state.optBoolean("playing")) {
            idle();
            return;
        }
        int requestedWidth = state.optInt("videoWidth",0);
        if (requestedWidth != 640 && requestedWidth != 854 && requestedWidth != 1280) requestedWidth = 0;
        boolean hasVisual = !covered && (playing || animatingPause);
        setVideo(requestedWidth);
        cancelPause();
        if (state.optBoolean("awake", true))
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else
            getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        File file = preset(hash);
        sound(state.optBoolean("audio"), (float) state.optDouble("volume", 1));
        // A new track can resume before the new preset finishes downloading.
        // Keep the previous renderer and start consuming PCM immediately.
        boolean available = !hash.isEmpty() && file.isFile();
        if (covered) {
            caption = plainCaption(false);
            label();
        } else if (!hasVisual || available || hash.isEmpty()) {
            rendered = hash;
            display.configure(state, available ? file.getPath() : "");
            caption = plainCaption(!available || display.failed());
            label();
            if (leaving && (available || hash.isEmpty())) display.whenDrawn(uncover);
        }
        if (!playing) {
            Choreographer.getInstance().removeFrameCallback(frame);
            playing = true;
            lastPacket = SystemClock.elapsedRealtime();
            display.resetStats(3);
            if (!covered) Choreographer.getInstance().postFrameCallback(frame);
            ui.postDelayed(stats, 1000);
        }
    }
    private void idle() {
        // A paused state can arrive again on a settings or asset update.
        // Leave the original deadline intact. Disconnect clears state first.
        if (!playing && state != null) return;
        playing = false;
        Choreographer.getInstance().removeFrameCallback(frame);
        ui.removeCallbacks(stats);
        playout.reset(null);
        sound(false, 0);
        cancelPause();
        // reset() clears queued samples and the renderer's PCM ring. Keep the
        // existing preset running without an AudioTrack or packet watchdog.
        int seconds = state == null ? 0 : Math.min(600, state.optInt("idle", 60));
        if (seconds > 0) {
            animatingPause = true;
            if (!covered) Choreographer.getInstance().postFrameCallback(frame);
            ui.postDelayed(finishPause, seconds * 1000L);
        } else
            finishPause.run();
        caption = "";
        label();
    }
    private final Runnable probe = new Runnable() {
        public void run() {
            if (socket == null) return;
            syncClock();
            if (--probes > 0) ui.postDelayed(this, 160);
        }
    };
    private long usageAt, usageCpu, usageGpu;
    private String load = "";
    /** The load of this app, in every mode and also while paused. */
    private final Runnable usage = new Runnable() {
        public void run() {
            if (socket == null) return;
            ui.postDelayed(this, 2000);
            long now = SystemClock.elapsedRealtime(), cpu = android.os.Process.getElapsedCpuTime(), gpu = display.gpuNanos();
            long time = now - usageAt;
            if (usageAt != 0 && time > 0) {
                int processor = (int) Math.min(100, Math.round(100.0 * (cpu - usageCpu) / time / Runtime.getRuntime().availableProcessors()));
                JSONObjectBuilder report = new JSONObjectBuilder().add("type","usage").add("cpu",processor).add("thermal",display.thermal());
                load = "\nCPU " + processor + "%";
                if (!covered && gpu >= 0) {
                    int graphics = (int) Math.min(100, Math.round((gpu - usageGpu) / 1e4 / time));
                    report.add("gpu",graphics);
                    load += " • GPU " + graphics + "%";
                }
                socket.send(report.toString());
                if (diagnostics) label();
            }
            usageAt = now;
            usageCpu = cpu;
            usageGpu = gpu;
        }
    };
    private void reportTiming() {
        SyncClock c = playout.clock;
        if (!scheduled || socket == null || !c.valid(SystemClock.elapsedRealtime())) return;
        int render = display.renderDelay(), sound = playout.audioDelay();
        socket.send(new JSONObjectBuilder().add("type", "timing").add("rtt", c.rtt)
                    .add("jitter", c.variation()).add("render", render).add("audio", sound)
                    .add("skew", playout.audioSkew()).add("buffer",c.buffer(SystemClock.elapsedRealtime())).add("refresh", Math.round(refresh.period() / 1000))
                    .add("lead", c.lead(render, sound)).toString());
        if (diagnostics) label();
    }
    private void syncClock() {
        lastSync = SystemClock.elapsedRealtime();
        socket.send(new JSONObjectBuilder().add("type", "clock").add("sent", lastSync).toString());
    }
    private void label() {
        SyncClock c = playout.clock;
        String sync = scheduled && c.valid(SystemClock.elapsedRealtime()) ?
            "\nRTT " + c.rtt + " ms • jitter " + c.variation() + " ms • lead " +
            c.lead(display.renderDelay(), playout.audioDelay()) + " ms" : "";
        if (!sync.isEmpty() && playout.audioSkew() != null)
            sync += " • est. skew " + playout.audioSkew() + " ms";
        CharSequence shown = caption;
        android.graphics.Bitmap picture = caption.isEmpty() || state == null || station != null ? null
            : display.titles.strip(state.optString("title"), overlay.getWidth());
        if (picture != null) {
            android.text.SpannableString image = new android.text.SpannableString("\uFFFC");
            android.graphics.drawable.BitmapDrawable drawable = new android.graphics.drawable.BitmapDrawable(getResources(), picture);
            drawable.setBounds(0, 0, picture.getWidth(), picture.getHeight());
            image.setSpan(new android.text.style.ImageSpan(drawable), 0, 1, 0);
            shown = image;
        }
        overlay.setText(diagnostics ? android.text.TextUtils.concat(metrics + load + sync + "\n", shown) : shown);
    }
    private final Choreographer.FrameCallback frame = new Choreographer.FrameCallback() {
        public void doFrame(long vsync) {
            if (covered || (!playing && !animatingPause)) return;
            refreshed(vsync);
            if (playing && station == null) playout.frame(SystemClock.elapsedRealtime());
            display.tick(vsync);
            Choreographer.getInstance().postFrameCallback(this);
        }
    };
    private final Runnable stats = new Runnable() {
        public void run() {
            if (!playing)
                return;
            if (station != null) {
                display.measure();
                ui.postDelayed(this, 2000);
                return;
            }
            if (display.scenes.live()) lastPacket = SystemClock.elapsedRealtime();
            if (videoWidth == 0 && SystemClock.elapsedRealtime() - lastPacket > 4500) {
                // Track decoding can pause PCM while pings still arrive.
                // The socket read timeout handles a lost connection separately.
                idle();
                return;
            }
            if (SystemClock.elapsedRealtime() - lastSync >= 4000 || !playout.clock.valid(SystemClock.elapsedRealtime()))
                syncClock();
            reportTiming();
            if (!covered) display.measure();
            display.reportScene();
            ui.postDelayed(this, 2000);
        }
    };
    void report(int fps, int width, boolean heavy, boolean failed, int memoryMiB, int thermal) {
        metrics = "MilkDropKit GLES" + (display.scenes.live() ? " from the computer" : "") + "  •  " + width + " px • " + fps + " FPS • " + memoryMiB + " MiB" + (failed ? " • Preset failed" : "");
        label();
        if (socket != null) {
            long[] work = display.work();
            socket.send(new JSONObjectBuilder()
                            .add("type", "performance")
                            .add("gpuUs", (int) Math.min(5000000, work[0]))
                            .add("cpuUs", (int) Math.min(5000000, work[1]))
                            .add("headroom", display.headroom())
                            .add("steps", display.steps())
                            .add("screen", display.getWidth())
                            .add("id", rendered)
                            .add("fps", fps)
                            .add("target", display.goal())
                            .add("heat", display.heat())
                            .add("memoryMiB", memoryMiB)
                            .add("thermal", thermal)
                            .add("width", width)
                            .add("heavy", heavy)
                            .add("failed", failed)
                            .toString());
        }
    }
    private synchronized void sound(boolean enabled, float volume) {
        if (!enabled && audio != null) {
            playout.reset(null);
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
                            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                            .setBufferSizeInBytes(Math.max(19200, AudioTrack.getMinBufferSize(48000, 12, 2)))
                            .build();
                playout.reset(audio);
                reportTiming();
            } catch (RuntimeException error) {
                playout.reset(null);
                if (audio != null) audio.release();
                audio = null;
            }
        }
        if (audio != null)
            audio.setVolume(volume);
    }
    private void ready() {
        long now = SystemClock.elapsedRealtime();
        if (socket != null && now - lastReady >= 500) {
            lastReady = now;
            socket.send("{\"type\":\"ready\"}");
        }
    }

    private void pcm(byte[] packet, long arrival) {
        if (packet.length != (scheduled ? 3864 : 3856)) return;
        java.nio.ByteBuffer header = java.nio.ByteBuffer.wrap(packet);
        long stamp = header.getLong(), sent = header.getLong();
        SyncClock c = playout.clock;
        long now = SystemClock.elapsedRealtime();
        long at = scheduled ? c.deadline(sent, header.getLong(), arrival, 850) : arrival;
        if (now - arrival > 250 || (scheduled ? now - at > 120 : c.age(sent, now) > 200)) return;
        lastPacket = now;
        playout.packet(packet, header.position(), stamp, at);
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
