package dev.cofob.projector;

/** Times are monotonic milliseconds. No dependency on wall clocks or Android in tests. */
final class SyncClock {
    private double offset, best, jitter, transit;
    private long measured = -1;
    private boolean sampled;
    int rtt;

    boolean valid(long now) {
        return measured >= 0 && now >= measured && now - measured < 30000;
    }

    synchronized boolean sample(long sent, long desktop, long now) {
        long round = now - sent;
        if (sent < 0 || desktop < 0 || round < 0 || round > 500) return false;
        double candidate = sent + round * .5 - desktop;
        if (!valid(now)) {
            offset = candidate;
            best = round;
            sampled = false;
            jitter = 0;
        } else {
            // Prefer a short round trip. Age the minimum so a change of route
            // cannot permanently freeze the clock on a previous Wi-Fi link.
            best = Math.min(round, best + Math.min(20, (now - measured) / 1000.0));
            if (round > best + 12 && now - measured < 12000) return false;
            offset += (candidate - offset) * (round < rtt / 2.0 ? 1 : .25);
        }
        measured = now;
        rtt = (int) round;
        return true;
    }

    long age(long sent, long now) {
        return valid(now) ? now - Math.round(sent + offset) : 0;
    }

    private long peak, lastPeak;
    synchronized int buffer(long now) {
        // Keep a burst in reserve, then return slowly towards the normal margin.
        return (int)Math.min(480, 300 + Math.max(0, peak - Math.max(0,now-lastPeak-10000)/100));
    }

    synchronized long deadline(long sent, long presentation, long now) {
        return deadline(sent,presentation,now,500);
    }

    synchronized long deadline(long sent, long presentation, long now, int cap) {
        long age = age(sent, now);
        if (valid(now)) {
            if (sampled) jitter += (Math.min(150, Math.abs(age - transit)) - jitter) / 12;
            if (age > 45 && age - 45 >= buffer(now) - 300) {
                peak = Math.min(180,age - 45);
                lastPeak = now;
            }
            transit = age;
            sampled = true;
        }
        return now + Math.max(-200, Math.min(cap, presentation - sent - age));
    }

    synchronized int variation() { return (int) Math.ceil(jitter); }

    int lead(int drawMs, int audioMs) {
        int network = (rtt + 1) / 2 + 3 * variation();
        // Cover one full PCM block and one scheduling interval.
        return Math.max(40, Math.min(240, network + Math.max(drawMs, audioMs) + 25));
    }

    // Estimate when the next frame written to AudioTrack will reach its output.
    static double tail(long written, long head, long position, long nanos, long nowNanos) {
        double prediction = (written - position) / 48.0 + (nanos - nowNanos) / 1e6;
        if (position >= 0 && position <= written && nanos > 0 &&
            Math.abs(nowNanos - nanos) < 250000000 && prediction >= -10 && prediction <= 400)
            return Math.max(0, prediction);
        return Math.max(0, Math.min(400, (written - head) / 48.0));
    }

    // Follow oscillator drift gradually. Avoid changing pitch on individual
    // jittery arrivals. A large discontinuity is handled by the queue instead.
    static int correctedFrames(double errorMs) {
        if (Math.abs(errorMs) < 2) return 960;
        return 960 + (int) Math.max(-9, Math.min(9, Math.round(errorMs * .4)));
    }
}
