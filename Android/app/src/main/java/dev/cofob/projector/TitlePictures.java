package dev.cofob.projector;

import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.util.Base64;

/** The last text that the computer has drawn with one of its fonts. */
final class TitlePictures {
    static final int LIMIT = 2 * 1024 * 1024;
    private String id = "";
    private Bitmap picture, strip;
    private int stripWidth;

    /** Null for data that is not a small picture. */
    static Bitmap decode(String data) {
        if (data.isEmpty() || data.length() > LIMIT) return null;
        try {
            byte[] bytes = Base64.decode(data, Base64.DEFAULT);
            BitmapFactory.Options options = new BitmapFactory.Options();
            options.inJustDecodeBounds = true;
            BitmapFactory.decodeByteArray(bytes, 0, bytes.length, options);
            if (options.outWidth < 1 || options.outHeight < 1 || options.outWidth > 2048 || options.outHeight > 2048) return null;
            options.inJustDecodeBounds = false;
            return BitmapFactory.decodeByteArray(bytes, 0, bytes.length, options);
        } catch (IllegalArgumentException e) {
            return null;
        }
    }

    void put(String key, Bitmap bitmap) {
        id = key;
        picture = bitmap;
        strip = null;
    }

    /** Null if this is not the last one, so that the text gets the font of this device. */
    Bitmap get(String key) { return !key.isEmpty() && key.equals(id) ? picture : null; }

    Bitmap strip(String key, int width) {
        if (get(key) == null || width <= 0) return null;
        if (strip == null || stripWidth != width) {
            strip = TitleImage.strip(picture, width);
            stripWidth = width;
        }
        return strip;
    }
}
