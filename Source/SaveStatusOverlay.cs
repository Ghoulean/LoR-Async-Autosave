using UnityEngine;

namespace AsyncAutosave
{
    /// <summary>
    /// Draws the save status in the bottom-right corner and pumps the writer's main-thread completion queue.
    /// </summary>
    internal sealed class SaveStatusOverlay : MonoBehaviour
    {
        private const string InProgressText = "Save in progress...";
        private const string CompleteText = "Save complete";
        private const string FailedText = "Save failed! See Player.log for more information";

        private const float CompleteSeconds = 2f;
        private const float FailedSeconds = 8f;
        private const float FadeSeconds = 0.5f;

        private enum State { Hidden, InProgress, Complete, Failed }

        private static SaveStatusOverlay _instance;

        private State _state = State.Hidden;
        private float _hideAt;
        private GUIStyle _style;
        private GUIStyle _shadowStyle;
        private int _styleFontSize;

        public static void EnsureCreated()
        {
            if (_instance != null)
            {
                return;
            }

            var go = new GameObject("AsyncAutosaveOverlay");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            _instance = go.AddComponent<SaveStatusOverlay>();
            _instance.useGUILayout = false;
        }

        public static void OnSaveStarted()
        {
            if (_instance == null)
            {
                return;
            }

            _instance._state = State.InProgress;
        }

        /// <param name="stillBusy">Another save is queued or running</param>
        public static void OnSaveFinished(bool success, bool stillBusy)
        {
            if (_instance == null)
            {
                return;
            }

            if (stillBusy && success)
            {
                _instance._state = State.InProgress;
                return;
            }
            _instance._state = success ? State.Complete : State.Failed;
            _instance._hideAt = Time.unscaledTime + (success ? CompleteSeconds : FailedSeconds);
        }

        private void Update()
        {
            SaveWriter.DrainMainThreadQueue();
            if ((_state == State.Complete || _state == State.Failed) && Time.unscaledTime >= _hideAt)
            {
                _state = State.Hidden;
            }
        }

        private void OnGUI()
        {
            if (_state == State.Hidden || Event.current.type != EventType.Repaint)
            {
                return;
            }

            string text;
            Color color;
            switch (_state)
            {
                case State.InProgress: text = InProgressText; color = Color.white; break;
                case State.Complete: text = CompleteText; color = new Color(0.75f, 1f, 0.75f); break;
                default: text = FailedText; color = new Color(1f, 0.45f, 0.4f); break;
            }

            float alpha = 1f;
            if (_state != State.InProgress)
            {
                alpha = Mathf.Clamp01((_hideAt - Time.unscaledTime) / FadeSeconds);
            }

            EnsureStyles();
            float margin = Mathf.Max(12f, Screen.height / 60f);
            var rect = new Rect(margin, margin, Screen.width - 2 * margin, Screen.height - 2 * margin);
            float shadow = Mathf.Max(1f, _styleFontSize / 12f);

            _shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.8f * alpha);
            GUI.Label(new Rect(rect.x + shadow, rect.y + shadow, rect.width, rect.height), text, _shadowStyle);
            _style.normal.textColor = new Color(color.r, color.g, color.b, alpha);
            GUI.Label(rect, text, _style);
        }

        private void EnsureStyles()
        {
            int fontSize = Mathf.Max(14, Screen.height / 38);
            if (_style != null && fontSize == _styleFontSize)
            {
                return;
            }

            _styleFontSize = fontSize;
            _style = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.LowerRight,
                fontSize = fontSize,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Overflow,
            };
            _shadowStyle = new GUIStyle(_style);
        }
    }
}
