package dev.cofob.projector;

import android.content.Context;
import android.graphics.*;
import android.opengl.GLES30;
import android.opengl.EGL14;
import android.opengl.EGLExt;
import android.opengl.GLSurfaceView;
import android.os.PowerManager;
import android.os.SystemClock;
import android.view.View;
import java.io.File;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import javax.microedition.khronos.egl.EGLConfig;
import javax.microedition.khronos.opengles.GL10;
import org.json.JSONObject;

/** One render thread. Only the newest 2048 stereo frames survive a slow draw. */
final class Display extends GLSurfaceView implements GLSurfaceView.Renderer {
    static {
        System.loadLibrary("receiver");
    }
    private static native void originalShaders(android.content.res.AssetManager assets);
    private static native long create(String textures, String programs, int profile, int compat);
    private static native void destroy(long engine);
    private static native void resize(long engine, int w, int h);
    private static native int load(long engine, String path, double blend, boolean custom, boolean preload, boolean remote);
    private static native boolean draw(long engine, short[] samples, boolean limit, int mode, boolean peaks,
                                       boolean segments, float falloff, float scale, int palette, boolean fast,
                                       int effect, int steps);
    static native int sceneVersion();
    /** GPU time of finished frames since the last call, or -1 when this GPU has no timer. */
    private static native long gpuTime(long engine);
    private static native boolean replay(long engine, byte[] frame, int caption, boolean limit, boolean fast);
    private static native void title(long engine, int width, int height, byte[] rgba, double duration);
    static native void spectrum(short[] samples, float[] levels);

    final SceneQueue scenes = new SceneQueue();
    private volatile SceneQueue.Frame scene;
    // Wanted frames of the computer that arrived, for the two load windows. UI thread only.
    private int arrived, windowArrived, sampleArrived;
    private boolean wasLive;
    private String sceneFor = "";
    private final DisplayProfile pacing = new DisplayProfile(android.os.Build.DEVICE, android.os.Build.MODEL);
    private final short[] ring = new short[4096], pcm = new short[4096];
    private final Receiver host;
    private long engine;
    private volatile int width, height;
    private int bufferWidth, bufferHeight;
    private volatile int quality = 2;
    private int profile = -1;
    private volatile String current = "";
    private int displayedStyle;
    private volatile String preview = "";
    void prepare(String path) { preview = path; }
    /** Text that the computer has drawn with its own font. UI thread only. */
    final TitlePictures titles = new TitlePictures();
    private volatile String wanted = "", failed = "";
    private volatile double blend;
    private volatile boolean active, limit;
    /** How close to come to MilkDrop's picture (DisplayProfile.renderer), and what the engine does now (GL thread only). */
    private volatile int renderer;
    private int engineRenderer;
    /** The engine whose pictures presets give: 0 MilkDrop, 1 projectM, 2 butterchurn. */
    private volatile int compat;
    private int engineCompat;
    private volatile int style, palette;
    /** Steps of a MilkDrop effect per second, whatever the frame rate is. */
    private volatile int effect = 60;
    /** Presets too heavy for several steps in a frame. They get one, so their effects are weaker. UI thread only. */
    private final java.util.Set<String> single = new java.util.HashSet<>();
    private volatile int steps = 4;
    /** One caption. The GL thread always sees all its parts together. */
    private static final class Title {
        final String text;
        final int line;
        final boolean wrap;
        final double seconds;
        final Bitmap picture;
        Title(String text, int line, boolean wrap, double seconds, Bitmap picture) {
            this.text = text;
            this.line = line;
            this.wrap = wrap;
            this.seconds = seconds;
            this.picture = picture;
        }
        boolean same(Title o) {
            return text.equals(o.text) && line == o.line && wrap == o.wrap && picture == o.picture;
        }
    }
    private static final Title NONE = new Title("", -1, false, 4, null);
    private volatile Title caption = NONE;
    private Title previousTitle = NONE;
    boolean failed() { return !failed.isEmpty(); }
    private volatile float scale = 1;
    private final java.util.concurrent.atomic.AtomicInteger frames = new java.util.concurrent.atomic.AtomicInteger();
    private final java.util.concurrent.atomic.AtomicInteger completed = new java.util.concurrent.atomic.AtomicInteger();
    private long sampleStart, slowSince, goodSince;
    private boolean hot;
    private final PowerManager power;
    private int thermalStatus;
    private float headroom = Float.NaN;
    private long nextHeadroom;
    private boolean listening;
    private final PowerManager.OnThermalStatusChangedListener thermalListener = status -> {
        thermalStatus = status;
        hot = DisplayProfile.hot(status, headroom, hot);
        applyHeat(SystemClock.elapsedRealtime());
    };
    private long warmupUntil;
    private long lastMemoryCheck;
    private int memoryMiB;
    private volatile boolean automatic = true;
    /** From the computer: the lowest quality for a cool projector, and whether it can take over presets that are too slow. */
    private int floor;
    private boolean moves;
    private int lowest() { return hot || pacing.heat > 0 ? 0 : floor; }
    int heat() { return Math.max(pacing.heat, hot ? 2 : 0); }
    // Runs on the UI thread when the wanted picture has been drawn often enough to build up.
    private volatile Runnable picture;
    private int pictureFrames;
    void whenDrawn(Runnable ready) {
        pictureFrames = 0;
        picture = ready;
    }
    private void pictureReady() {
        Runnable ready = picture;
        picture = null;
        if (ready != null) post(ready);
    }
    private long windowStart, retryHigher;
    private int windowFrames;
    private long settleUntil;
    private int learnedCeiling = 4;
    private long nextTemperature;
    private boolean temperatureUnavailable;
    private boolean sensorLogged;
    private int sensorTier;
    private long coolAfter;

