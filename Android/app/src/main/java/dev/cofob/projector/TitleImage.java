package dev.cofob.projector;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.text.Layout;
import android.text.StaticLayout;
import android.text.TextPaint;
import android.text.TextUtils;

/** The white text of a MilkDrop title on a transparent canvas. */
final class TitleImage {
    private TitleImage() {}

    /** The text lines that stay visible: the title mesh crops a canvas that is nearly square. */
    static int mostLines(int w, int h, float pitch) {
        return Math.max(1, (int) (.9 * Math.min(h, .75 * Math.max(w, h)) / pitch));
    }

    /** A picture from the computer on a canvas of another size. */
    static Bitmap fit(int w, int h, Bitmap picture) {
        Bitmap bitmap = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        float scale = Math.min(w / (float) picture.getWidth(), h / (float) picture.getHeight());
        Canvas canvas = new Canvas(bitmap);
        canvas.translate((w - picture.getWidth() * scale) * .5f, (h - picture.getHeight() * scale) * .5f);
        canvas.scale(scale, scale);
        canvas.drawBitmap(picture, 0, 0, new Paint(Paint.FILTER_BITMAP_FLAG));
        return bitmap;
    }

    /** Only the text of a picture, with a shadow, for a view of this width. Null if there is nothing to see. */
    static Bitmap strip(Bitmap picture, int width) {
        int w = picture.getWidth(), h = picture.getHeight();
        int[] pixels = new int[w * h];
        picture.getPixels(pixels, 0, w, 0, 0, w, h);
        int left = w, right = -1, top = h, bottom = -1;
        for (int i = 0; i < pixels.length; i++) {
            if (pixels[i] >>> 24 == 0) continue;
            int x = i % w, y = i / w;
            left = Math.min(left, x);
            right = Math.max(right, x);
            top = Math.min(top, y);
            bottom = y;
        }
        if (right < 0) return null;
        float scale = width / (float) w;
        int margin = 4;
        Bitmap text = Bitmap.createBitmap(picture, left, top, right - left + 1, bottom - top + 1);
        Bitmap bitmap = Bitmap.createBitmap(Math.max(1, Math.round(text.getWidth() * scale)) + 2 * margin,
            Math.max(1, Math.round(text.getHeight() * scale)) + 2 * margin, Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(bitmap);
        android.graphics.RectF place = new android.graphics.RectF(margin, margin, bitmap.getWidth() - margin, bitmap.getHeight() - margin);
        Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG);
        paint.setColorFilter(new android.graphics.PorterDuffColorFilter(Color.BLACK, android.graphics.PorterDuff.Mode.SRC_IN));
        for (int i = 1; i <= 2; i++) {
            canvas.save();
            canvas.translate(i, i);
            canvas.drawBitmap(text, null, place, paint);
            canvas.restore();
        }
        paint.setColorFilter(null);
        canvas.drawBitmap(text, null, place, paint);
        return bitmap;
    }

    /** wrap: break a title that is wider than the canvas into lines. MilkDrop cuts it, which is the default. */
    static Bitmap draw(int w, int h, String text, boolean wrap) {
        Bitmap bitmap = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(bitmap);
        TextPaint ink = new TextPaint(Paint.ANTI_ALIAS_FLAG);
        ink.setTypeface(Typeface.create(Typeface.SERIF, Typeface.ITALIC));
        ink.setColor(Color.WHITE);
        ink.setTextSize(Math.max(6, w / 16f));
        if (wrap && ink.measureText(text) > w) {
            Paint.FontMetrics m = ink.getFontMetrics();
            float pitch = ink.getTextSize() * 1.15f;
            // Titles wrap a little before the edge, because the title mesh waves.
            StaticLayout layout = StaticLayout.Builder.obtain(text, 0, text.length(), ink, (int) (w * .94))
                .setAlignment(Layout.Alignment.ALIGN_CENTER)
                .setBreakStrategy(Layout.BREAK_STRATEGY_BALANCED)
                .setHyphenationFrequency(Layout.HYPHENATION_FREQUENCY_NONE)
                .setIncludePad(false)
                .setLineSpacing(0, pitch / (m.descent - m.ascent))
                .setMaxLines(mostLines(w, h, pitch))
                .setEllipsize(TextUtils.TruncateAt.END)
                .build();
            // The baseline of a single line is in the middle. More lines have their middle there.
            float middle = (layout.getLineBaseline(0) + layout.getLineBaseline(layout.getLineCount() - 1)) * .5f;
            canvas.translate((w - layout.getWidth()) * .5f, h * .5f - middle);
            layout.draw(canvas);
            return bitmap;
        }
        ink.setTextAlign(Paint.Align.CENTER);
        String line = TextUtils.ellipsize(text, ink, w, TextUtils.TruncateAt.END).toString();
        canvas.drawText(line, w * .5f, h * .5f, ink);
        return bitmap;
    }
}
