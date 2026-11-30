using UnityEngine;

namespace AsyncAutosave.Model
{
    internal static class OverlayModel
    {
        private const string InProgressText = "Save in progress...";
        private const string CompleteText = "Save complete";
        private const string FailedText = "Save failed! See Player.log for more information";

        private const float CompleteSeconds = 2f;
        private const float FailedSeconds = 8f;
        private const float FadeSeconds = 0.5f;

        public static OverlayState Started(OverlayState state)
        {
            return state with { Phase = OverlayPhase.InProgress };
        }

        public static OverlayState Finished(OverlayState state, bool success, bool stillBusy, float now)
        {
            if (success && stillBusy)
            {
                return state with { Phase = OverlayPhase.InProgress };
            }
            return success
                ? new OverlayState(OverlayPhase.Complete, now + CompleteSeconds)
                : new OverlayState(OverlayPhase.Failed, now + FailedSeconds);
        }

        public static OverlayState Tick(OverlayState state, float now)
        {
            bool expires = state.Phase == OverlayPhase.Complete || state.Phase == OverlayPhase.Failed;
            return expires && now >= state.HideAt ? OverlayState.Hidden : state;
        }

        public static OverlayView View(OverlayState state, float now)
        {
            float fade = Mathf.Clamp01((state.HideAt - now) / FadeSeconds);
            switch (state.Phase)
            {
                case OverlayPhase.InProgress: return new OverlayView(InProgressText, Color.white, 1f);
                case OverlayPhase.Complete: return new OverlayView(CompleteText, new Color(0.75f, 1f, 0.75f), fade);
                case OverlayPhase.Failed: return new OverlayView(FailedText, new Color(1f, 0.45f, 0.4f), fade);
                default: return null;
            }
        }

        public static int FontSizeFor(int screenHeight)
        {
            return Mathf.Max(14, screenHeight / 38);
        }

        public static (Rect Text, Rect Shadow) Layout(int screenWidth, int screenHeight, int fontSize)
        {
            float margin = Mathf.Max(12f, screenHeight / 60f);
            float shadow = Mathf.Max(1f, fontSize / 12f);
            var text = new Rect(margin, margin, screenWidth - 2 * margin, screenHeight - 2 * margin);
            return (text, new Rect(text.x + shadow, text.y + shadow, text.width, text.height));
        }
    }
}
