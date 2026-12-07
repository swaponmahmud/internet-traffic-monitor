package com.cloudcoresoft.sipclient;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.format.DateFormat;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.Date;
import java.util.List;
import java.util.function.Consumer;

final class DirectoryPages {
    private static final int NAVY = Color.rgb(16, 36, 63);
    private static final int SLATE = Color.rgb(68, 88, 115);
    private static final int COBALT = Color.rgb(29, 75, 189);
    private static final int LINE = Color.rgb(219, 227, 240);
    private static final int BLUE_TINT = Color.rgb(234, 241, 255);
    private static final int RED = Color.rgb(150, 42, 56);
    private static final int RED_TINT = Color.rgb(255, 238, 241);

    private DirectoryPages() { }

    static View contacts(Activity activity, PhoneStore store, Consumer<String> useNumber, Runnable refresh) {
        LinearLayout page = column(activity);
        LinearLayout header = row(activity);
        header.addView(text(activity, "Contacts", 24, NAVY, true), weighted());
        addAction(header, action(activity, "Add contact", Color.WHITE, COBALT,
            () -> editContact(activity, store, null, refresh)), 6, 0);
        page.addView(header);

        List<PhoneStore.Contact> contacts;
        try {
            contacts = store.contacts();
        } catch (IllegalStateException error) {
            empty(page, "Saved contacts could not be read.");
            return page;
        }
        if (contacts.isEmpty()) {
            empty(page, "Save a name and number to find them here.");
            return page;
        }

        for (PhoneStore.Contact contact : contacts) {
            LinearLayout card = card(page);
            card.addView(text(activity, contact.name, 17, NAVY, true));
            card.addView(text(activity, contact.number, 14, SLATE, false));

            LinearLayout actions = row(activity);
            Button dial = action(activity, "Use number", COBALT, BLUE_TINT, () -> useNumber.accept(contact.number));
            dial.setContentDescription("Use number for " + contact.name);
            addAction(actions, dial, 0, 1.5f);
            Button edit = action(activity, "Edit", NAVY, BLUE_TINT, () -> editContact(activity, store, contact, refresh));
            edit.setContentDescription("Edit " + contact.name);
            addAction(actions, edit, 8, 1);
            Button delete = action(activity, "Delete", RED, RED_TINT,
                () -> confirmDelete(activity, store, contact, refresh));
            delete.setContentDescription("Delete " + contact.name);
            addAction(actions, delete, 8, 1);
            addBelow(card, actions, 8);
        }
        return page;
    }

    static View history(Activity activity, PhoneStore store, Consumer<String> useNumber) {
        LinearLayout page = column(activity);
        page.addView(text(activity, "Call history", 24, NAVY, true));

        List<PhoneStore.History> history;
        try {
            history = store.history();
        } catch (IllegalStateException error) {
            empty(page, "Saved calls could not be read.");
            return page;
        }
        if (history.isEmpty()) {
            empty(page, "Your incoming, outgoing, and missed calls will appear here.");
            return page;
        }

        java.text.DateFormat dateFormat = DateFormat.getMediumDateFormat(activity);
        java.text.DateFormat timeFormat = DateFormat.getTimeFormat(activity);
        for (PhoneStore.History entry : history) {
            LinearLayout card = card(page);
            LinearLayout summary = row(activity);
            String peer = entry.peer.isEmpty() ? "Unknown number" : entry.peer;
            summary.addView(text(activity, peer, 17, NAVY, true), weighted());
            boolean missed = "Missed".equals(entry.kind);
            TextView kind = text(activity, entry.kind, 12, missed ? RED : COBALT, true);
            kind.setBackground(shape(activity, missed ? RED_TINT : BLUE_TINT, 16, false));
            kind.setPadding(dp(activity, 10), dp(activity, 5), dp(activity, 10), dp(activity, 5));
            LinearLayout.LayoutParams kindParams = wrap();
            kindParams.setMarginStart(dp(activity, 10));
            summary.addView(kind, kindParams);
            card.addView(summary);

            Date occurred = new Date(entry.time);
            addBelow(card, text(activity, dateFormat.format(occurred) + " · " + timeFormat.format(occurred),
                14, SLATE, false), 5);
            if (entry.number != null && !entry.number.isEmpty()) {
                Button dial = action(activity, "Use number", COBALT, BLUE_TINT, () -> useNumber.accept(entry.number));
                dial.setContentDescription("Use number for " + peer);
                LinearLayout.LayoutParams params = wrap();
                params.topMargin = dp(activity, 8);
                card.addView(dial, params);
            }
        }
        return page;
    }