    private void applyHeat(long now) {
        if (!pacing.panel30) return;
        int tier = Math.max(sensorTier,DisplayProfile.systemTier(thermalStatus));
        // Avoid repeated surface reallocations when the fan cycles.
        if (tier >= pacing.heat) coolAfter = now + 15000;
        if (tier == pacing.heat || (tier < pacing.heat && now < coolAfter)) return;
        pacing.heat = tier;
        android.util.Log.i("MusicSync.Heat","Thermal status " + thermalStatus + ", tier " + tier);
        if (automatic) {
            if (tier > 0 && quality > 0) reduce(now);
            else sizeBuffer(getWidth(), getHeight());
        }
    }

    // Some rk3326 builds export the SoC sensor without an Android thermal HAL.
    // Probe once for access. Never require root or permissions on other devices.
    private void updateTemperature(long now) {
        if (!pacing.panel30 || now < nextTemperature) return;
        nextTemperature = now + 2000;
        if (temperatureUnavailable) {
            applyHeat(now);
            return;
        }
        try (java.io.BufferedReader reader = new java.io.BufferedReader(
                new java.io.FileReader("/sys/class/thermal/thermal_zone0/temp"),32)) {
            int value = Integer.parseInt(reader.readLine());
            sensorTier = DisplayProfile.thermalTier(sensorTier,value);
            if (!sensorLogged) {
                android.util.Log.i("MusicSync.Heat","SoC sensor available");
                sensorLogged = true;
            }
        } catch (java.io.IOException | SecurityException unavailable) {
            temperatureUnavailable = true;
            android.util.Log.i("MusicSync.Heat","Using frame budget and Android thermal events");
        } catch (NumberFormatException ignored) { /* Retry a transient sensor error. */ }
        applyHeat(now);
    }
    private volatile long gpuTotal;
    /** GPU time of all frames until now, or -1 when it is not known. */
    long gpuNanos() { return gpuTotal; }
    // Time of the drawing thread. Both sums and the count start again with each report.
    private volatile long cpuTotal;
    private long workGpu, workCpu;
    private int workFrames, start = -1;
    /** Microseconds for each frame since the last call: graphics or 0 if unknown, and the drawing thread. */
    long[] work() {
        long gpu = Math.max(0, gpuTotal), cpu = cpuTotal;
        int count = completed.get(), drawn = Math.max(1, count - workFrames);
        long[] result = {Math.max(0, gpu - workGpu) / drawn / 1000, Math.max(0, cpu - workCpu) / drawn / 1000};
        workGpu = gpu;
        workCpu = cpu;
        workFrames = count;
        return result;
    }
    int steps() { return steps; }
    /** 100 at severe throttling, or -1. The only temperature that an app can read on some projectors. */
    int headroom() { return Float.isFinite(headroom) ? Math.round(headroom * 100) : -1; }
    int thermal() { return thermalStatus; }
    int videoHeat() {
        updateTemperature(SystemClock.elapsedRealtime());
        return heat();
    }

