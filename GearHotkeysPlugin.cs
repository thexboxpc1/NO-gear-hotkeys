using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using Rewired;
using UnityEngine;

namespace GearHotkeys
{
    // Read by BepInEx's ConfigurationManager (by field name) to draw the custom
    // "click and press a key/button" control instead of a plain text box.
    internal sealed class ConfigurationManagerAttributes
    {
        public Action<ConfigEntryBase> CustomDrawer;
        public bool? HideDefaultButton;
        public int? Order;
    }

    [BepInPlugin("com.example.gearhotkeys", "Gear Hotkeys", "2.1.3")]
    public class GearHotkeysPlugin : BaseUnityPlugin
    {
        // Same limits the stock "Gear" button uses in PilotPlayerState.PlayerControls.
        private const float MinRadarAltitude = 0.2f;

        private sealed class Binding
        {
            public bool IsKeyboard;
            public int KeyId;
            public int Button;
            public string JoyGuid = "";
            public string JoyName = "";
        }

        private ConfigEntry<string> _retractCfg;
        private ConfigEntry<string> _deployCfg;
        private Binding _retract;
        private Binding _deploy;
        private ConfigEntry<string> _capturing;
        private ConfigEntry<bool> _safetyCfg;
        private bool _loggedFirstTick;
        private ConfigEntry<bool> _logPressesCfg;
        private int _joyCount = -1;
        private int _errors;

        private void Awake()
        {
            _retractCfg = Bind("Retract Gear", 2);
            _deployCfg = Bind("Deploy Gear", 1);
            _retract = Parse(_retractCfg.Value);
            _deploy = Parse(_deployCfg.Value);
            _retractCfg.SettingChanged += (s, e) => _retract = Parse(_retractCfg.Value);
            _deployCfg.SettingChanged += (s, e) => _deploy = Parse(_deployCfg.Value);
            _safetyCfg = Config.Bind("General", "Stock gear safety checks", true,
                "When on, the hotkeys follow the stock Gear button: nothing happens within 0.2 of the ground " +
                "or while the gear is still moving. Turn off to send the gear command unconditionally.");
            _logPressesCfg = Config.Bind("Diagnostics", "Log joystick presses", true,
                "Writes every joystick button press to the BepInEx log, and says whether it matches a gear binding. " +
                "Handy for checking that the game sees your buttons. Turn off once everything works.");
            Logger.LogInfo("Gear Hotkeys 2.1.3 loaded. Retract=[" + Describe(_retract) + "] Deploy=[" +
                Describe(_deploy) + "] safety checks=" + _safetyCfg.Value);
        }

        private ConfigEntry<string> Bind(string label, int order)
        {
            var attrs = new ConfigurationManagerAttributes
            {
                CustomDrawer = DrawBinding,
                HideDefaultButton = true,
                Order = order
            };
            return Config.Bind("Controls", label, "",
                new ConfigDescription(
                    "Click the box, then press a keyboard key or any button on any joystick. Esc cancels.",
                    null, new object[] { attrs }));
        }

        private void DrawBinding(ConfigEntryBase entry)
        {
            var cfg = (ConfigEntry<string>)entry;
            bool isCapturing = ReferenceEquals(_capturing, cfg);

            GUILayout.BeginHorizontal(new GUILayoutOption[0]);
            string label = isCapturing
                ? "Press a key or joystick button...  (Esc to cancel)"
                : Describe(Parse(cfg.Value));
            if (GUILayout.Button(label, new[] { GUILayout.ExpandWidth(true) }))
                _capturing = isCapturing ? null : cfg;
            if (GUILayout.Button("Clear", new[] { GUILayout.Width(55f) }))
            {
                cfg.Value = "";
                if (isCapturing) _capturing = null;
            }
            GUILayout.EndHorizontal();
        }

