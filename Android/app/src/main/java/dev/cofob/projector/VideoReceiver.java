package dev.cofob.projector;

import android.view.SurfaceHolder;
import android.media.MediaCodec;
import android.media.MediaFormat;
import android.os.SystemClock;
import android.view.Surface;
import android.view.SurfaceView;
import java.nio.ByteBuffer;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.TimeUnit;

/** H.264 Annex B access units from a paired PC. Drop an entire GOP on overflow. */
final class VideoReceiver extends SurfaceView implements SurfaceHolder.Callback {
    private final Receiver host;
    private volatile Session active;
    private int width;
    volatile int heat;
    private float alpha;
    private android.animation.ValueAnimator fade;
    private final Object decoderLock = new Object();
    VideoReceiver(Receiver host) {
        super(host);
        this.host = host;
        // The decoder writes directly to a compositor layer. Keep text and controls above it.
        setZOrderMediaOverlay(true);
        getHolder().addCallback(this);
        setVisibility(GONE);
    }
    /** Another size keeps the last picture. The first video stays transparent until its picture is there. */
    void configure(int requested) {
        if (width == requested) return;
        stop();
        if (width == 0 || requested == 0) {
            if (fade != null) fade.cancel();
            alpha = 0;
        }
        width = requested;
        setVisibility(width == 0 ? GONE : VISIBLE);
        if (width != 0) start(getHolder().getSurface());
    }
    int streams() { return width; }
    boolean visible() { return width != 0 && alpha > 0; }
    /** Mixes the video with the picture below it. UI thread only. */
    void fade(boolean in, Runnable end) {
        if (fade != null) fade.cancel();
        float to = in ? 1 : 0;
        fade = android.animation.ValueAnimator.ofFloat(alpha, to);
        fade.setDuration((long) (FADE * Math.abs(to - alpha)));
        fade.setInterpolator(null);
        fade.addUpdateListener(a -> {
            alpha = (float) a.getAnimatedValue();
            applyAlpha();
        });
        fade.addListener(new android.animation.AnimatorListenerAdapter() {
            private boolean cancelled;
            @Override public void onAnimationCancel(android.animation.Animator a) { cancelled = true; }
            @Override public void onAnimationEnd(android.animation.Animator a) { if (!cancelled) end.run(); }
        });
        fade.start();
    }
    private static final int FADE = 450;
    private void applyAlpha() {
        android.view.SurfaceControl layer = getSurfaceControl();
        if (layer == null || !layer.isValid()) return;
        try (android.view.SurfaceControl.Transaction change = new android.view.SurfaceControl.Transaction()) {
            change.setAlpha(layer, alpha).apply();
        }
    }
    void submit(byte[] frame,long at) {
        Session s = active;
        if (s != null) s.offer(new Packet(frame,at));
    }
    private void stop() {
        Session old = active;
        active = null;
        if (old != null) old.interrupt();
    }
    private void start(Surface texture) {
        if (width == 0 || texture == null || !texture.isValid() || active != null) return;
        active = new Session(texture,width);
        active.start();
    }
    public void surfaceCreated(SurfaceHolder holder) {
        applyAlpha();
        start(holder.getSurface());
    }
    public void surfaceDestroyed(SurfaceHolder holder) { stop(); }
    public void surfaceChanged(SurfaceHolder holder,int format,int w,int h) {}

    static boolean key(byte[] frame) {
        for (int i=2;i+1<frame.length;i++)
            if (frame[i]==1 && frame[i-1]==0 && frame[i-2]==0 && (frame[i+1]&31)==5) return true;
        return false;
    }

    // Never submit a dependent picture after skipping its reference frame.
    // The Windows encoder repeats SPS/PPS with every half-second IDR.
    static final class Gate {
        boolean waitKey = true;
        boolean accept(byte[] bytes,int heat) {
            if (heat >= 3) waitKey = true;
            if (!waitKey) return true;
            if (!key(bytes)) return false;
            waitKey = heat >= 3;
            return true;
        }
    }

    /** Milliseconds before its time that a picture goes to the decoder. One large picture takes longer than a frame,
     * and a picture that comes out late is lost, because the next one is already due. */
    static final int AHEAD = 160;

    // Smooth short deviations and follow a real jump of the time line at once. Then keep to every second refresh
    // (or as many as 30 FPS need) until the time line is most of a refresh away. A time close to a refresh
    // would otherwise fall on either side of it.
    static final class Cadence {
        /** A lost picture does not end the rhythm. After more of them the time line starts again. */
        private static final int LOST = 3;
        private static final double FRAME = 33_333_333;
        private final RefreshClock refresh;
        private long previous, shown;
        Cadence(RefreshClock refresh) { this.refresh = refresh; }
        long present(long targetNs) {
            double period = refresh.period();
            double step = period == 0 ? FRAME : Math.max(1, Math.round(FRAME / period)) * period;
            long passed = Math.max(1, Math.round((targetNs - previous) / step));
            if (previous == 0 || passed > LOST + 1) passed = 1;
            long expected = previous + Math.round(passed * step);
            long error = targetNs - expected;
            if (previous == 0 || Math.abs(error) >= 20_000_000L) previous = targetNs;
            else previous = expected + error / 12;
            if (period == 0) return previous;
            long next = shown == 0 ? 0 : refresh.nearest(shown + Math.round(passed * step));
            shown = Math.abs(previous - next) <= .75 * period ? next : refresh.nearest(previous);
            // The compositor shows a picture at the first refresh after its time.
            return shown - Math.round(period / 2);
        }
    }

