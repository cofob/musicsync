package dev.cofob.projector;

import android.content.Context;
import androidx.media3.common.C;
import androidx.media3.common.Format;
import androidx.media3.common.MimeTypes;
import androidx.media3.common.audio.AudioProcessor;
import androidx.media3.exoplayer.DefaultRenderersFactory;
import androidx.media3.exoplayer.audio.*;
import java.nio.ByteBuffer;

final class StreamRenderers extends DefaultRenderersFactory {
    final StreamPcm pcm = new StreamPcm();
    private long pts;

    StreamRenderers(Context context) { super(context); }

    @Override protected AudioSink buildAudioSink(Context context, boolean floats, boolean playbackParams) {
        TeeAudioProcessor tap = new TeeAudioProcessor(new TeeAudioProcessor.AudioBufferSink() {
            public void flush(int rate, int channels, int encoding) {
                pcm.format(encoding == C.ENCODING_PCM_16BIT ? rate : 0, channels);
            }
            public void handleBuffer(ByteBuffer data) { pcm.append(data, pts); }
        });
        DefaultAudioSink output = new DefaultAudioSink.Builder(context)
            .setEnableFloatOutput(false).setAudioProcessors(new AudioProcessor[]{tap}).build();
        return new ForwardingAudioSink(output) {
            // Passthrough would bypass the PCM tap on HDMI receivers.
            @Override public int getFormatSupport(Format format) {
                return MimeTypes.AUDIO_RAW.equals(format.sampleMimeType)
                    ? super.getFormatSupport(format) : SINK_FORMAT_UNSUPPORTED;
            }
            @Override public boolean supportsFormat(Format format) {
                return getFormatSupport(format) != SINK_FORMAT_UNSUPPORTED;
            }
            @Override public boolean handleBuffer(ByteBuffer data, long time, int count)
                    throws InitializationException, WriteException {
                pts = time;
                return super.handleBuffer(data, time, count);
            }
            @Override public long getCurrentPositionUs(boolean ended) {
                long time = super.getCurrentPositionUs(ended);
                if (time != CURRENT_POSITION_NOT_SET) pcm.position(time);
                return time;
            }
        };
    }
}