    private void reduce(long now) { reduce(quality - 1, now); }
    private void reduce(int to, long now) {
        learnedCeiling = to;
        retryHigher = now + 90000;
        setQuality(to);
    }
    final Classic classic;

    Display(Receiver context) {
        super(context);
        host = context;
        power = context.getSystemService(PowerManager.class);
        classic = new Classic(context);
        setEGLContextClientVersion(3);
        setEGLConfigChooser(8, 8, 8, 0, 0, 0);
        setRenderer(this);
        setRenderMode(RENDERMODE_WHEN_DIRTY);
        setQuality(pacing.panel30 ? 0 : 1);
    }

    private void setQuality(int value) {
        quality = value;
        windowStart = 0;
        settleUntil = SystemClock.elapsedRealtime() + 200;
        goodSince = 0;
        sizeBuffer(getWidth(), getHeight());
        resetStats(1);
    }

    @Override
    protected void onSizeChanged(int w, int h, int oldW, int oldH) {
        super.onSizeChanged(w, h, oldW, oldH);
        sizeBuffer(w, h);
    }

    private void sizeBuffer(int w, int h) {
        if (w <= 0 || h <= 0) return;
        int[] dimensions = DisplayProfile.dimensions(w, h, quality);
        if (automatic && pacing.heat > 0 && Math.max(w,h) > 320) {
            double ratio = 320.0/Math.max(w,h);
            dimensions = new int[] {Math.max(1,(int)Math.round(w*ratio)),Math.max(1,(int)Math.round(h*ratio))};
        }
        scale = (float) dimensions[0] / w;
        if (bufferWidth == dimensions[0] && bufferHeight == dimensions[1]) return;
        bufferWidth = dimensions[0];
        bufferHeight = dimensions[1];
        getHolder().setFixedSize(bufferWidth, bufferHeight);
    }

    void resetStats(double seconds) {
        sampleStart = 0;
        warmupUntil = SystemClock.elapsedRealtime() + (long) (seconds * 1000);
        frames.set(0);
        slowSince = 0;
    }

    void configure(JSONObject s, String path) {
        int p = s.optInt("profile", -1);
        int least = p < 0 ? Math.max(0, Math.min(3, s.optInt("floor"))) : 0;
        moves = s.optBoolean("moves");
        if (p != profile || least != floor) {
            boolean fresh = p != profile || quality < least;
            profile = p;
            floor = least;
            automatic = p < 0;
            // The size that was found for the old floor is still good above the new one.
            if (fresh) setQuality(automatic ? pacing.first(least) : Math.min(p, DisplayProfile.NATIVE));
        }
        String mode = s.optString("mode", "spectrum");
        boolean milk = mode.equals("milkdrop") && !path.isEmpty();
        limit = s.optBoolean("limit");
        blend = s.optDouble("blend", 0);
        int begin = automatic ? Math.min(s.optInt("start", -1), DisplayProfile.NATIVE) : -1;
        boolean another = !path.equals(wanted);
        if (!path.equals(wanted)) {
            failed = "";
            wanted = path;
            // The last preset was too slow for the size that the computer asks for. This one may not be.
            if (automatic && begin < 0 && quality < lowest()) setQuality(pacing.first(floor));
            resetStats(blend + 0.5);
        }
        // The computer has predicted the size for this preset.
        if (begin >= 0 && (another || begin != start) && quality != begin) {
            learnedCeiling = Math.max(learnedCeiling, begin);
            setQuality(begin);
        }
        start = begin;
        classic.configure(s, mode.equals("scope"));
        scenes.enable(milk && s.optInt("scene") == 1);
        effect = Math.max(30, Math.min(120, s.optInt("effect", 60)));
        steps = single.contains(wanted) ? 1 : 4;
        if (!wanted.equals(sceneFor)) scenes.retry();
        sceneFor = wanted;
        style = milk ? 2 : mode.equals("scope") ? 1 : 0;
        palette = s.optInt("palette", 0);
        compat = s.optInt("compat", 0);
        renderer = DisplayProfile.renderer(s, compat);
        caption = !milk ? NONE : new Title(s.optString("caption", ""), s.optInt("line", -1), s.optBoolean("wrap", false),
            Math.max(2, Math.min(10, s.optDouble("captionSeconds", 4))), titles.get(s.optString("title", "")));
        reportScene();
        if (!active) {
            // Exclude only the initial EGL creation and shader compile, never a live transition.
            settleUntil = SystemClock.elapsedRealtime() + 750;
            windowStart = 0;
        }
        active = s.optBoolean("playing");
        classic.setVisibility(failed.isEmpty() ? INVISIBLE : VISIBLE);
        if (!active)
            requestRender();
    }