    private static final class Packet {
        final byte[] bytes;
        final long at;
        Packet(byte[] bytes,long at) { this.bytes = bytes; this.at = at; }
    }

    private final class Session extends Thread {
        final Surface surface;
        final int w;
        final ArrayBlockingQueue<Packet> queue = new ArrayBlockingQueue<>(32);
        final Gate gate = new Gate();
        Session(Surface t,int width) {
            super("Projector AVC");
            surface = t; // Owned by SurfaceHolder.
            w = width;
        }
        void offer(Packet data) {
            if (!gate.accept(data.bytes,heat)) return;
            if (!queue.offer(data)) {
                queue.clear();
                gate.waitKey = true;
                if (gate.accept(data.bytes,heat)) queue.offer(data);
            }
        }
        public void run() {
            // A resolution change reuses the same holder. Release the previous
            // codec before attaching the new one, without blocking the UI.
            synchronized (decoderLock) {
                if (active == this && surface.isValid()) decode();
            }
        }
        private void decode() {
            MediaCodec codec = null;
            try {
                int h = w == 1280 ? 720 : w == 854 ? 480 : 360;
                MediaFormat format = MediaFormat.createVideoFormat("video/avc",w,h);
                format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE,1048576);
                format.setInteger(MediaFormat.KEY_PRIORITY,0);
                codec = MediaCodec.createDecoderByType("video/avc");
                codec.configure(format,surface,null,0);
                codec.start();
                MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
                long report = SystemClock.elapsedRealtime();
                int frames = 0;
                Packet data = null;
                boolean shown = false;
                int missed = 0, behind = 0;
                long reserve = Long.MAX_VALUE;
                long lastPresentedUs = -1;
                Cadence cadence = new Cadence(host.refresh);
                long lastFrame = report;
                while (active == this && !isInterrupted()) {
                    if (data == null) data = queue.poll(20,TimeUnit.MILLISECONDS);
                    long wait = data == null ? 0 : data.at-SystemClock.elapsedRealtime()-AHEAD;
                    if (wait > 0) Thread.sleep(Math.min(wait,25));
                    else if (data != null) {
                        int slot = codec.dequeueInputBuffer(2000);
                        if (slot >= 0) {
                            ByteBuffer b = codec.getInputBuffer(slot);
                            b.clear();
                            b.put(data.bytes);
                            codec.queueInputBuffer(slot,0,data.bytes.length,data.at*1000,0);
                            data = null;
                        }
                    }
                    int index;
                    long timeoutUs = wait <= 0 && data == null ? 10000 : 0;
                    while ((index = codec.dequeueOutputBuffer(info,timeoutUs)) >= 0) {
                        timeoutUs = 0;
                        long delay = info.presentationTimeUs/1000 - SystemClock.elapsedRealtime();
                        if (delay < -100) {
                            codec.releaseOutputBuffer(index,false);
                            missed++;
                            continue;
                        }
                        // Moderate throttling preserves the decoder reference chain.
                        if (heat == 2 && lastPresentedUs >= 0 && info.presentationTimeUs >= lastPresentedUs
                                && info.presentationTimeUs - lastPresentedUs < 50000) {
                            codec.releaseOutputBuffer(index,false);
                            continue;
                        }
                        lastPresentedUs = info.presentationTimeUs;
                        long nowNs = System.nanoTime();
                        long targetNs = nowNs + delay*1_000_000L;
                        long presentNs = cadence.present(targetNs);
                        reserve = Math.min(reserve,(presentNs-nowNs)/1_000_000L);
                        if (presentNs < nowNs) behind++;
                        codec.releaseOutputBuffer(index,Math.max(nowNs,presentNs));
                        lastFrame = SystemClock.elapsedRealtime();
                        frames++;
                        if (!shown) {
                            shown = true;
                            // Two refreshes of the panel after the time of the first picture.
                            postDelayed(() -> { if (active == this) host.videoStarted(w); }, Math.max(0,delay)+66);
                        }
                        if (lastFrame-report >= 2000) {
                            int fps = Math.round(frames*1000f/(lastFrame-report));
                            frames = 0;
                            report = lastFrame;
                            int queued = queue.size(), late = missed;
                            android.util.Log.i("MusicSync.Video",fps+" FPS, "+queued+" queued, "+late+" dropped, "+behind+" late, reserve "+reserve+" ms");
                            missed = behind = 0;
                            reserve = Long.MAX_VALUE;
                            post(() -> { if (active == this) host.videoReport(w,fps,queued,late); });
                        }
                    }
                    if (SystemClock.elapsedRealtime()-lastFrame > 8000)
                        throw new IllegalStateException("Video timeout");
                }
            } catch (InterruptedException stopped) {
                interrupt();
            } catch (Exception error) {
                android.util.Log.w("MusicSync.AVC","Playback failed",error);
                post(() -> { if (active == this) host.videoReport(w,-1,0,0); });
            } finally {
                if (codec != null) codec.release();
            }
        }
    }
}
