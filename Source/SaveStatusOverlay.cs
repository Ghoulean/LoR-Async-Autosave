using AsyncAutosave.Model;
using UnityEngine;

namespace AsyncAutosave
{
    internal sealed class SaveStatusOverlay : MonoBehaviour
    {
        private static SaveStatusOverlay _instance;
        private static OverlayState _state = OverlayState.Hidden;

        private LabelStyles _styles;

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
            EnsureCreated();
            _state = OverlayModel.Started(_state);
        }

        public static void OnSaveFinished(bool success, bool stillBusy)
        {
            EnsureCreated();
            _state = OverlayModel.Finished(_state, success, stillBusy, Time.unscaledTime);
        }

        private void Update()
        {
            _state = OverlayModel.Tick(_state, Time.unscaledTime);
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            OverlayView view = OverlayModel.View(_state, Time.unscaledTime);
            if (view == null)
            {
                return;
            }

            _styles = StylesFor(OverlayModel.FontSizeFor(Screen.height), _styles);
            (Rect textRect, Rect shadowRect) = OverlayModel.Layout(Screen.width, Screen.height, _styles.FontSize);

            _styles.Shadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f * view.Alpha);
            GUI.Label(shadowRect, view.Text, _styles.Shadow);
            _styles.Text.normal.textColor = new Color(view.Color.r, view.Color.g, view.Color.b, view.Alpha);
            GUI.Label(textRect, view.Text, _styles.Text);
        }

        private static LabelStyles StylesFor(int fontSize, LabelStyles cached)
        {
            if (cached != null && cached.FontSize == fontSize)
            {
                return cached;
            }

            var text = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.LowerRight,
                fontSize = fontSize,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Overflow,
            };
            return new LabelStyles(fontSize, text, new GUIStyle(text));
        }
    }
}