    void stopRendering() {
        goodSince = 0;
        active = false;
        classic.setVisibility(INVISIBLE);
        requestRender();
    }

    synchronized void push(byte[] data, int offset) {
        int n = (data.length - offset) / 2;
        System.arraycopy(ring, n, ring, 0, ring.length - n);
        ByteBuffer.wrap(data, offset, n * 2)
            .order(ByteOrder.LITTLE_ENDIAN)
            .asShortBuffer()
            .get(ring, ring.length - n, n);
    }
    private volatile StreamPcm stream;
    void stream(StreamPcm value) { stream = value; }
    synchronized void copy(short[] dst) {
        StreamPcm source = stream;
        if (source != null) source.read(dst, renderDelay());
        else System.arraycopy(ring, 0, dst, 0, ring.length);
    }
    synchronized void flush() {
        java.util.Arrays.fill(ring, (short) 0);
    }

    void memoryPressure() {
        if (quality > 0)
            setQuality(quality - 1);
    }

    private volatile double drawMs;
    private volatile long requested;
    private volatile boolean presentation;
    // Ask for the fourth compositor tick. Give SurfaceFlinger some latch slack.
    private static final long PRESENT_NS = 62_000_000L;
    int renderDelay() {
        if (presentation) return 66;
        float hz = getDisplay() == null ? 60 : getDisplay().getRefreshRate();
        return (int) Math.round(1000 / Math.max(24, hz) + Math.min(60, drawMs));
    }

    int goal() {
        float hz = getDisplay() == null ? 60 : getDisplay().getRefreshRate();
        return pacing.rate(hz, hot);
    }
    void reportScene() {
        if (width > 0 && height > 0) host.sceneReport(current, width, height, goal(), steps);
    }

    void tick(long vsync) {
        updateTemperature(SystemClock.elapsedRealtime());
        // Short window includes blends and swap stalls ignored by the slower telemetry.
        if (automatic && active && quality > lowest() && failed.isEmpty()) {
            long now = SystemClock.elapsedRealtime();
            int count = completed.get();
            if (now < settleUntil || windowStart == 0 || now - windowStart > 1000) {
                windowStart = now;
                windowFrames = count;
                windowArrived = arrived;
            } else if (now - windowStart >= (pacing.panel30 ? 500 : 350)) {
                float hz = getDisplay() == null ? 60 : getDisplay().getRefreshRate();
                int drawn = count - windowFrames;
                if (scenes.live()) drawn = SceneQueue.load(drawn, arrived-windowArrived, Math.round(pacing.goal(hz)*(now-windowStart)/1000));
                if (DisplayProfile.missesBudget(drawn, now-windowStart, pacing.goal(hz)))
                    reduce(now);
                windowStart = now;
                windowFrames = count;
                windowArrived = arrived;
            }
        }
        rescue();
        if (!pacing.due(vsync, quality, hot)) return;
        if (active && failed.isEmpty()) {
            if (scenes.enabled()) {
                long now = SystemClock.elapsedRealtime();
                SceneQueue.Frame next = scenes.take(now + renderDelay(), now);
                if (scenes.live() != wasLive) {
                    // The wait for the missing frames is not the preset's fault.
                    wasLive = !wasLive;
                    windowStart = sampleStart = slowSince = rescueStart = 0;
                    // The computer sends no sound for the picture while its frames arrive.
                    reportScene();
                }
                if (next == null && scenes.live()) return;
                if (next != null) arrived++;
                scene = next;
            } else scene = null;
            requested = vsync;
            requestRender();
        }
        else
            classic.invalidate();
    }

