using System.Buffers.Binary;
using NAudio.Wave;

namespace MusicSync;

/// The renderer uses the same 44.1 kHz stereo window for playback and live
/// input. Keep only the most recent block, including high-rate USB devices.
public sealed class VisualizerSamples
{
    readonly int channels, bytes, stride;
    readonly bool floating;
    readonly double step;
    readonly float[] buffer;
    int head, valid;
    long received;

    public VisualizerSamples(WaveFormat format)
    {
        if (format is WaveFormatExtensible extended) format = extended.ToStandardWaveFormat();
        floating = format.Encoding == WaveFormatEncoding.IeeeFloat;
        if (format.SampleRate is < 8000 or > 384000 || format.Channels is < 1 or > 64 ||
            (floating ? format.BitsPerSample != 32 :
             format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample is not (16 or 24 or 32)))
            throw new NotSupportedException("Choose a device with a supported PCM format.");
        channels = format.Channels;
        bytes = format.BitsPerSample / 8;
        stride = channels * bytes;
        step = format.SampleRate/(double)Deck.Hz;
        buffer = new float[((int)Math.Ceiling(2048*step)+2)*2];
    }

    float Sample(ReadOnlySpan<byte> data)
    {
        float value = bytes switch
        {
            2 => BinaryPrimitives.ReadInt16LittleEndian(data)/32768f,
            3 => (data[0]<<8 | data[1]<<16 | data[2]<<24)/2147483648f,
            _ when floating => BinaryPrimitives.ReadSingleLittleEndian(data),
            _ => BinaryPrimitives.ReadInt32LittleEndian(data)/2147483648f
        };
        return float.IsFinite(value) ? Math.Clamp(value,-1,1) : 0;
    }

    public void Add(ReadOnlySpan<byte> data)
    {
        int count = data.Length/stride;
        if (count == 0) return;
        lock (buffer)
        {
            for (int i=Math.Max(0,count-buffer.Length/2); i<count; i++)
            {
                var frame = data[(i*stride)..];
                float left = Sample(frame);
                buffer[head++] = left;
                buffer[head++] = channels == 1 ? left : Sample(frame[bytes..]);
                if (head == buffer.Length) head = 0;
            }
            valid = Math.Min(buffer.Length/2,valid+count);
            received = Environment.TickCount64;
        }
    }

    public void Read(float[] stereo)
    {
        Array.Clear(stereo);
        lock (buffer)
        {
            // Loopback can stop producing callbacks entirely during silence.
            if (Environment.TickCount64-received > 180) return;
            for (int i=0; i<stereo.Length/2; i++)
            {
                double offset = i*step;
                int older = (int)Math.Ceiling(offset);
                if (older >= valid) break;
                int a = (head-2-2*older+buffer.Length)%buffer.Length;
                int b = (a+2)%buffer.Length;
                int dest = stereo.Length-2-2*i;
                float mix = (float)(older-offset);
                stereo[dest] = buffer[a]+mix*(buffer[b]-buffer[a]);
                stereo[dest+1] = buffer[a+1]+mix*(buffer[b+1]-buffer[a+1]);
            }
        }
    }

    public void Clear()
    {
        lock (buffer) { Array.Clear(buffer); valid = head = 0; }
    }
}
