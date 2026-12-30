using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace OpenAiStudioVS.Infrastructure
{
    internal static class ShortcutHelper
    {
        public static string FormatKeyGesture(ModifierKeys modifiers, Key key)
        {
            if (IsModifierOnlyKey(key))
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if ((modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                parts.Add("Ctrl");
            }
            if ((modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                parts.Add("Shift");
            }
            if ((modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
            {
                parts.Add("Alt");
            }

            parts.Add(FormatKeyName(key));
            return string.Join("+", parts.ToArray());
        }

        public static bool TryParseGesture(string gesture, out ModifierKeys modifiers, out Key key)
        {
            modifiers = ModifierKeys.None;
            key = Key.None;

            if (string.IsNullOrWhiteSpace(gesture))
            {
                return false;
            }

            string[] tokens = gesture.Trim().Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < tokens.Length - 1; i++)
            {
                string mod = tokens[i].Trim();
                if (string.Equals(mod, "Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mod, "Control", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModifierKeys.Control;
                }
                else if (string.Equals(mod, "Shift", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModifierKeys.Shift;
                }
                else if (string.Equals(mod, "Alt", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModifierKeys.Alt;
                }
                else
                {
                    return false;
                }
            }

            string keyToken = tokens[tokens.Length - 1].Trim();
            return TryParseKeyName(keyToken, out key);
        }

        public static bool Matches(KeyEventArgs e, string gesture)
        {
            if (e == null || string.IsNullOrWhiteSpace(gesture))
            {
                return false;
            }

            if (!TryParseGesture(gesture, out ModifierKeys expectedMods, out Key expectedKey))
            {
                return false;
            }

            Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
            return actualKey == expectedKey && Keyboard.Modifiers == expectedMods;
        }

        public static bool IsModifierOnlyKey(Key key)
        {
            return key == Key.None ||
                   key == Key.System ||
                   key == Key.LeftCtrl ||
                   key == Key.RightCtrl ||
                   key == Key.LeftAlt ||
                   key == Key.RightAlt ||
                   key == Key.LeftShift ||
                   key == Key.RightShift ||
                   key == Key.LWin ||
                   key == Key.RWin ||
                   key == Key.DeadCharProcessed;
        }

        private static string FormatKeyName(Key key)
        {
            switch (key)
            {
                case Key.OemComma: return ",";
                case Key.OemPeriod: return ".";
                case Key.OemQuestion: return "/";
                case Key.OemMinus: return "-";
                case Key.OemPlus: return "=";
                case Key.D0: return "0";
                case Key.D1: return "1";
                case Key.D2: return "2";
                case Key.D3: return "3";
                case Key.D4: return "4";
                case Key.D5: return "5";
                case Key.D6: return "6";
                case Key.D7: return "7";
                case Key.D8: return "8";
                case Key.D9: return "9";
                default: return key.ToString();
            }
        }

        private static bool TryParseKeyName(string token, out Key key)
        {
            key = Key.None;
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            switch (token)
            {
                case ",": key = Key.OemComma; return true;
                case ".": key = Key.OemPeriod; return true;
                case "/": key = Key.OemQuestion; return true;
                case "-": key = Key.OemMinus; return true;
                case "=": key = Key.OemPlus; return true;
                case "0": key = Key.D0; return true;
                case "1": key = Key.D1; return true;
                case "2": key = Key.D2; return true;
                case "3": key = Key.D3; return true;
                case "4": key = Key.D4; return true;
                case "5": key = Key.D5; return true;
                case "6": key = Key.D6; return true;
                case "7": key = Key.D7; return true;
                case "8": key = Key.D8; return true;
                case "9": key = Key.D9; return true;
                default:
                    return Enum.TryParse(token, true, out key) && !IsModifierOnlyKey(key);
            }
        }
    }
}