    private long rescueStart;
    private int rescueFrames, rescueArrived;
    /** Far below the target: say so after one second, and draw smaller until the computer has taken over. */
    private void rescue() {
        long now = SystemClock.elapsedRealtime();
        int count = completed.get();
        if (!moves || !active || !failed.isEmpty() || style != 2 || !current.equals(wanted) || heat() > 0) {
            rescueStart = 0;
            return;
        }
        if (rescueStart == 0) {
            rescueStart = now;
            rescueFrames = count;
            rescueArrived = arrived;
            return;
        }
        if (now - rescueStart < 1200) return;
        int fps = (int) ((count - rescueFrames) * 1000L / (now - rescueStart));
        // Frames missing on the network say nothing about this device.
        if (scenes.live()) fps = SceneQueue.load(count - rescueFrames, arrived - rescueArrived, goal());
        rescueStart = 0;
        if (fps * 3 >= goal()) return;
        host.report(fps, width, true, false, memoryMiB, thermalStatus);
        if (automatic && quality > 0) reduce(0, now);
    }

    void measure() {
        if (!active || !failed.isEmpty() || (style == 2 && !current.equals(wanted)))
            return;
        long now = SystemClock.elapsedRealtime(), dt = now - sampleStart;
        if (sampleStart == 0) {
            sampleStart = now;
            frames.set(0);
            sampleArrived = arrived;
            return;
        }
        if (dt < 950)
            return;
        int fps = Math.round(frames.getAndSet(0) * 1000f / dt), shown = fps;
        // Frames missing on the network say nothing about this device.
        if (scenes.live()) fps = SceneQueue.load(Math.round(fps * dt / 1000f), arrived - sampleArrived, goal());
        sampleArrived = arrived;
        sampleStart = now;
        // Some projector firmware has no thermal HAL. Keep FPS control independent.
        if (now >= nextHeadroom) {
            nextHeadroom = now + 10000;
            try { headroom = power.getThermalHeadroom(10); }
            catch (RuntimeException unavailable) { headroom = Float.NaN; }
            hot = DisplayProfile.hot(thermalStatus, headroom, hot);
        }
        boolean limited = hot || pacing.heat >= 2;
        boolean slow = fps < (automatic && !limited ? (pacing.panel30 ? 28 : 30) : 20);
        if (!slow)
            slowSince = 0;
        else if (slowSince == 0)
            slowSince = now - dt;
        float refresh = getDisplay() == null ? 60 : getDisplay().getRefreshRate();
        float goal = pacing.goal(refresh);
        if (fps < (pacing.panel30 ? .97f : .90f) * goal || limited)
            goodSince = 0;
        else if (goodSince == 0)
            goodSince = now;
        boolean heavy = slow && !limited && now >= warmupUntil && (!automatic || quality <= lowest())
            && now - slowSince >= (automatic ? 2000 : 5000);
        if (heavy && !moves && style == 2 && steps > 1 && effect > goal()) {
            single.add(wanted);
            steps = 1;
            slowSince = 0;
            heavy = false;
            reportScene();
        }
        if (now - lastMemoryCheck > 15000) {
            lastMemoryCheck = now;
            memoryMiB = (int) (android.os.Debug.getPss() / 1024);
        }
        host.report(shown, width, heavy, false, memoryMiB, thermalStatus);
        if (automatic && (DisplayProfile.overloaded(quality, goal, fps) || hot) && quality > lowest())
            reduce(now);
        else if (automatic && !hot && pacing.heat == 0 && !temperatureUnavailable && goodSince > 0 && now - goodSince > 20000 && quality < (start >= 0 ? start : pacing.ceiling(floor))
            && (quality < learnedCeiling || now >= retryHigher)
            && (width < getWidth() || height < getHeight()))
            setQuality(quality + 1);
    }

    @Override
    public void onSurfaceCreated(GL10 gl, EGLConfig config) {
        release();
        String extensions = EGL14.eglQueryString(EGL14.eglGetCurrentDisplay(), EGL14.EGL_EXTENSIONS);
        presentation = pacing.panel30 && extensions != null && extensions.contains("EGL_ANDROID_presentation_time");
        GLES30.glClearColor(0, 0, 0, 1);
    }
    @Override
    public void onSurfaceChanged(GL10 gl, int w, int h) {
        width = w;
        height = h;
        GLES30.glViewport(0, 0, w, h);
        if (engine != 0) resize(engine, w, h);
        post(this::reportScene);
    }
    private void release() {
        if (engine != 0)
            destroy(engine);
        engine = 0;
        current = "";
        displayedStyle = 0;
        previousTitle = NONE;
    }