        private void Update()
        {
            if (GameManager.IsHeadless || !ReInput.isReady) return;

            if (!_loggedFirstTick)
            {
                _loggedFirstTick = true;
                Logger.LogInfo("Gear Hotkeys is running (Rewired ready).");
            }

            if (ReInput.controllers.Joysticks.Count != _joyCount)
            {
                _joyCount = ReInput.controllers.Joysticks.Count;
                ReportDevices();
            }
            if (_logPressesCfg.Value) LogJoystickPresses();

            if (_capturing != null)
            {
                Capture();
                return;
            }

            try
            {
                if (Down(_retract)) { Logger.LogInfo("Retract binding pressed."); SetGear(false); }
                if (Down(_deploy)) { Logger.LogInfo("Deploy binding pressed."); SetGear(true); }
            }
            catch (Exception ex)
            {
                // Without this, an exception here is easy to miss in the log.
                if (_errors++ < 5)
                    Logger.LogError("Gear hotkey failed: " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
            }
        }

        // ---- Diagnostics -------------------------------------------------------------

        private void ReportDevices()
        {
            IList<Joystick> joys = ReInput.controllers.Joysticks;
            Logger.LogInfo("Rewired sees " + joys.Count + " joystick(s):");
            for (int i = 0; i < joys.Count; i++)
                Logger.LogInfo("  [" + i + "] '" + joys[i].name + "' guid=" +
                    joys[i].deviceInstanceGuid.ToString("D") + " buttons=" + joys[i].buttonCount);
            ReportBinding("Retract", _retract);
            ReportBinding("Deploy", _deploy);
        }

        private void ReportBinding(string label, Binding b)
        {
            if (b == null) { Logger.LogInfo("  " + label + " is not bound."); return; }
            if (b.IsKeyboard) { Logger.LogInfo("  " + label + " = keyboard key id " + b.KeyId); return; }

            int found = 0;
            foreach (Joystick joy in ReInput.controllers.Joysticks)
            {
                if (!Matches(b, joy)) continue;
                found++;
                Logger.LogInfo("  " + label + " = button index " + b.Button + " -> matches '" + joy.name + "' (" +
                    joy.buttonCount + " buttons)" + (b.Button < joy.buttonCount ? "" : "  ** index out of range **"));
            }
            if (found == 0)
                Logger.LogInfo("  " + label + " = button index " + b.Button + " on '" + b.JoyName +
                    "' -> ** no connected joystick matches **");
        }

        private void LogJoystickPresses()
        {
            foreach (Joystick joy in ReInput.controllers.Joysticks)
            {
                int n = joy.buttonCount;
                for (int i = 0; i < n; i++)
                {
                    if (!joy.GetButtonDown(i)) continue;
                    string hit = "";
                    if (_retract != null && !_retract.IsKeyboard && _retract.Button == i && Matches(_retract, joy))
                        hit += "  [= Retract binding]";
                    if (_deploy != null && !_deploy.IsKeyboard && _deploy.Button == i && Matches(_deploy, joy))
                        hit += "  [= Deploy binding]";
                    Logger.LogInfo("Joystick '" + joy.name + "' button index " + i + " (shown as " + (i + 1) + ") pressed" + hit);
                }
            }
        }

        // ---- Capturing a new binding -------------------------------------------------

        private void Capture()
        {
            var keyboard = ReInput.controllers.Keyboard;
            if (keyboard != null)
            {
                ControllerPollingInfo kb = keyboard.PollForFirstButtonDown();
                if (kb.success)
                {
                    if (kb.elementIdentifierId == 27) // Escape cancels
                    {
                        _capturing = null;
                        return;
                    }
                    _capturing.Value = "K|" + kb.elementIdentifierId;
                    _capturing = null;
                    return;
                }
            }

            foreach (Joystick joy in ReInput.controllers.Joysticks)
            {
                ControllerPollingInfo info = joy.PollForFirstButtonDown();
                if (!info.success) continue;

                string guid = joy.deviceInstanceGuid == Guid.Empty
                    ? ""
                    : joy.deviceInstanceGuid.ToString("D");
                _capturing.Value = string.Concat(new object[]
                {
                    "J|", info.elementIndex, "|", guid, "|", joy.name
                });
                _capturing = null;
                return;
            }
        }

        // ---- Reading a binding -------------------------------------------------------

        private static bool Down(Binding b)
        {
            if (b == null) return false;

            if (b.IsKeyboard)
            {
                var keyboard = ReInput.controllers.Keyboard;
                return keyboard != null && keyboard.GetButtonDownById(b.KeyId);
            }

            foreach (Joystick joy in ReInput.controllers.Joysticks)
            {
                if (!Matches(b, joy)) continue;
                if (b.Button < joy.buttonCount && joy.GetButtonDown(b.Button))
                    return true;
            }
            return false;
        }

        // Prefer the device GUID; fall back to the device name for older saved bindings.
        private static bool Matches(Binding b, Joystick joy)
        {
            Guid g;
            if (b.JoyGuid.Length > 0 && Guid.TryParse(b.JoyGuid, out g) && g != Guid.Empty)
                return joy.deviceInstanceGuid == g;
            return joy.name == b.JoyName;
        }

        // Stored as "K|<keyId>" or "J|<button>|<deviceGuid>|<deviceName>".
        private static Binding Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            try
            {
                string[] p = s.Split(new[] { '|' }, 4);
                if (p[0] == "K" && p.Length >= 2)
                    return new Binding { IsKeyboard = true, KeyId = int.Parse(p[1]) };
                if (p[0] == "J" && p.Length >= 4)
                    return new Binding { Button = int.Parse(p[1]), JoyGuid = p[2], JoyName = p[3] };
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static string Describe(Binding b)
        {
            if (b == null) return "Not bound  (click, then press a key/button)";
            if (b.IsKeyboard)
            {
                string key = Enum.IsDefined(typeof(KeyboardKeyCode), b.KeyId)
                    ? ((KeyboardKeyCode)b.KeyId).ToString()
                    : "Key " + b.KeyId;
                return "Keyboard: " + key;
            }
            return b.JoyName + " - Button " + (b.Button + 1);
        }

        // ---- Gear control ------------------------------------------------------------

        // With safety checks on, this mirrors the stock Gear button: do nothing on/near the
        // ground, and only act when the gear is fully locked in the opposite position
        // (not mid-transition). Every press is logged so problems are easy to diagnose.
        private void SetGear(bool deploy)
        {
            string tag = deploy ? "[Deploy] " : "[Retract] ";

            Aircraft aircraft;
            if (!GameManager.GetLocalAircraft(out aircraft) || aircraft == null)
            {
                Logger.LogInfo(tag + "key pressed but there is no local aircraft.");
                return;
            }

            float alt = aircraft.radarAlt;
            LandingGear.GearState state = aircraft.gearState;

            if (_safetyCfg.Value)
            {
                if (!(alt > MinRadarAltitude))
                {
                    Logger.LogInfo(tag + "skipped: radar altitude " + alt + " is not above " + MinRadarAltitude + ".");
                    return;
                }

                LandingGear.GearState required = deploy
                    ? LandingGear.GearState.LockedRetracted
                    : LandingGear.GearState.LockedExtended;
                if (state != required)
                {
                    Logger.LogInfo(tag + "skipped: gear state is " + state + ", needs " + required + ".");
                    return;
                }
            }

            Logger.LogInfo(tag + "sending SetGear(" + deploy + ")  (gear state " + state + ", radar altitude " + alt + ").");
            aircraft.SetGear(deploy);
        }
    }
}
