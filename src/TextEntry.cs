using System;
using System.Text;
using MelonLoader;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Keyboard text entry for the game's text fields (card text search,
    /// deck / player name, friend ID, ATK range in the card filter).
    ///
    /// The game's own field is never focused: a focused Unity InputField
    /// would take every key the mod also reads (Space, arrows, Enter).
    /// Instead the typed characters are collected here, echoed through the
    /// screen reader, and written to the field on Enter the way a finished
    /// edit would: text (fires onValueChanged) then onEndEdit. The game's
    /// own callbacks (YgomWrapInputField, SearchSettingViewController
    /// .onTextSet, ...) run from those events.
    /// </summary>
    public sealed class TextEntry
    {
        private InputField _field;
        private readonly StringBuilder _buffer = new();
        private string _label;

        /// <summary>True while a field is being edited.</summary>
        public bool IsActive => _field != null;

        /// <summary>
        /// Finds the text field a list item stands for: the item itself, or
        /// a field below it (the search box is a wrapper around its field).
        /// Null when the item has no active, editable field.
        /// </summary>
        public static InputField FindField(GameObject go)
        {
            if (go == null) return null;
            try
            {
                var field = go.GetComponent<InputField>()
                    ?? go.GetComponentInChildren<InputField>(false);
                if (field == null || !field.gameObject.activeInHierarchy) return null;
                if (!field.interactable || field.readOnly) return null;
                return field;
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[TextEntry] FindField error: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Releases Unity's EventSystem focus from whichever InputField is
        /// currently selected (such as SearchSettingViewController's auto-focused
        /// search box) without firing onEndEdit / onSubmit / YgomWrapInputField
        /// callbacks. Without this, Unity's focused InputField intercepts the
        /// user's Enter press before DialogHandler starts TextEntry, appends
        /// '\n', and submits an empty search that immediately closes the dialog.
        /// </summary>
        public static bool DefocusActiveField()
        {
            try
            {
                var es = EventSystem.current;
                var selectedGo = es?.currentSelectedGameObject;
                if (selectedGo == null) return false;

                var field = selectedGo.GetComponent<InputField>()
                    ?? selectedGo.GetComponentInChildren<InputField>(false)
                    ?? selectedGo.GetComponentInParent<InputField>();
                if (field == null) return false;

                return DefocusSilently(field);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TextEntry",
                    $"DefocusActiveField error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Silently defocuses a specific InputField without firing onEndEdit,
        /// onSubmit, or YgomWrapInputField.EndEditCallback.
        /// </summary>
        public static bool DefocusSilently(InputField field)
        {
            if (field == null) return false;
            try
            {
                var es = EventSystem.current;
                var selectedGo = es?.currentSelectedGameObject;
                bool selected = selectedGo != null
                    && (selectedGo == field.gameObject
                        || selectedGo.transform.IsChildOf(field.transform)
                        || field.transform.IsChildOf(selectedGo.transform));

                if (!field.isFocused && !selected) return false;

                var savedEndEdit = field.onEndEdit;
                var savedSubmit = field.onSubmit;
                var wrap = field.GetComponentInParent<Il2CppYgomSystem.UI.YgomWrapInputField>();
                var savedWrapEnd = wrap?.EndEditCallback;

                try
                {
                    field.onEndEdit = new InputField.EndEditEvent();
                    field.onSubmit = new InputField.SubmitEvent();
                    if (wrap != null) wrap.EndEditCallback = null;

                    field.DeactivateInputField();
                    if (selected && es != null)
                        es.SetSelectedGameObject(null);
                }
                finally
                {
                    field.onEndEdit = savedEndEdit;
                    field.onSubmit = savedSubmit;
                    if (wrap != null) wrap.EndEditCallback = savedWrapEnd;
                }

                // Clear any stray newline left by an earlier focus event.
                string text = field.text;
                if (!string.IsNullOrEmpty(text) && string.IsNullOrWhiteSpace(text)
                    && (text.Contains("\n") || text.Contains("\r")))
                {
                    field.text = "";
                }

                DebugLogger.Log(LogCategory.Handler, "TextEntry",
                    $"Defocused auto-focused field '{field.gameObject.name}'");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TextEntry",
                    $"DefocusSilently error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Starts editing <paramref name="field"/>, starting from its current
        /// text. <paramref name="label"/> names the field in the prompt.
        /// </summary>
        public void Begin(InputField field, string label)
        {
            if (field == null) return;
            DefocusSilently(field);
            _field = field;
            _label = label;
            _buffer.Clear();
            string current = (field.text ?? "").Replace("\r", "").Replace("\n", "");
            _buffer.Append(current);
            ScreenReader.Say(current.Length > 0
                ? Loc.Get("text_entry_start_value", label, current)
                : Loc.Get("text_entry_start", label));
            DebugLogger.Log(LogCategory.Handler, "TextEntry", $"Editing '{label}' ({field.gameObject.name}), text='{current}'");
        }

        /// <summary>
        /// Handles this frame's keys while editing. Returns the result of
        /// the edit once it ends (Committed / Cancelled), otherwise Editing.
        /// Call only while <see cref="IsActive"/>.
        /// </summary>
        public TextEntryResult Update()
        {
            if (_field == null) return TextEntryResult.Cancelled;
            if (!LabelExtractor.IsAlive(_field.gameObject))
            {
                End();
                return TextEntryResult.Cancelled;
            }
            if (_field.isFocused)
                DefocusSilently(_field);

            if (InputManager.TryConsumeKeyDown(KeyCode.Escape))
            {
                End();
                ScreenReader.Say(Loc.Get("text_entry_cancelled"));
                return TextEntryResult.Cancelled;
            }
            if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter))
            {
                Commit();
                return TextEntryResult.Committed;
            }

            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && InputManager.TryConsumeKeyDown(KeyCode.V))
            {
                Paste();
                return TextEntryResult.Editing;
            }

            // Read back what was typed so far.
            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.UpArrow)
                || InputManager.TryConsumeKeyDownOrRepeat(KeyCode.DownArrow)
                || InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                ScreenReader.Say(_buffer.Length > 0 ? _buffer.ToString() : Loc.Get("text_entry_empty"));
                return TextEntryResult.Editing;
            }

            // Keys that would otherwise reach other handlers this frame.
            InputManager.ConsumeKey(KeyCode.Space);
            InputManager.ConsumeKey(KeyCode.Backspace);
            InputManager.ConsumeKey(KeyCode.LeftArrow);
            InputManager.ConsumeKey(KeyCode.RightArrow);

            string typed = Input.inputString;
            if (string.IsNullOrEmpty(typed) || ctrl) return TextEntryResult.Editing;
            foreach (char c in typed)
            {
                if (c == '\b')
                {
                    if (_buffer.Length == 0) continue;
                    char removed = _buffer[_buffer.Length - 1];
                    _buffer.Length--;
                    ScreenReader.Say(Loc.Get("text_entry_deleted", CharName(removed)));
                }
                else if (c == '\n' || c == '\r')
                {
                    // Enter is handled above through the key itself.
                }
                else if (!char.IsControl(c))
                {
                    if (_field.characterLimit > 0 && _buffer.Length >= _field.characterLimit)
                    {
                        ScreenReader.Say(Loc.Get("text_entry_full"));
                        continue;
                    }
                    _buffer.Append(c);
                    ScreenReader.Say(CharName(c));
                }
            }
            return TextEntryResult.Editing;
        }

        /// <summary>Stops editing without changing the field.</summary>
        public void End()
        {
            _field = null;
            _buffer.Clear();
        }

        private void Paste()
        {
            string clip = GUIUtility.systemCopyBuffer;
            if (string.IsNullOrEmpty(clip)) return;
            clip = clip.Replace("\r", "").Replace("\n", " ");
            if (_field.characterLimit > 0)
                clip = clip.Substring(0, Math.Min(clip.Length, Math.Max(0, _field.characterLimit - _buffer.Length)));
            _buffer.Append(clip);
            ScreenReader.Say(clip);
        }

        private void Commit()
        {
            string value = _buffer.ToString();
            var field = _field;
            End();
            try
            {
                field.text = value;
                field.onEndEdit?.Invoke(value);
                DebugLogger.Log(LogCategory.Handler, "TextEntry", $"Committed '{value}' to {field.gameObject.name}");
                ScreenReader.Say(value.Length > 0
                    ? Loc.Get("text_entry_done", value)
                    : Loc.Get("text_entry_done_empty"));
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[TextEntry] Commit error: {ex.Message}");
                ScreenReader.Say(Loc.Get("text_entry_failed"));
            }
        }

        private static string CharName(char c)
        {
            if (c == ' ') return Loc.Get("text_entry_space");
            return c.ToString();
        }
    }

    /// <summary>State of a <see cref="TextEntry"/> after a frame.</summary>
    public enum TextEntryResult
    {
        /// <summary>Still editing.</summary>
        Editing,
        /// <summary>Enter: the text was written to the field.</summary>
        Committed,
        /// <summary>Escape (or the field went away): nothing changed.</summary>
        Cancelled,
    }
}
