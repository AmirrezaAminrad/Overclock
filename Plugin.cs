using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

namespace Overclock
{
    [BepInPlugin("overclock.sandevistan.deadeye", "Overclock", "0.0.3")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        internal static ConfigEntry<KeyCode> SandiKey, DeadEyeKey, StopKey;
        internal static ConfigEntry<float> SandiScale, SandiDuration, SandiCooldown;
        internal static ConfigEntry<float> StopScale, StopDuration, StopCooldown;
        internal static ConfigEntry<float> DeadEyeScale, DeadEyeDuration, DeadEyeCooldown;
        internal static ConfigEntry<int> DeadEyeMaxMarks;
        internal static ConfigEntry<bool> Afterimages, StopFloat;
        static FieldInfo jaketLobby;

        void Awake()
        {
            I = this;
            SandiKey = Config.Bind("Sandevistan", "Key", KeyCode.X, "Press to activate and deactivate.");
            SandiScale = Config.Bind("Sandevistan", "WorldTimeScale", 0.15f, "World speed while active (player stays at full speed).");
            SandiDuration = Config.Bind("Sandevistan", "Duration", 6f, "Max charge, in real seconds. Drains while active; press the key again to stop early and keep the rest.");
            SandiCooldown = Config.Bind("Sandevistan", "Cooldown", 25f, "Real seconds to recharge from empty to full.");
            Afterimages = Config.Bind("Sandevistan", "Afterimages", true, "Leave ghost trails of your weapon.");
            StopKey = Config.Bind("TimeStop", "Key", KeyCode.C, "Press to stop time.");
            StopScale = Config.Bind("TimeStop", "WorldTimeScale", 0.01f, "World speed while stopped (0.01 = effectively frozen; lowest allowed 0.005).");
            StopDuration = Config.Bind("TimeStop", "Duration", 5f, "Real seconds.");
            StopCooldown = Config.Bind("TimeStop", "Cooldown", 30f, "Real seconds.");
            StopFloat = Config.Bind("TimeStop", "FloatInAir", true, "Hang in the air instead of falling while time is stopped.");
            DeadEyeKey = Config.Bind("DeadEye", "Key", KeyCode.Z, "Hold to slow time, left-click to mark, release to fire.");
            DeadEyeScale = Config.Bind("DeadEye", "WorldTimeScale", 0.25f, "World speed while marking.");
            DeadEyeDuration = Config.Bind("DeadEye", "Duration", 6f, "Real seconds of marking before it fires on its own.");
            DeadEyeCooldown = Config.Bind("DeadEye", "Cooldown", 10f, "Real seconds.");
            DeadEyeMaxMarks = Config.Bind("DeadEye", "MaxMarks", 6, "Shots per Dead Eye.");

            var harmony = new Harmony("overclock.sandevistan.deadeye");
            int sites = Sandevistan.Patch(harmony);
            harmony.PatchAll(typeof(Plugin).Assembly);
            // self-check: if the game updated and the transpiler found nothing, Sandevistan would silently slow the player too
            if (sites == 0) Logger.LogError("Transpiler patched 0 time call sites; Sandevistan player speed will not work.");
            else Logger.LogInfo($"Patched {sites} player/weapon time call sites.");

            SceneManager.sceneLoaded += (s, m) =>
            {
                StopAll();
                // Jaket loads after us, so resolve its lobby field once scenes start loading
                if (jaketLobby == null) jaketLobby = Type.GetType("Jaket.Net.LobbyController, Jaket")?.GetField("Lobby", BindingFlags.Public | BindingFlags.Static);
                Log($"Scene {s.name}: plugin alive={(bool)I}, Jaket guard={(jaketLobby != null)}");
            };
            gameObject.AddComponent<Sandevistan>();
            gameObject.AddComponent<DeadEye>();
            Logger.LogInfo($"Overclock loaded. Sandevistan: {SandiKey.Value}, Time Stop: {StopKey.Value}, Dead Eye: {DeadEyeKey.Value}");
        }

        void OnDestroy() => StopAll();

        internal static void StopAll()
        {
            if (!I) return;
            I.GetComponent<Sandevistan>()?.Stop();
            I.GetComponent<DeadEye>()?.Stop(fire: false);
            SlowMo.End();
        }

        internal static void Log(string msg) => I.Logger.LogInfo(msg);

        /// <summary>True when a level with a live player is running and we are not in a Jaket lobby.</summary>
        internal static bool CanUse()
        {
            if (jaketLobby != null && jaketLobby.GetValue(null) != null) return false;
            var nm = MonoSingleton<NewMovement>.Instance;
            return nm && nm.activated && !nm.dead && MonoSingleton<TimeController>.Instance
                && !MonoSingleton<OptionsManager>.Instance.paused;
        }

        internal static Texture2D vignette;
        internal static void DrawTint(Color tint, float vignetteAlpha)
        {
            if (!vignette)
            {
                vignette = new Texture2D(64, 64);
                for (int y = 0; y < 64; y++)
                    for (int x = 0; x < 64; x++)
                    {
                        float d = Vector2.Distance(new Vector2(x, y), new Vector2(31.5f, 31.5f)) / 45f;
                        vignette.SetPixel(x, y, new Color(1, 1, 1, Mathf.SmoothStep(0, 1, d)));
                    }
                vignette.Apply();
            }
            var full = new Rect(0, 0, Screen.width, Screen.height);
            var old = GUI.color;
            GUI.color = tint;
            GUI.DrawTexture(full, Texture2D.whiteTexture);
            GUI.color = new Color(tint.r * 0.3f, tint.g * 0.3f, tint.b * 0.3f, vignetteAlpha);
            GUI.DrawTexture(full, vignette);
            GUI.color = old;
        }

        internal static void DrawBar(int slot, string label, float fill, Color color)
        {
            float w = 220, h = 10, x = Screen.width / 2f - w / 2, y = Screen.height - 120 - slot * 28;
            var old = GUI.color;
            GUI.color = new Color(0, 0, 0, 0.6f);
            GUI.DrawTexture(new Rect(x - 2, y - 2, w + 4, h + 4), Texture2D.whiteTexture);
            GUI.color = color;
            GUI.DrawTexture(new Rect(x, y, w * Mathf.Clamp01(fill), h), Texture2D.whiteTexture);
            GUI.color = old;
            GUI.Label(new Rect(x, y - 18, w, 18), label);
        }
    }