    // Only the text mask is rasterized on Android. Motion and feedback use
    // MilkDropKit's title mesh and the same timing as the Metal renderer.
    private void updateTitle() {
        Title next = caption;
        if (next.same(previousTitle)) return;
        previousTitle = next;
        if (next.text.isEmpty()) {
            title(engine, 0, 0, null, 0);
            return;
        }
        double ratio = Math.min(1, 1536.0 / Math.max(width, height));
        int w = Math.max(16, (int) (width * ratio)), h = Math.max(16, (int) (height * ratio));
        Bitmap bitmap = next.picture != null ? TitleImage.fit(w, h, next.picture) : TitleImage.draw(w, h, next.text, next.wrap);
        ByteBuffer pixels = ByteBuffer.allocate(bitmap.getByteCount());
        bitmap.copyPixelsToBuffer(pixels);
        bitmap.recycle();
        // The computer sends its own title animation. It only needs this picture.
        title(engine, w, h, pixels.array(), scenes.live() ? 0 : next.seconds);
    }
    @Override
    public void onDrawFrame(GL10 gl) {
        long began = android.os.Debug.threadCpuTimeNanos();
        drawFrame();
        cpuTotal += android.os.Debug.threadCpuTimeNanos() - began;
    }
    private void drawFrame() {
        if (!active) {
            release();
            GLES30.glClear(GLES30.GL_COLOR_BUFFER_BIT);
            return;
        }
        String next = wanted;
        if (width <= 0 || height <= 0) return;
        if (engine != 0 && (renderer != engineRenderer || compat != engineCompat)) release();
        if (engine == 0) {
            engineRenderer = renderer;
            engineCompat = compat;
            originalShaders(host.getAssets());
            engine = create(new File(host.getFilesDir(), "textures").getPath(), new File(host.getCacheDir(), "programs").getPath(), engineRenderer, engineCompat);
            if (engine != 0) resize(engine, width, height);
        }
        long request = requested;
        SceneQueue.Frame computed = scene;
        scene = null;
        copy(pcm);
        int mode = style;
        // Continue animating the previous mode while the shared EGL worker
        // links shaders and decodes custom textures for the requested preset.
        int prepared = 1;
        if (engine != 0 && mode == 2 && !current.equals(next)) {
            double duration = current.isEmpty() ? 0 : blend;
            if (automatic && quality <= 1) duration = Math.min(duration, quality == 0 ? .25 : .65);
            prepared = load(engine, next, duration, new File(next + ".textures").isDirectory(), false, scenes.live());
            if (prepared == 0) mode = displayedStyle;
        }
        String upcoming = preview;
        if (engine != 0 && mode == 2 && prepared > 0 && !upcoming.isEmpty() && !upcoming.equals(next)) {
            int result = load(engine, upcoming, 0, new File(upcoming + ".textures").isDirectory(), true, false);
            if (result != 0 && preview.equals(upcoming)) {
                preview = "";
                post(() -> host.prepared(upcoming, result > 0));
            }
        }
        if (engine != 0 && prepared > 0) updateTitle();
        // A frame for presets that are not here any more is rare. Compute that one.
        boolean drawn = engine != 0 && prepared >= 0 && computed != null && mode == 2
            && replay(engine, computed.bytes, previousTitle.text.isEmpty() ? 0 : SceneQueue.name(previousTitle.text), limit, automatic && quality <= 2);
        if (computed != null) scenes.drawn(drawn);
        if (!drawn && (engine == 0 || prepared < 0
            || !draw(engine, pcm, limit, mode, classic.caps, classic.segmented, classic.fall, scale, palette, engineRenderer == 0 && automatic && quality <= 2, effect, steps))) {
            release();
            failed = next;
            pictureReady();
            post(() -> {
                if (next.equals(wanted)) {
                    classic.setVisibility(VISIBLE);
                    host.presetFailed();
                    host.report(0, width, false, true, memoryMiB, 0);
                }
            });
            return;
        }
        if (prepared > 0) {
            displayedStyle = mode;
            String ready = mode == 2 ? next : "";
            if (!current.equals(ready)) {
                current = ready;
                post(this::reportScene);
            }
            if (picture != null && ++pictureFrames >= 20) pictureReady();
        }
        if (request != 0) {
            if (presentation && !EGLExt.eglPresentationTimeANDROID(EGL14.eglGetCurrentDisplay(),
                    EGL14.eglGetCurrentSurface(EGL14.EGL_DRAW), request + PRESENT_NS))
                presentation = false;
            double elapsed = (System.nanoTime() - request) / 1e6;
            if (elapsed > 0 && elapsed < 100) drawMs += (elapsed - drawMs) / 8;
        }
        long gpu = gpuTime(engine);
        gpuTotal = gpu < 0 ? -1 : Math.max(0, gpuTotal) + gpu;
        frames.incrementAndGet();
        completed.incrementAndGet();
    }
    @Override
    public void onResume() {
        super.onResume();
        if (!listening) {
            try {
                power.addThermalStatusListener(thermalListener);
                listening = true;
            } catch (RuntimeException unavailable) {
                android.util.Log.w("MusicSync.Display", "Thermal status unavailable", unavailable);
            }
        }
    }

