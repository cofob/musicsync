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
    private static native long create(String textures);
    private static native void destroy(long engine);
    private static native void resize(long engine, int w, int h);
    private static native int load(long engine, String path, double blend, boolean custom, boolean preload);
    private static native boolean draw(long engine, short[] samples, boolean limit, int mode, boolean peaks,
                                       boolean segments, float falloff, float scale, int palette, boolean fast);
    private static native void title(long engine, int width, int height, byte[] rgba, double duration);
    static native void spectrum(short[] samples, float[] levels);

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
    private volatile String wanted = "", failed = "";
    private volatile double blend;
    private volatile boolean active, limit;
    private volatile int style, palette;
    private volatile String caption = "";
    private volatile double titleDuration = 4;
    private String previousText = "";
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
    int videoHeat() {
        updateTemperature(SystemClock.elapsedRealtime());
        return Math.max(pacing.heat, hot ? 2 : 0);
    }

    private void reduce(long now) {
        learnedCeiling = quality - 1;
        retryHigher = now + 90000;
        setQuality(quality - 1);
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
        if (p != profile) {
            profile = p;
            automatic = p < 0;
            setQuality(automatic ? (pacing.panel30 ? 0 : 1) : Math.min(p, DisplayProfile.NATIVE));
        }
        String mode = s.optString("mode", "spectrum");
        boolean milk = mode.equals("milkdrop") && !path.isEmpty();
        limit = s.optBoolean("limit");
        blend = s.optDouble("blend", 0);
        if (!path.equals(wanted)) {
            failed = "";
            wanted = path;
            resetStats(blend + 0.5);
        }
        classic.configure(s, mode.equals("scope"));
        style = milk ? 2 : mode.equals("scope") ? 1 : 0;
        palette = s.optInt("palette", 0);
        titleDuration = Math.max(2, Math.min(10, s.optDouble("captionSeconds", 4)));
        caption = milk ? s.optString("caption", "") : "";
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

    void tick(long vsync) {
        updateTemperature(SystemClock.elapsedRealtime());
        // Short window includes blends and swap stalls ignored by the slower telemetry.
        if (automatic && active && quality > 0 && failed.isEmpty()) {
            long now = SystemClock.elapsedRealtime();
            int count = completed.get();
            if (now < settleUntil || windowStart == 0 || now - windowStart > 1000) {
                windowStart = now;
                windowFrames = count;
            } else if (now - windowStart >= (pacing.panel30 ? 500 : 350)) {
                float hz = getDisplay() == null ? 60 : getDisplay().getRefreshRate();
                if (DisplayProfile.missesBudget(count-windowFrames, now-windowStart, pacing.goal(hz)))
                    reduce(now);
                windowStart = now;
                windowFrames = count;
            }
        }
        if (!pacing.due(vsync, quality, hot)) return;
        if (active && failed.isEmpty()) {
            requested = vsync;
            requestRender();
        }
        else
            classic.invalidate();
    }

    void measure() {
        if (!active || !failed.isEmpty() || (style == 2 && !current.equals(wanted)))
            return;
        long now = SystemClock.elapsedRealtime(), dt = now - sampleStart;
        if (sampleStart == 0) {
            sampleStart = now;
            frames.set(0);
            return;
        }
        if (dt < 950)
            return;
        int fps = Math.round(frames.getAndSet(0) * 1000f / dt);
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
        boolean heavy = slow && !limited && now >= warmupUntil && (!automatic || quality == 0)
            && now - slowSince >= (automatic ? 2000 : 5000);
        if (now - lastMemoryCheck > 15000) {
            lastMemoryCheck = now;
            memoryMiB = (int) (android.os.Debug.getPss() / 1024);
        }
        host.report(fps, width, heavy, false, memoryMiB, thermalStatus);
        if (automatic && (DisplayProfile.overloaded(quality, goal, fps) || hot) && quality > 0)
            reduce(now);
        else if (automatic && !hot && pacing.heat == 0 && !temperatureUnavailable && goodSince > 0 && now - goodSince > 20000 && quality < (pacing.panel30 ? 1 : 4)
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
    }
    private void release() {
        if (engine != 0)
            destroy(engine);
        engine = 0;
        current = "";
        displayedStyle = 0;
        previousText = "";
    }

    // Only the text mask is rasterized on Android. Motion and feedback use
    // MilkDropKit's title mesh and the same timing as the Metal renderer.
    private void updateTitle() {
        String text = caption;
        if (text.equals(previousText)) return;
        previousText = text;
        if (text.isEmpty()) {
            title(engine, 0, 0, null, 0);
            return;
        }
        double ratio = Math.min(1, 1536.0 / Math.max(width, height));
        int w = Math.max(16, (int) (width * ratio)), h = Math.max(16, (int) (height * ratio));
        Bitmap bitmap = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        android.text.TextPaint ink = new android.text.TextPaint(Paint.ANTI_ALIAS_FLAG);
        ink.setTypeface(Typeface.create(Typeface.SERIF, Typeface.ITALIC));
        ink.setColor(Color.WHITE);
        ink.setTextSize(Math.max(6, w / 16f));
        ink.setTextAlign(Paint.Align.CENTER);
        String line = android.text.TextUtils.ellipsize(text, ink, w, android.text.TextUtils.TruncateAt.END).toString();
        new Canvas(bitmap).drawText(line, w * .5f, h * .5f, ink);
        ByteBuffer pixels = ByteBuffer.allocate(bitmap.getByteCount());
        bitmap.copyPixelsToBuffer(pixels);
        bitmap.recycle();
        title(engine, w, h, pixels.array(), titleDuration);
    }
    @Override
    public void onDrawFrame(GL10 gl) {
        if (!active) {
            release();
            GLES30.glClear(GLES30.GL_COLOR_BUFFER_BIT);
            return;
        }
        String next = wanted;
        if (width <= 0 || height <= 0) return;
        if (engine == 0) {
            engine = create(new File(host.getFilesDir(), "textures").getPath());
            if (engine != 0) resize(engine, width, height);
        }
        long request = requested;
        copy(pcm);
        int mode = style;
        // Continue animating the previous mode while the shared EGL worker
        // links shaders and decodes custom textures for the requested preset.
        int prepared = 1;
        if (engine != 0 && mode == 2 && !current.equals(next)) {
            double duration = current.isEmpty() ? 0 : blend;
            if (automatic && quality <= 1) duration = Math.min(duration, quality == 0 ? .25 : .65);
            prepared = load(engine, next, duration, new File(next + ".textures").isDirectory(), false);
            if (prepared == 0) mode = displayedStyle;
        }
        String upcoming = preview;
        if (engine != 0 && mode == 2 && prepared > 0 && !upcoming.isEmpty() && !upcoming.equals(next)) {
            int result = load(engine, upcoming, 0, new File(upcoming + ".textures").isDirectory(), true);
            if (result != 0 && preview.equals(upcoming)) {
                preview = "";
                post(() -> host.prepared(upcoming, result > 0));
            }
        }
        if (engine != 0 && prepared > 0) updateTitle();
        if (engine == 0 || prepared < 0
            || !draw(engine, pcm, limit, mode, classic.caps, classic.segmented, classic.fall, scale, palette, automatic && quality <= 2)) {
            release();
            failed = next;
            post(() -> {
                if (next.equals(wanted)) {
                    classic.setVisibility(VISIBLE);
                    host.report(0, width, false, true, memoryMiB, 0);
                }
            });
            return;
        }
        if (prepared > 0) {
            displayedStyle = mode;
            current = mode == 2 ? next : "";
        }
        if (request != 0) {
            if (presentation && !EGLExt.eglPresentationTimeANDROID(EGL14.eglGetCurrentDisplay(),
                    EGL14.eglGetCurrentSurface(EGL14.EGL_DRAW), request + PRESENT_NS))
                presentation = false;
            double elapsed = (System.nanoTime() - request) / 1e6;
            if (elapsed > 0 && elapsed < 100) drawMs += (elapsed - drawMs) / 8;
        }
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
