package com.falido34.fifa10recomp;

import android.app.Activity;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.Uri;
import android.os.Bundle;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;

public class MainActivity extends Activity {
    private static final int PICK_GAME = 4101;
    private static final String PREFS = "fifa10_settings";
    private static final String GAME_URI = "game_tree_uri";
    private TextView selectedFolder;
    private TextView status;

    private int dp(float value) { return (int)(value * getResources().getDisplayMetrics().density + 0.5f); }

    private GradientDrawable shape(int color, int stroke) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color); d.setCornerRadius(dp(16));
        if (stroke != 0) d.setStroke(dp(1), stroke);
        return d;
    }

    private TextView text(String value, int size, int color, boolean bold) {
        TextView v = new TextView(this);
        v.setText(value); v.setTextSize(size); v.setTextColor(color);
        if (bold) v.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        return v;
    }

    private Button button(String label) {
        Button b = new Button(this);
        b.setText(label); b.setAllCaps(false); b.setTextSize(15);
        b.setTextColor(Color.WHITE); b.setBackground(shape(0xFF176B91, 0));
        return b;
    }

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().getDecorView().setSystemUiVisibility(
            View.SYSTEM_UI_FLAG_FULLSCREEN | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION |
            View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY | View.SYSTEM_UI_FLAG_LAYOUT_STABLE |
            View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN);
        getWindow().setStatusBarColor(0xFF080D18);
        getWindow().setNavigationBarColor(0xFF080D18);

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(dp(24), dp(22), dp(24), dp(24));
        root.setBackgroundColor(0xFF080D18);
        scroll.addView(root);

        TextView brand = text("FIFA 10", 32, Color.WHITE, true);
        root.addView(brand);
        TextView subtitle = text("RECOMP  •  ANDROID ARM64", 12, 0xFF63C9ED, true);
        LinearLayout.LayoutParams subp = new LinearLayout.LayoutParams(-2, -2);
        subp.topMargin = dp(4); root.addView(subtitle, subp);

        TextView intro = text("Sua versão de FIFA 10, preparada para Android.", 16, 0xFFCFD8E6, false);
        LinearLayout.LayoutParams ip = new LinearLayout.LayoutParams(-1, -2);
        ip.topMargin = dp(22); root.addView(intro, ip);

        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setPadding(dp(18), dp(18), dp(18), dp(18));
        panel.setBackground(shape(0xFF121D2D, 0xFF263A52));
        LinearLayout.LayoutParams pp = new LinearLayout.LayoutParams(-1, -2);
        pp.topMargin = dp(22); root.addView(panel, pp);

        panel.addView(text("ARQUIVOS DO JOGO", 13, 0xFF63C9ED, true));
        selectedFolder = text("Nenhuma pasta selecionada", 14, 0xFFE6EDF7, false);
        LinearLayout.LayoutParams fp = new LinearLayout.LayoutParams(-1, -2);
        fp.topMargin = dp(12); panel.addView(selectedFolder, fp);
        Button choose = button("Selecionar pasta do FIFA 10");
        LinearLayout.LayoutParams cp = new LinearLayout.LayoutParams(-1, -2);
        cp.topMargin = dp(16); panel.addView(choose, cp);
        choose.setOnClickListener(v -> {
            Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE);
            i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION |
                       Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);
            startActivityForResult(i, PICK_GAME);
        });

        LinearLayout runtime = new LinearLayout(this);
        runtime.setOrientation(LinearLayout.VERTICAL);
        runtime.setPadding(dp(18), dp(18), dp(18), dp(18));
        runtime.setBackground(shape(0xFF121D2D, 0xFF263A52));
        LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(-1, -2);
        rp.topMargin = dp(16); root.addView(runtime, rp);
        runtime.addView(text("ESTADO DO PROJETO", 13, 0xFF63C9ED, true));
        status = text("Base Android criada. Integração do núcleo recompilado e renderização ainda em andamento.", 14, 0xFFE6EDF7, false);
        LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(-1, -2);
        sp.topMargin = dp(12); runtime.addView(status, sp);

        TextView footer = text("FIFA 10 Recomp • Projeto experimental", 11, 0xFF718096, false);
        footer.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams fp2 = new LinearLayout.LayoutParams(-1, -2);
        fp2.topMargin = dp(28); root.addView(footer, fp2);
        setContentView(scroll);
        restoreFolder();
    }

    private void restoreFolder() {
        String saved = getSharedPreferences(PREFS, MODE_PRIVATE).getString(GAME_URI, null);
        if (saved != null) {
            Uri uri = Uri.parse(saved);
            selectedFolder.setText("Pasta vinculada: " + uri.getLastPathSegment());
        }
    }

    @Override protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == PICK_GAME && resultCode == RESULT_OK && data != null) {
            Uri uri = data.getData();
            int flags = data.getFlags() & (Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            getContentResolver().takePersistableUriPermission(uri, flags);
            getSharedPreferences(PREFS, MODE_PRIVATE).edit().putString(GAME_URI, uri.toString()).apply();
            selectedFolder.setText("Pasta vinculada: " + uri.getLastPathSegment());
            status.setText("Pasta selecionada. O carregamento do jogo será habilitado quando o núcleo Android estiver integrado.");
        }
    }
}