    /// <summary>Single owner of the slowed world time. Drives the game's own TimeController so parries, hitstop and pause keep working.</summary>
    internal static class SlowMo
    {
        public static bool Active;
        public static float Scale = 1f;
        public static float BaseFixed = 0.02f;
        static float prevModifier = 1f;

        public static void Begin(float scale)
        {
            var tc = MonoSingleton<TimeController>.Instance;
            if (Active || !tc) return;
            Active = true;
            Scale = Mathf.Clamp(scale, 0.005f, 1f); // below this fixedDeltaTime would hit Unity's 0.0001 floor
            prevModifier = tc.timeScaleModifier;
            BaseFixed = Time.fixedDeltaTime;
            tc.timeScaleModifier = prevModifier * Scale;
            if (Time.timeScale != 0f) Time.timeScale = tc.timeScale * tc.timeScaleModifier;
            Time.fixedDeltaTime = BaseFixed * Scale; // same number of physics steps per real second = smooth slow motion
        }

        public static void End()
        {
            if (!Active) return;
            Active = false;
            Scale = 1f;
            Time.fixedDeltaTime = BaseFixed;
            var tc = MonoSingleton<TimeController>.Instance;
            if (!tc) return;
            tc.timeScaleModifier = prevModifier;
            if (Time.timeScale != 0f) Time.timeScale = tc.timeScale * tc.timeScaleModifier;
        }
    }

    // TimeController.FixedUpdate resets "allPitch" every step; lower it after that while we own time.
    [HarmonyPatch(typeof(TimeController), "FixedUpdate")]
    static class PitchPatch
    {
        static readonly AccessTools.FieldRef<TimeController, AudioMixer[]> audmix = AccessTools.FieldRefAccess<TimeController, AudioMixer[]>("audmix");

        static void Postfix(TimeController __instance)
        {
            if (!SlowMo.Active || !__instance.controlPitch || audmix(__instance) == null) return;
            foreach (var m in audmix(__instance)) m?.SetFloat("allPitch", Mathf.Sqrt(SlowMo.Scale));
        }
    }
}
