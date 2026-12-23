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
    private final Object decoderLock = new Object();
    VideoReceiver(Receiver host) {
        super(host);
        this.host = host;
        // The decoder writes directly to a compositor layer. Keep text and controls above it.
        setZOrderMediaOverlay(true);
        getHolder().addCallback(this);
        setVisibility(GONE);
    }
    void configure(int requested) {
        if (width == requested) return;
        stop();
        width = requested;
        setVisibility(width == 0 ? GONE : VISIBLE);
        if (width != 0) start(getHolder().getSurface());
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
    public void surfaceCreated(SurfaceHolder holder) { start(holder.getSurface()); }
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

    // The encoder targets 30 FPS, but Windows wake-ups jitter by several ms.
    // Smooth only short deviations and immediately follow a real timeline jump.
    static final class Cadence {
        private long previous;
        long present(long targetNs) {
            long expected = previous + 33_333_333L;
            long error = targetNs - expected;
            if (previous == 0 || Math.abs(error) >= 20_000_000L) previous = targetNs;
            else previous = expected + error / 12;
            return previous;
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
                int missed = 0;
                long lastPresentedUs = -1;
                Cadence cadence = new Cadence();
                long lastFrame = report;
                while (active == this && !isInterrupted()) {
                    if (data == null) data = queue.poll(20,TimeUnit.MILLISECONDS);
                    long wait = data == null ? 0 : data.at-SystemClock.elapsedRealtime()-65;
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
                        codec.releaseOutputBuffer(index,Math.max(nowNs,cadence.present(targetNs)));
                        lastFrame = SystemClock.elapsedRealtime();
                        frames++;
                        if (lastFrame-report >= 2000) {
                            int fps = Math.round(frames*1000f/(lastFrame-report));
                            frames = 0;
                            report = lastFrame;
                            int queued = queue.size(), late = missed;
                            missed = 0;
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