    private static void editContact(Activity activity, PhoneStore store, PhoneStore.Contact contact, Runnable refresh) {
        LinearLayout fields = column(activity);
        fields.setPadding(dp(activity, 24), dp(activity, 12), dp(activity, 24), 0);
        EditText name = field(activity, "Name", InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_WORDS, 100);
        EditText number = field(activity, "Number or SIP address",
            InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI, 256);
        if (contact != null) {
            name.setText(contact.name);
            number.setText(contact.number);
        }
        fields.addView(name);
        addBelow(fields, number, 10);

        AlertDialog dialog = new AlertDialog.Builder(activity)
            .setTitle(contact == null ? "Add contact" : "Edit contact")
            .setView(fields)
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save", null)
            .create();
        dialog.setOnShowListener(ignored -> {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
                String enteredName = name.getText().toString();
                if (enteredName.trim().isEmpty()) {
                    name.setError("Enter a contact name.");
                    name.requestFocus();
                    return;
                }
                try {
                    store.saveContact(PhoneStore.contact(contact == null ? null : contact.id,
                        enteredName, number.getText().toString()));
                } catch (IllegalArgumentException error) {
                    number.setError(error.getMessage());
                    number.requestFocus();
                    return;
                } catch (IllegalStateException error) {
                    showError(activity, error);
                    return;
                }
                dialog.dismiss();
                refresh.run();
            });
            name.requestFocus();
        });
        if (dialog.getWindow() != null)
            dialog.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE);
        dialog.show();
    }

    private static void confirmDelete(Activity activity, PhoneStore store, PhoneStore.Contact contact, Runnable refresh) {
        new AlertDialog.Builder(activity).setTitle("Delete contact?")
            .setMessage(contact.name)
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Delete", (dialog, which) -> {
                try {
                    store.removeContact(contact.id);
                } catch (IllegalStateException error) {
                    showError(activity, error);
                    return;
                }
                refresh.run();
            }).show();
    }

    private static void showError(Activity activity, IllegalStateException error) {
        new AlertDialog.Builder(activity).setTitle("Contacts")
            .setMessage(error.getMessage())
            .setPositiveButton("OK", null).show();
    }

    private static EditText field(Context context, String hint, int inputType, int maxLength) {
        EditText field = new EditText(context);
        field.setTextColor(NAVY);
        field.setHintTextColor(SLATE);
        field.setHint(hint);
        field.setInputType(inputType);
        field.setSingleLine(true);
        field.setFilters(new InputFilter[]{new InputFilter.LengthFilter(maxLength)});
        return field;
    }

    private static void empty(LinearLayout page, String message) {
        LinearLayout card = card(page);
        card.addView(text(page.getContext(), message, 15, SLATE, false));
    }

    private static LinearLayout card(LinearLayout page) {
        Context context = page.getContext();
        LinearLayout card = column(context);
        int padding = dp(context, 16);
        card.setPadding(padding, padding, padding, padding);
        card.setBackground(shape(context, Color.WHITE, 16, true));
        addBelow(page, card, 12);
        return card;
    }

    private static LinearLayout column(Context context) {
        LinearLayout layout = new LinearLayout(context);
        layout.setOrientation(LinearLayout.VERTICAL);
        layout.setLayoutParams(new LinearLayout.LayoutParams(-1, -2));
        return layout;
    }

    private static LinearLayout row(Context context) {
        LinearLayout layout = new LinearLayout(context);
        layout.setGravity(Gravity.CENTER_VERTICAL);
        layout.setLayoutParams(new LinearLayout.LayoutParams(-1, -2));
        return layout;
    }

    private static TextView text(Context context, String value, int size, int color, boolean strong) {
        TextView text = new TextView(context);
        text.setText(value);
        text.setTextSize(size);
        text.setTextColor(color);
        if (strong) text.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        return text;
    }

    private static Button action(Context context, String label, int textColor, int fill, Runnable onClick) {
        Button button = new Button(context);
        button.setText(label);
        button.setAllCaps(false);
        button.setTextColor(textColor);
        button.setTextSize(14);
        button.setMinimumHeight(dp(context, 48));
        button.setMinimumWidth(0);
        button.setPadding(dp(context, 12), 0, dp(context, 12), 0);
        button.setBackground(new RippleDrawable(ColorStateList.valueOf(0x24456CC8),
            shape(context, fill, 12, false), null));
        button.setOnClickListener(view -> onClick.run());
        return button;
    }

    private static GradientDrawable shape(Context context, int color, int radius, boolean border) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setColor(color);
        drawable.setCornerRadius(dp(context, radius));
        if (border) drawable.setStroke(dp(context, 1), LINE);
        return drawable;
    }

    private static void addBelow(LinearLayout parent, View child, int margin) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(-1, -2);
        params.topMargin = dp(parent.getContext(), margin);
        parent.addView(child, params);
    }

    private static void addAction(LinearLayout row, Button button, int margin, float weight) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(weight > 0 ? 0 : -2, -2, weight);
        params.setMarginStart(dp(row.getContext(), margin));
        row.addView(button, params);
    }

    private static LinearLayout.LayoutParams wrap() {
        return new LinearLayout.LayoutParams(-2, -2);
    }

    private static LinearLayout.LayoutParams weighted() {
        return new LinearLayout.LayoutParams(0, -2, 1);
    }

    private static int dp(Context context, int value) {
        return Math.round(value * context.getResources().getDisplayMetrics().density);
    }
}
