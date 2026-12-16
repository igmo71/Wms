using Android.Content;
using Android.OS;
using Android.Views;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using AccessibilityAction = Android.Views.Accessibility.Action;

namespace Wms.Mobile;

internal sealed class ExplicitKeyboardEntryHandler : EntryHandler
{
    protected override MauiAppCompatEditText CreatePlatformView() => new EntryEditText(Context)
    {
        ShowSoftInputOnFocus = false
    };

    private sealed class EntryEditText(Context context) : MauiAppCompatEditText(context)
    {
        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e?.ActionMasked != MotionEventActions.Up)
                return base.OnTouchEvent(e);

            // Android can take focus on the first tap without raising Click.
            ShowSoftInputOnFocus = true;
            try
            {
                return base.OnTouchEvent(e);
            }
            finally
            {
                ShowSoftInputOnFocus = false;
            }
        }

        public override bool PerformAccessibilityAction(AccessibilityAction action, Bundle? arguments)
        {
            if (action != AccessibilityAction.Click)
                return base.PerformAccessibilityAction(action, arguments);

            ShowSoftInputOnFocus = true;
            try
            {
                return base.PerformAccessibilityAction(action, arguments);
            }
            finally
            {
                ShowSoftInputOnFocus = false;
            }
        }
    }
}
