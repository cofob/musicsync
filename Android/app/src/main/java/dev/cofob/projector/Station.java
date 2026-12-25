package dev.cofob.projector;

import android.app.AlertDialog;
import android.content.SharedPreferences;
import android.os.*;
import android.text.InputType;
import android.view.*;
import android.widget.*;
import androidx.media3.common.*;
import androidx.media3.datasource.DefaultHttpDataSource;
import androidx.media3.exoplayer.ExoPlayer;
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory;
import java.io.*;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import org.json.JSONObject;

/** Foreground player. The desktop listener stays suspended until the user returns to it. */
final class Station implements Player.Listener {
    private final Receiver host;
    private final SharedPreferences prefs;
    private final Display display;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final String url;
    private final MpdClient mpd;
    private final ExoPlayer player;
    private final StreamPcm pcm;
    private final TextView status;
    private final Button toggle, visual, preset;
    private final LinearLayout controls;
    private String track = "", message = "Connecting…", mpdState = "";
    private String[] presets = {};
    private int mode, selection;
    private boolean closed, started, visible;
    private final Runnable retry = this::tune;

    static String streamUrl(String value) {
        URI uri = URI.create(value.trim());
        if (!("http".equalsIgnoreCase(uri.getScheme()) || "https".equalsIgnoreCase(uri.getScheme()))
                || uri.getHost() == null || uri.getUserInfo() != null || uri.getPort() > 65535 || uri.getPort() == 0)
            throw new IllegalArgumentException();
        return uri.toASCIIString();
    }

    private static EditText field(LinearLayout box, String label, String value, int type) {
        TextView title = new TextView(box.getContext());
        title.setText(label);
        box.addView(title);
        EditText text = new EditText(box.getContext());
        text.setInputType(type);
        text.setSingleLine();
        text.setText(value);
        box.addView(text);
        return text;
    }