    @Override
    public void onPause() {
        if (listening) {
            try { power.removeThermalStatusListener(thermalListener); }
            catch (RuntimeException unavailable) {
                android.util.Log.w("MusicSync.Display", "Thermal listener unavailable", unavailable);
            }
            listening = false;
        }
        queueEvent(this::release);
        super.onPause();
    }

    final class Classic extends View {
        final short[] data = new short[4096];
        final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        final Path line = new Path();
        final float[] levels = new float[64], bars = new float[64], peaks = new float[64],
                      hold = new float[64];
        volatile boolean scope, caps, segmented, limit;
        volatile float fall;
        long last;
        Classic(Context c) {
            super(c);
            setBackgroundColor(Color.BLACK);
        }
        void configure(JSONObject s, boolean scope) {
            this.scope = scope;
            caps = s.optBoolean("peaks", true);
            segmented = s.optBoolean("segmented", true);
            fall = (float) s.optDouble("falloff", 1.6);
            limit = s.optBoolean("limit");
        }
        @Override
        protected void onDraw(Canvas c) {
            copy(data);
            int w = getWidth(), h = getHeight();
            if (scope) {
                paint.setStyle(Paint.Style.STROKE);
                paint.setStrokeWidth(3);
                for (int channel = 0; channel < 2; channel++) {
                    paint.setColor(channel == 0 ? 0xff4dff88 : 0xff4dcaff);
                    line.rewind();
                    for (int i = 0; i < 1024; i++) {
                        float y = h * (.3f + .4f * channel - data[2048 + 2 * i + channel] / 131072f);
                        if (i == 0)
                            line.moveTo(0, y);
                        else
                            line.lineTo(w * i / 1023f, y);
                    }
                    c.drawPath(line, paint);
                }
                return;
            }
            spectrum(data, levels);
            long now = SystemClock.elapsedRealtime();
            float dt = Math.min(.25f, (now - last) / 1000f);
            last = now;
            paint.setStyle(Paint.Style.FILL);
            float step = w / 66f;
            for (int i = 0; i < 64; i++) {
                float b = bars[i] =
                    Math.min(Math.max(levels[i], bars[i] - dt * fall), limit ? bars[i] + 4 * dt : 1);
                if (b >= peaks[i]) {
                    peaks[i] = b;
                    hold[i] = 0;
                } else if ((hold[i] += dt) > .4)
                    peaks[i] = Math.max(b, peaks[i] - .6f * dt);
                float x = (i + 1) * step;
                for (int j = 0; j < 32 * b; j++) {
                    paint.setColor(Color.rgb(Math.min(255, j * 14), Math.min(255, (32 - j) * 20), 32));
                    c.drawRect(x, h * (33 - j) / 34f, x + .8f * step,
                        h * (34 - j) / 34f - (segmented ? 2 : 0), paint);
                }
                if (caps) {
                    paint.setColor(Color.WHITE);
                    float y = h * (1 - peaks[i] * 32 / 34);
                    c.drawRect(x, y - 3, x + .8f * step, y, paint);
                }
            }
        }
    }
}
