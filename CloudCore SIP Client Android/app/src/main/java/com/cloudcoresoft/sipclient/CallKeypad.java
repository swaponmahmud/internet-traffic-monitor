package com.cloudcoresoft.sipclient;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.function.IntConsumer;

final class CallKeypad extends LinearLayout {
    private static final String DIGITS = "123456789*0#";
    private static final int INK = 0xFF14233A;
    private static final int BORDER = 0xFFCAD6E6;

    CallKeypad(Context context, IntConsumer onDigit) {
        super(context);
        setOrientation(VERTICAL);

        TextView title = new TextView(context);
        title.setText("Keypad");
        title.setTextColor(INK);
        title.setTextSize(15);
        title.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        addView(title);

        for (int row = 0; row < 4; row++) {
            LinearLayout keys = new LinearLayout(context);
            LayoutParams rowSize = new LayoutParams(LayoutParams.MATCH_PARENT, dp(48));
            rowSize.topMargin = dp(6);
            addView(keys, rowSize);
            for (int column = 0; column < 3; column++) {
                char digit = DIGITS.charAt(row * 3 + column);
                Button button = new Button(context);
                button.setText(String.valueOf(digit));
                button.setTextColor(INK);
                button.setTextSize(19);
                button.setMinWidth(0);
                button.setPadding(0, 0, 0, 0);
                button.setBackground(keyBackground());
                button.setOnClickListener(view -> onDigit.accept(digit));
                LayoutParams keySize = new LayoutParams(0, LayoutParams.MATCH_PARENT, 1);
                if (column != 0) keySize.setMarginStart(dp(6));
                keys.addView(button, keySize);
            }
        }
    }

    private RippleDrawable keyBackground() {
        GradientDrawable surface = new GradientDrawable();
        surface.setColor(Color.WHITE);
        surface.setCornerRadius(dp(8));
        surface.setStroke(dp(1), BORDER);
        return new RippleDrawable(ColorStateList.valueOf(0x33788CA8), surface, null);
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