    static void setup(Receiver host, SharedPreferences prefs, boolean server) {
        ScrollView scroll = new ScrollView(host);
        LinearLayout box = new LinearLayout(host);
        box.setOrientation(LinearLayout.VERTICAL);
        int padding = (int) (24 * host.getResources().getDisplayMetrics().density);
        box.setPadding(padding, padding/2, padding, 0);
        scroll.addView(box);
        int uri = InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI;
        EditText address = server ? field(box, "MPD host", prefs.getString("mpdHost", ""), uri) : null;
        EditText port = server ? field(box, "Control port", prefs.getString("mpdPort", "6600"), InputType.TYPE_CLASS_NUMBER) : null;
        EditText pass = server ? field(box, "Password (optional, unencrypted, not saved)", "",
            InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD) : null;
        String key = server ? "mpdStream" : "radioStream";
        EditText stream = field(box, server ? "MPD audio URL · blank uses http://host:8000/"
            : "Station URL · direct audio or HLS (.m3u8)", prefs.getString(key, ""), uri);
        stream.setHint(server ? "http://192.168.1.10:8000/" : "https://…");
        TextView help = new TextView(host);
        help.setText(server ? "Enable the httpd output in MPD. Use a trusted network."
            : "Use the stream address, not the station website.");
        box.addView(help);
        AlertDialog dialog = new AlertDialog.Builder(host).setTitle(server ? "Music Player Daemon" : "Internet radio")
            .setView(scroll).setNegativeButton("Cancel", null).setPositiveButton(server ? "Connect" : "Play", null).create();
        dialog.show();
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v -> {
            String name = server ? address.getText().toString().trim() : "";
            String password = server ? pass.getText().toString() : "";
            int number = 6600;
            if (server) {
                try {
                    if (name.isEmpty() || !name.matches("[A-Za-z0-9._:-]+")) throw new IllegalArgumentException();
                    new URI("http", null, name, 8000, "/", null, null).parseServerAuthority();
                    MpdClient.quote(password);
                } catch (Exception e) { address.setError("Enter a hostname or IP address"); return; }
                try {
                    number = Integer.parseInt(port.getText().toString());
                    if (number < 1 || number > 65535) throw new NumberFormatException();
                } catch (NumberFormatException e) { port.setError("Enter port 1–65535"); return; }
            }
            String raw = stream.getText().toString().trim(), url;
            try {
                url = streamUrl(server && raw.isEmpty()
                    ? new URI("http", null, name, 8000, "/", null, null).toString() : raw);
            } catch (Exception e) { stream.setError("Enter an HTTP or HTTPS audio URL"); return; }
            SharedPreferences.Editor save = prefs.edit().putString(key, raw);
            if (server) save.putString("mpdHost", name).putString("mpdPort", Integer.toString(number));
            save.apply();
            dialog.dismiss();
            host.listen(url, name, number, password);
        });
    }

    Station(Receiver host, SharedPreferences prefs, Display display, LinearLayout form, TextView status,
            String url, String name, int port, String password) {
        this.host = host;
        this.prefs = prefs;
        this.display = display;
        this.url = url;
        this.status = status;
        mpd = name.isEmpty() ? null : new MpdClient(name, port, password,
            (state, title) -> ui.post(() -> updateMpd(state, title)));
        StreamRenderers factory = new StreamRenderers(host);
        // Keep playlist segments and redirects on HTTP(S), including nested HLS URLs.
        DefaultHttpDataSource.Factory http = new DefaultHttpDataSource.Factory()
            .setUserAgent("MusicSync/Android").setConnectTimeoutMs(8000).setReadTimeoutMs(12000);
        player = new ExoPlayer.Builder(host, factory)
            .setMediaSourceFactory(new DefaultMediaSourceFactory(http)).build();
        player.setTrackSelectionParameters(player.getTrackSelectionParameters().buildUpon()
            .setTrackTypeDisabled(C.TRACK_TYPE_VIDEO, true).build());
        player.setAudioAttributes(AudioAttributes.DEFAULT, true);
        player.addListener(this);
        pcm = factory.pcm;
        controls = new LinearLayout(host);
        controls.setOrientation(LinearLayout.VERTICAL);
        form.addView(controls);
        LinearLayout row = row();
        if (mpd != null) button(row, "Previous", () -> mpd.send(MpdClient.Command.PREVIOUS));
        toggle = button(row, "Play", this::toggle);
        if (mpd != null) button(row, "Next", () -> mpd.send(MpdClient.Command.NEXT));
        button(row, "Stop listening", host::desktop);
        row = row();
        visual = button(row, "Visualizer", () -> {
            mode = (mode + 1) % 3;
            configure();
        });
        preset = button(row, "Preset", this::choose);
        button(row, "Full screen", host::hideOptions);
        toggle.requestFocus();
        list();
        mode = prefs.getInt("stationMode", 2);
        configure();
        if (mpd == null) tune();
        else mpd.start();
    }

    private LinearLayout row() {
        LinearLayout row = new LinearLayout(host);
        controls.addView(row);
        return row;
    }
    private Button button(LinearLayout row, String label, Runnable action) {
        Button b = new Button(host);
        b.setText(label);
        b.setAllCaps(false);
        b.setOnClickListener(v -> action.run());
        row.addView(b, new LinearLayout.LayoutParams(0, -2, 1));
        return b;
    }

    /** Presets with a defect in their own file are left out unless the user includes them. */
    private void list() {
        List<String> names = new ArrayList<>();
        try { names.addAll(Arrays.asList(host.getAssets().list("presets"))); }
        catch (IOException ignored) {}
        if (!prefs.getBoolean("stationBrokenPresets", false)) {
            try (BufferedReader in = new BufferedReader(new InputStreamReader(host.getAssets().open("broken-presets.txt"), StandardCharsets.UTF_8))) {
                Set<String> broken = new HashSet<>();
                for (String name; (name = in.readLine()) != null;) broken.add(name);
                names.removeAll(broken);
            } catch (IOException ignored) {}
        }
        presets = names.toArray(new String[0]);
        Arrays.sort(presets, String.CASE_INSENSITIVE_ORDER);
        selection = Math.max(0, Arrays.asList(presets).indexOf(prefs.getString("stationPreset", "Geiss - Cosmic Dust 2.milk")));
    }

    private void choose() {
        if (presets.length == 0) return;
        boolean broken = prefs.getBoolean("stationBrokenPresets", false);
        boolean wrap = prefs.getBoolean("stationWrap", false);
        boolean exact = prefs.getBoolean("stationExact", false);
        new AlertDialog.Builder(host).setTitle("MilkDrop")
            .setNegativeButton(wrap ? "Cut long titles" : "Wrap long titles", (d, i) -> {
                prefs.edit().putBoolean("stationWrap", !wrap).apply();
                render();
            })
            .setPositiveButton(exact ? "Fast picture" : "Exact picture (slow)", (d, i) -> {
                prefs.edit().putBoolean("stationExact", !exact).apply();
                render();
            })
            .setNeutralButton(broken ? "Hide broken presets" : "Include broken presets", (d, i) -> {
                prefs.edit().putBoolean("stationBrokenPresets", !broken).apply();
                list();
                configure();
                choose();
            })
            .setSingleChoiceItems(presets, selection, (d, i) -> {
                selection = i;
                mode = 2;
                configure();
                d.dismiss();
            }).show();
    }

    private String path = "";
    private void configure() {
        if (presets.length == 0) mode = 0;
        preset.setEnabled(presets.length > 0);
        String file = presets.length == 0 ? "" : presets[selection];
        if (mode == 2 && !path.endsWith("/" + file)) {
            File dir = new File(host.getCacheDir(), "station");
            dir.mkdirs();
            File target = new File(dir, file);
            try (InputStream in = host.getAssets().open("presets/" + file);
                 OutputStream out = new FileOutputStream(target)) {
                byte[] bytes = new byte[16384];
                for (int n; (n = in.read(bytes)) > 0;) out.write(bytes, 0, n);
                path = target.getPath();
            } catch (IOException e) { mode = 0; }
        }
        prefs.edit().putInt("stationMode", mode).putString("stationPreset", file).apply();
        visual.setText(new String[]{"Spectrum", "Oscilloscope", "MilkDrop"}[mode]);
        render();
    }

    private void render() {
        String modeName = new String[]{"spectrum", "scope", "milkdrop"}[mode];
        JSONObject state = new JSONObject(java.util.Map.of("playing", true, "mode", modeName,
            "limit", true, "blend", 0.6, "caption", track,
            "wrap", prefs.getBoolean("stationWrap", false), "exact", prefs.getBoolean("stationExact", false)));
        display.configure(state, mode == 2 ? path : "");
        refresh();
    }
    private void refresh() {
        boolean play = player.getPlayWhenReady() && (mpd == null || "play".equals(mpdState));
        toggle.setText(play ? "Pause" : "Play");
        String text = (mpd == null ? "Internet radio" : "MPD") + "  ·  " + message;
        if (!track.isEmpty()) text += "\n" + track;
        if (mode == 2) text += "\n" + presets[selection].replace(".milk", "");
        status.setText(text);
        host.stationCaption(player.isPlaying() ? (mode == 2 ? "" : track) : message);
    }

    private void tune() {
        if (closed) return;
        ui.removeCallbacks(retry);
        started = true;
        message = "Buffering…";
        player.setMediaItem(MediaItem.fromUri(url));
        player.prepare();
        player.play();
        refresh();
    }

    private void updateMpd(String state, String title) {
        if (closed) return;
        boolean changed = !state.equals(mpdState);
        mpdState = state;
        if ("play".equals(state)) {
            if (!started) tune();
        } else {
            ui.removeCallbacks(retry);
            if (started) player.stop();
            started = false;
            message = "error".equals(state) ? title : "pause".equals(state) ? "Paused" : "Stopped";
        }
        String label = "error".equals(state) ? "" : title;
        if (changed || !label.equals(track)) { track = label; render(); }
        else refresh();
    }

    private void toggle() {
        if (mpd != null && "play".equals(mpdState) && !player.getPlayWhenReady()) tune();
        else if (mpd != null) mpd.send("play".equals(mpdState) ? MpdClient.Command.PAUSE : MpdClient.Command.PLAY);
        else if (player.getPlayWhenReady()) {
            ui.removeCallbacks(retry);
            player.pause();
            message = "Paused";
            refresh();
        } else tune();
    }

    @Override public void onMediaMetadataChanged(MediaMetadata data) {
        if (closed || mpd != null) return;
        CharSequence title = data.title != null ? data.title : data.station;
        track = title == null ? "" : title.toString();
        if (data.artist != null) track = data.artist + " — " + track;
        render();
    }
    @Override public void onIsPlayingChanged(boolean playing) {
        if (closed) return;
        display.stream(playing ? pcm : null);
        if (playing) {
            message = "Playing";
            if (!visible) { visible = true; host.hideOptions(); }
        }
        refresh();
    }
    @Override public void onPlayWhenReadyChanged(boolean ready, int reason) {
        if (closed || ready || !started) return;
        ui.removeCallbacks(retry);
        message = "Paused";
        refresh();
    }
    @Override public void onPlaybackStateChanged(int state) {
        if (closed || !started) return;
        if (state == Player.STATE_BUFFERING) { message = "Buffering…"; refresh(); }
        if (state == Player.STATE_ENDED && player.getPlayWhenReady()) retry();
    }
    @Override public void onPlayerError(PlaybackException error) { if (!closed && started && player.getPlayWhenReady()) retry(); }
    private void retry() {
        message = "Stream unavailable. Check audio URL. Retrying…";
        refresh();
        ui.removeCallbacks(retry);
        ui.postDelayed(retry, 5000);
    }

    boolean key(int key) {
        switch (key) {
        case KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE: toggle(); return true;
        case KeyEvent.KEYCODE_MEDIA_NEXT:
        case KeyEvent.KEYCODE_MEDIA_PREVIOUS:
            if (mpd == null) return false;
            mpd.send(key == KeyEvent.KEYCODE_MEDIA_NEXT ? MpdClient.Command.NEXT : MpdClient.Command.PREVIOUS);
            return true;
        case KeyEvent.KEYCODE_DPAD_LEFT:
        case KeyEvent.KEYCODE_DPAD_RIGHT:
            if (mode != 2 || presets.length == 0) return false;
            selection = Math.floorMod(selection + (key == KeyEvent.KEYCODE_DPAD_LEFT ? -1 : 1), presets.length);
            configure();
            return true;
        default: return false;
        }
    }

    void close() {
        closed = true;
        ui.removeCallbacksAndMessages(null);
        if (mpd != null) mpd.close();
        player.removeListener(this);
        player.release();
        display.stream(null);
        ((ViewGroup) controls.getParent()).removeView(controls);
    }
}
