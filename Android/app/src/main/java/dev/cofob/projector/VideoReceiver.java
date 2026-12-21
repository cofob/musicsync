package dev.cofob.projector;

import android.graphics.SurfaceTexture;
import android.media.MediaCodec;
import android.media.MediaFormat;
import android.os.SystemClock;
import android.view.Surface;
import android.view.TextureView;
import java.nio.ByteBuffer;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.TimeUnit;

/** H.264 Annex B access units from a paired PC. Drop an entire GOP on overflow. */
final class VideoReceiver extends TextureView implements TextureView.SurfaceTextureListener {
    private final Receiver host;
    private volatile Session active;
    private int width;
    VideoReceiver(Receiver host) {
        super(host);
        this.host = host;
        setSurfaceTextureListener(this);
        setVisibility(GONE);
    }
    void configure(int requested) {
        if (width == requested) return;
        stop();
        width = requested;
        setAlpha(0f);
        setVisibility(width == 0 ? GONE : VISIBLE);
        if (width != 0 && isAvailable()) start(getSurfaceTexture());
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
    private void start(SurfaceTexture texture) {
        if (width == 0 || texture == null || active != null) return;
        active = new Session(texture,width);
        active.start();
    }
    public void onSurfaceTextureAvailable(SurfaceTexture t,int w,int h) { start(t); }
    public boolean onSurfaceTextureDestroyed(SurfaceTexture t) { stop(); return true; }
    public void onSurfaceTextureSizeChanged(SurfaceTexture t,int w,int h) {}
    public void onSurfaceTextureUpdated(SurfaceTexture t) {}

    static boolean key(byte[] frame) {
        for (int i=2;i+1<frame.length;i++)
            if (frame[i]==1 && frame[i-1]==0 && frame[i-2]==0 && (frame[i+1]&31)==5) return true;
        return false;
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
        boolean waitKey = true;
        Session(SurfaceTexture t,int width) {
            super("Projector AVC");
            surface = new Surface(t);
            w = width;
        }
        void offer(Packet data) {
            if (waitKey && !key(data.bytes)) return;
            waitKey = false;
            if (!queue.offer(data)) {
                queue.clear();
                waitKey = !key(data.bytes);
                if (!waitKey) queue.offer(data);
            }
        }
        public void run() {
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
                boolean visible = false;
                Packet data = null;
                int missed = 0;
                long lastFrame = report;
                while (active == this && !isInterrupted()) {
                    if (data == null) data = queue.poll(6,TimeUnit.MILLISECONDS);
                    if (data != null && data.at-SystemClock.elapsedRealtime() > 65)
                        Thread.sleep(5);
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
                    while ((index = codec.dequeueOutputBuffer(info,0)) >= 0) {
                        long delay = info.presentationTimeUs/1000 - SystemClock.elapsedRealtime();
                        if (delay < -100) {
                            codec.releaseOutputBuffer(index,false);
                            missed++;
                            continue;
                        }
                        codec.releaseOutputBuffer(index,System.nanoTime()+Math.max(0,delay)*1000000L);
                        lastFrame = SystemClock.elapsedRealtime();
                        if (!visible) {
                            visible = true;
                            post(() -> { if (active == this) setAlpha(1f); });
                        }
                        frames++;
                        if (lastFrame-report >= 2000) {
                            int fps = (int)(frames*1000L/(lastFrame-report));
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
                surface.release();
            }
        }
    }
}
