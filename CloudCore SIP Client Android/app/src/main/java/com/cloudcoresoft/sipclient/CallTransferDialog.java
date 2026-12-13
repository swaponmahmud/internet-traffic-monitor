package com.cloudcoresoft.sipclient;

import android.app.Activity;
import android.app.AlertDialog;
import android.text.InputType;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.widget.EditText;
import android.widget.FrameLayout;

final class CallTransferDialog {
    private CallTransferDialog() { }

    static void show(Activity activity, SipService service, String callId) {
        if (service == null || callId == null) return;
        EditText extension = new EditText(activity);
        extension.setHint("Extension");
        extension.setSingleLine(true);
        extension.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        extension.setImeOptions(EditorInfo.IME_ACTION_DONE);

        FrameLayout field = new FrameLayout(activity);
        int inset = Math.round(24 * activity.getResources().getDisplayMetrics().density);
        field.setPadding(inset, 0, inset, 0);
        field.addView(extension, new FrameLayout.LayoutParams(-1, -2));

        AlertDialog dialog = new AlertDialog.Builder(activity).setTitle("Transfer call").setView(field)
            .setNegativeButton("Cancel", null).setPositiveButton("Send transfer", null).create();
        dialog.setOnShowListener(ignored -> {
            Runnable submit = () -> {
                try {
                    service.transfer(callId, extension.getText().toString());
                    dialog.dismiss();
                } catch (IllegalArgumentException | IllegalStateException ex) {
                    extension.setError(ex.getMessage());
                }
            };
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> submit.run());
            extension.setOnEditorActionListener((view, action, event) -> {
                if (action != EditorInfo.IME_ACTION_DONE) return false;
                submit.run();
                return true;
            });
        });
        extension.requestFocus();
        dialog.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE
            | WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        dialog.show();
    }
}
