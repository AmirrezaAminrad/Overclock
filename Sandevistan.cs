using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Overclock
{
    /// <summary>World slows to a crawl (Sandevistan) or all but stops (Time Stop) while the player's movement, timers and weapons keep real-time speed.</summary>
    public class Sandevistan : MonoBehaviour
    {
        public static bool Active;
        public static bool Frozen; // time stop: player hitscan shots hang in the air until time resumes
        static Sandevistan I;
        float timeLeft, ghostTimer;
        readonly Dictionary<Animator, AnimatorUpdateMode> unscaledAnims = new Dictionary<Animator, AnimatorUpdateMode>();
        GameObject lastWeapon;
        readonly List<Ghost> ghosts = new List<Ghost>();
        Shader ghostShader;

        class Ghost { public GameObject root; public Material mat; public List<Mesh> baked = new List<Mesh>(); public Color color; public float age; }
        const float GhostLife = 0.35f;

        class Mode
        {
            public string name;
            public ConfigEntry<KeyCode> key;
            public ConfigEntry<float> scale, duration, cooldownLength;
            public Color tint, bar;
            public float vignette, cooldown;
            public bool ghosts, freezeShots, hover, bubble;
            public bool battery; // Apogee: toggle on/off, drains a charge that refills over the cooldown, usable at any charge level
            public float charge;
            public AudioClip sound, resumeSound;
        }
        Mode[] modes;
        Mode cur;

        void Start()
        {
            modes = new[]
            {
                new Mode { name = "SANDEVISTAN", key = Plugin.SandiKey, scale = Plugin.SandiScale, duration = Plugin.SandiDuration, cooldownLength = Plugin.SandiCooldown,
                           tint = new Color(0.1f, 1f, 0.55f, 0.10f), bar = new Color(0.2f, 1f, 0.6f), vignette = 0.55f, ghosts = true, battery = true },
                new Mode { name = "TIME STOP", key = Plugin.StopKey, scale = Plugin.StopScale, duration = Plugin.StopDuration, cooldownLength = Plugin.StopCooldown,
                           tint = new Color(0.3f, 0.34f, 0.5f, 0.32f), bar = new Color(0.95f, 0.8f, 0.2f), vignette = 0.8f, ghosts = false, freezeShots = true, hover = true, bubble = true },
            };
            modes[0].charge = modes[0].duration.Value;
            modes[1].sound = LoadPcm("timestop.pcm");
            modes[1].resumeSound = Reversed(modes[1].sound);
            sfx = gameObject.AddComponent<AudioSource>(); // no mixer group, so the game's slow-mo pitch drop doesn't touch it
            sfx.playOnAwake = false;
            I = this;
            ghostShader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Color");
            if (ghostShader == null) Plugin.Log("No ghost shader found; afterimages disabled.");
            StartCoroutine(AfterPhysics());
        }

        void Update()
        {
            float dt = Time.timeScale == 0f ? 0f : Time.unscaledDeltaTime;
            foreach (var m in modes)
            {
                m.cooldown = Mathf.Max(0f, m.cooldown - dt);
                if (m.battery && !(Active && cur == m)) m.charge = Mathf.Min(m.duration.Value, m.charge + dt * m.duration.Value / m.cooldownLength.Value);
            }
            if (Active)
            {
                var nm = MonoSingleton<NewMovement>.Instance;
                if (!nm || nm.dead) Stop();
                else if ((timeLeft -= dt) <= 0f) Stop();
                else if (cur.battery && Input.GetKeyDown(cur.key.Value)) Stop();
                else
                {
                    // weapons created mid-ability (variation swaps) need their animators sped up too
                    var gc = MonoSingleton<GunControl>.Instance;
                    if (gc && gc.currentWeapon != lastWeapon) { lastWeapon = gc.currentWeapon; if (lastWeapon) UnscaleAnimators(lastWeapon.transform); }
                }
                if (Active && cur.ghosts && Plugin.Afterimages.Value && dt > 0f && (ghostTimer -= dt) <= 0f) { ghostTimer = 0.05f; Snapshot(); }
            }
            else if (!SlowMo.Active)
                foreach (var m in modes)
                    if (Input.GetKeyDown(m.key.Value) && m.cooldown <= 0f && (!m.battery || m.charge > 0.1f) && Plugin.CanUse()) { Begin(m); break; }
            // dying refreshes everything (runs after Stop() above has set the cooldown)
            var player = MonoSingleton<NewMovement>.Instance;
            if (player && player.dead) foreach (var m in modes) { m.cooldown = 0f; m.charge = m.duration.Value; }
            if (bubbleObj) UpdateBubble(dt);
            FadeGhosts(dt);
        }

        void Begin(Mode m)
        {
            SlowMo.Begin(m.scale.Value);
            if (!SlowMo.Active) return;
            Active = true;
            cur = m;
            Frozen = m.freezeShots;
            timeLeft = m.battery ? m.charge : m.duration.Value;
            ghostTimer = 0f;
            if (m.sound) sfx.PlayOneShot(m.sound);
            if (m.bubble) StartBubble(false);
            lastWeapon = null;
            // weapon draw/reload/charge is animation-driven; AnimatePhysics animators would also run on world time
            var cc = MonoSingleton<CameraController>.Instance;
            if (cc) UnscaleAnimators(cc.transform);
        }

        AudioSource sfx;

        // raw 16-bit mono 44.1 kHz PCM next to the DLL (made with: ffmpeg -i in.mp4 -ac 1 -ar 44100 -f s16le timestop.pcm)
        static AudioClip LoadPcm(string file)
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location), file);
            if (!System.IO.File.Exists(path)) { Plugin.Log("Sound not found: " + path); return null; }
            var bytes = System.IO.File.ReadAllBytes(path);
            var data = new float[bytes.Length / 2];
            for (int i = 0; i < data.Length; i++) data[i] = System.BitConverter.ToInt16(bytes, i * 2) / 32768f;
            var clip = AudioClip.Create(file, data.Length, 1, 44100, false);
            clip.SetData(data, 0);
            return clip;
        }

        static AudioClip Reversed(AudioClip clip)
        {
            if (!clip) return null;
            var data = new float[clip.samples];
            clip.GetData(data, 0);
            int end = data.Length;
            while (end > 0 && Mathf.Abs(data[end - 1]) < 0.02f) end--; // drop the quiet tail so the reversed sound starts right away
            var rev = new float[end];
            for (int i = 0; i < end; i++) rev[i] = data[end - 1 - i];
            var r = AudioClip.Create(clip.name + "_reversed", Mathf.Max(1, end), 1, clip.frequency, false);
            r.SetData(rev, 0);
            return r;
        }

        void UnscaleAnimators(Transform root)
        {
            foreach (var a in root.GetComponentsInChildren<Animator>(true))
                if (a.updateMode != AnimatorUpdateMode.UnscaledTime && !unscaledAnims.ContainsKey(a))
                {
                    unscaledAnims[a] = a.updateMode;
                    a.updateMode = AnimatorUpdateMode.UnscaledTime;
                }
        }

        public void Stop()
        {
            if (!Active) return;
            Active = false;
            EndBubble();
            if (Plugin.CanUse()) // not on death or scene change
            {
                if (cur.bubble) StartBubble(true);
                if (cur.resumeSound) sfx.PlayOneShot(cur.resumeSound);
            }
            Unboost();
            if (cur.battery) cur.charge = Mathf.Clamp(timeLeft, 0f, cur.duration.Value);
            else cur.cooldown = cur.cooldownLength.Value;
            foreach (var kv in unscaledAnims) if (kv.Key) kv.Key.updateMode = kv.Value;
            unscaledAnims.Clear();
            SlowMo.End();
            ReleaseShots();
        }

        // ---------- time stop: frozen shots ----------

        static readonly List<(RevolverBeam beam, GameObject bullet)> frozenShots = new List<(RevolverBeam, GameObject)>();
        static readonly MethodInfo beamStart = AccessTools.Method(typeof(RevolverBeam), "Start");
        Material bulletMat, railMat;

        static void ReleaseShots()
        {
            Frozen = false;
            foreach (var (beam, bullet) in frozenShots)
            {
                if (beam && bullet)
                {
                    // fire from where the bullet hangs, like thrown knives resuming flight
                    beam.transform.position = bullet.transform.position;
                    beam.alternateStartPoint = bullet.transform.position;
                }
                if (bullet) Destroy(bullet);
                if (!beam) continue;
                beam.gameObject.SetActive(true);
                try { beamStart.Invoke(beam, null); }
                catch (System.Exception e) { Plugin.Log("Frozen shot failed: " + e.InnerException?.Message); }
            }
            frozenShots.Clear();
        }

        GameObject MakeBullet(Vector3 pos, Vector3 dir, bool rail)
        {
            var b = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            b.name = "OverclockFrozenShot";
            DestroyImmediate(b.GetComponent<Collider>()); // must not block anything while hanging
            b.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(dir) * Quaternion.Euler(90f, 0f, 0f));
            b.transform.localScale = rail ? new Vector3(0.12f, 0.35f, 0.12f) : new Vector3(0.05f, 0.18f, 0.05f);
            var r = b.GetComponent<MeshRenderer>();
            r.shadowCastingMode = ShadowCastingMode.Off;
            if (ghostShader != null)
            {
                if (!bulletMat) { bulletMat = new Material(ghostShader) { color = new Color(1f, 0.85f, 0.4f) }; railMat = new Material(ghostShader) { color = new Color(0.4f, 0.9f, 1f) }; }
                r.sharedMaterial = rail ? railMat : bulletMat;
            }
            return b;
        }

        [HarmonyPatch(typeof(RevolverBeam), "Start")]
        static class FreezeShotPatch
        {
            static bool Prefix(RevolverBeam __instance)
            {
                if (!Frozen || !I || __instance.fake || (__instance.beamType != BeamType.Revolver && __instance.beamType != BeamType.Railgun)) return true;
                var t = __instance.transform;
                float dist = Random.Range(1.8f, 3f);
                if (Physics.Raycast(t.position, t.forward, out var hit, dist, LayerMaskDefaults.Get(LMD.EnemiesAndEnvironment), QueryTriggerInteraction.Ignore))
                    dist = Mathf.Max(0.3f, hit.distance * 0.6f);
                frozenShots.Add((__instance, I.MakeBullet(t.position + t.forward * dist, t.forward, __instance.beamType == BeamType.Railgun)));
                __instance.gameObject.SetActive(false); // Start won't rerun; ReleaseShots invokes it by hand
                return false;
            }
        }

        void OnGUI()
        {
            if (modes == null) return;
            if (Active)
            {
                if (bubbleObj)
                {
                    // inside the bubble: purple -> green -> yellow, white flash as it collapses
                    float t = bubbleAge / BubbleEnd;
                    var c = Color.HSVToRGB(Mathf.Lerp(0.8f, 0.14f, t), 0.7f, 1f);
                    Plugin.DrawTint(new Color(c.r, c.g, c.b, 0.28f), cur.vignette * 0.5f);
                    float flash = Mathf.Clamp01(1f - Mathf.Abs(bubbleAge - BubbleShrink) / 0.25f);
                    if (flash > 0f) Plugin.DrawTint(new Color(1f, 1f, 1f, 0.35f * flash), 0f);
                }
                else Plugin.DrawTint(cur.tint, cur.vignette);
                Plugin.DrawBar(0, $"{cur.name}  {Mathf.CeilToInt(timeLeft)}", timeLeft / cur.duration.Value, cur.bar);
            }
            else if (bubbleObj && bubbleResume)
            {
                // grey drains away as the shockwave passes, with a flash on the first frames
                float t = bubbleAge / ResumeEnd;
                Plugin.DrawTint(new Color(cur.tint.r, cur.tint.g, cur.tint.b, cur.tint.a * (1f - t)), cur.vignette * (1f - t));
                if (t < 0.3f) Plugin.DrawTint(new Color(1f, 1f, 1f, 0.4f * (1f - t / 0.3f)), 0f);
            }
            if (!MonoSingleton<NewMovement>.Instance) return;
            int slot = 2;
            foreach (var m in modes)
                if (m.battery ? !(Active && cur == m) && m.charge < m.duration.Value : m.cooldown > 0f)
                    Plugin.DrawBar(slot++, m.name.ToLower() + (m.battery ? " charging" : " cooling"),
                        m.battery ? m.charge / m.duration.Value : 1f - m.cooldown / m.cooldownLength.Value, m.bar * 0.5f);
        }

        // ---------- Apogee perks ----------
        // +20% headshot damage, 20% crit chance for +20% damage; kills add 10% of max duration and 22% stamina.

        static bool Apogee => Active && I && I.cur != null && I.cur.battery;

        [HarmonyPatch(typeof(EnemyIdentifier), nameof(EnemyIdentifier.DeliverDamage))]
        static class ApogeeDamagePatch
        {
            static void Prefix(ref float multiplier, ref float critMultiplier)
            {
                if (!Apogee) return;
                critMultiplier *= 1.2f;
                if (Random.value < 0.2f) multiplier *= 1.2f;
            }
        }

        [HarmonyPatch(typeof(EnemyIdentifier), nameof(EnemyIdentifier.Death))]
        static class ApogeeKillPatch
        {
            static void Prefix(EnemyIdentifier __instance, out bool __state) => __state = __instance.dead;

            static void Postfix(EnemyIdentifier __instance, bool __state)
            {
                if (__state || !__instance.dead || !Apogee) return;
                I.timeLeft += 0.1f * I.cur.duration.Value; // not capped: chaining kills keeps it going
                var nm = MonoSingleton<NewMovement>.Instance;
                if (nm) nm.boostCharge = Mathf.Min(300f, nm.boostCharge + 66f); // 22% of the 300 dash meter
            }
        }

        // ---------- time stop: bubble ----------
        // A sphere grows from the player and inverts everything inside it, then shrinks away leaving the world grey.
        // Drawn with blend OneMinusDstColor/Zero and ZTest Greater: only scene pixels closer than the sphere shell get inverted.

        // Resume: an inverted shell races outward. A second, smaller sphere inside inverts again, so only the ring between them is inverted.
        const float BubbleGrow = 0.9f, BubbleShrink = 1.25f, BubbleEnd = 1.7f, BubbleRadius = 90f;
        const float ResumeEnd = 0.6f, ResumeShell = 5f;
        GameObject bubbleObj;
        Transform bubbleInner;
        Material bubbleMat;
        float bubbleAge;
        bool bubbleResume;

        void StartBubble(bool resume)
        {
            var cc = MonoSingleton<CameraController>.Instance;
            if (!cc) return;
            if (!bubbleMat)
            {
                var sh = Shader.Find("Hidden/Internal-Colored");
                if (sh == null) { Plugin.Log("Hidden/Internal-Colored missing; time stop bubble disabled."); return; }
                bubbleMat = new Material(sh) { color = Color.white, renderQueue = 3500 };
                bubbleMat.SetInt("_SrcBlend", (int)BlendMode.OneMinusDstColor);
                bubbleMat.SetInt("_DstBlend", (int)BlendMode.Zero);
                bubbleMat.SetInt("_Cull", (int)CullMode.Off);
                bubbleMat.SetInt("_ZWrite", 0);
                bubbleMat.SetInt("_ZTest", (int)CompareFunction.Greater);
            }
            EndBubble();
            bubbleObj = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            bubbleObj.name = "OverclockTimeStopBubble";
            DestroyImmediate(bubbleObj.GetComponent<Collider>());
            bubbleObj.transform.position = cc.transform.position;
            bubbleObj.transform.localScale = Vector3.zero;
            var r = bubbleObj.GetComponent<MeshRenderer>();
            r.sharedMaterial = bubbleMat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            bubbleAge = 0f;
            bubbleResume = resume;
            bubbleInner = null;
            if (resume)
            {
                var inner = Instantiate(bubbleObj, bubbleObj.transform);
                inner.transform.localPosition = Vector3.zero;
                inner.transform.localScale = Vector3.zero;
                bubbleInner = inner.transform;
            }
        }

        void UpdateBubble(float dt)
        {
            bubbleAge += dt;
            if (bubbleResume)
            {
                if (bubbleAge >= ResumeEnd) { EndBubble(); return; }
                float outer = BubbleRadius * (1f - Mathf.Pow(1f - bubbleAge / ResumeEnd, 2f)); // ease out
                bubbleObj.transform.localScale = Vector3.one * (2f * outer);
                bubbleInner.localScale = Vector3.one * (outer > ResumeShell ? (outer - ResumeShell) / outer : 0f); // relative to parent
                return;
            }
            if (bubbleAge >= BubbleEnd) { EndBubble(); return; }
            float rad = bubbleAge < BubbleGrow ? 1f - Mathf.Pow(1f - bubbleAge / BubbleGrow, 3f) // ease out
                      : bubbleAge < BubbleShrink ? 1f
                      : 1f - Mathf.Pow((bubbleAge - BubbleShrink) / (BubbleEnd - BubbleShrink), 2f); // ease in
            bubbleObj.transform.localScale = Vector3.one * (2f * BubbleRadius * rad); // primitive sphere has diameter 1
        }

        void EndBubble()
        {
            if (bubbleObj) Destroy(bubbleObj);
            bubbleObj = null;
        }

        // ---------- afterimages ----------

        void Snapshot()
        {
            var gc = MonoSingleton<GunControl>.Instance;
            var cc = MonoSingleton<CameraController>.Instance;
            if (ghostShader == null || !gc || !cc || !gc.currentWeapon) return;
            var first = gc.currentWeapon.GetComponentInChildren<Renderer>();
            if (!first) return;
            int layer = first.gameObject.layer; // viewmodel layer, drawn by the HUD camera

            var g = new Ghost { root = new GameObject("OverclockGhost"), mat = new Material(ghostShader) };
            g.color = Color.HSVToRGB(0.33f + 0.27f * Mathf.PingPong(Time.unscaledTime * 1.5f, 1f), 0.85f, 1f);
            g.mat.color = new Color(g.color.r, g.color.g, g.color.b, 0.45f);
            foreach (var r in cc.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || r.gameObject.layer != layer) continue;
                Mesh mesh;
                Vector3 scale;
                if (r is SkinnedMeshRenderer smr)
                {
                    mesh = new Mesh();
                    smr.BakeMesh(mesh); // baked verts already include the bone/transform scale
                    g.baked.Add(mesh);
                    scale = Vector3.one;
                }
                else if (r is MeshRenderer && r.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh)
                {
                    mesh = mf.sharedMesh;
                    scale = r.transform.lossyScale;
                }
                else continue;
                var part = new GameObject("part") { layer = layer };
                part.transform.SetParent(g.root.transform, false);
                part.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation);
                part.transform.localScale = scale;
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = part.AddComponent<MeshRenderer>();
                mr.sharedMaterials = Enumerable.Repeat(g.mat, Mathf.Max(1, mesh.subMeshCount)).ToArray();
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            if (g.root.transform.childCount == 0) { Kill(g); return; }
            ghosts.Add(g);
        }

        void FadeGhosts(float dt)
        {
            for (int i = ghosts.Count - 1; i >= 0; i--)
            {
                var g = ghosts[i];
                g.age += dt;
                if (g.age >= GhostLife || !g.root) { Kill(g); ghosts.RemoveAt(i); continue; }
                g.mat.color = new Color(g.color.r, g.color.g, g.color.b, 0.45f * (1f - g.age / GhostLife));
            }
        }

        static void Kill(Ghost g)
        {
            if (g.root) Destroy(g.root);
            if (g.mat) Destroy(g.mat);
            foreach (var m in g.baked) if (m) Destroy(m);
        }

        // ---------- full-speed player physics ----------
        // Before each physics step the player's velocity is multiplied by k = 1/scale, and divided back right after,
        // so game code only ever sees the true velocity but the body travels at real-time speed.

        static float applied = 1f;
        static Rigidbody boosted;

        IEnumerator AfterPhysics()
        {
            var wait = new WaitForFixedUpdate();
            while (true) { yield return wait; Unboost(); }
        }

        static void Unboost()
        {
            if (applied != 1f && boosted) boosted.velocity /= applied;
            applied = 1f;
            boosted = null;
        }

        [HarmonyPatch(typeof(NewMovement), "FixedUpdate")]
        static class BoostPatch
        {
            static void Postfix(NewMovement __instance)
            {
                Unboost();
                var rb = __instance.rb;
                if (!Active || !rb || rb.isKinematic) return;
                float k = 1f / SlowMo.Scale;
                bool hover = I && I.cur != null && I.cur.hover && Plugin.StopFloat.Value;
                if (hover)
                {
                    var v = rb.velocity;
                    v.y *= 0.94f; // ease vertical motion to a stop so you hang in the air; jumps/slams still work briefly
                    rb.velocity = v;
                }
                rb.velocity *= k;
                // hover: cancel gravity entirely; otherwise scale it so falling happens at real-time speed
                if (rb.useGravity) rb.AddForce(hover ? -Physics.gravity : Physics.gravity * (k * k - 1f), ForceMode.Acceleration);
                applied = k;
                boosted = rb;
            }
        }

        // ---------- real-time timers for player + weapon code ----------

        static readonly MethodInfo deltaGetter = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
        static readonly MethodInfo fixedGetter = AccessTools.PropertyGetter(typeof(Time), nameof(Time.fixedDeltaTime));
        static readonly MethodInfo addForce1 = AccessTools.Method(typeof(Rigidbody), nameof(Rigidbody.AddForce), new[] { typeof(Vector3) });
        static readonly MethodInfo addForce2 = AccessTools.Method(typeof(Rigidbody), nameof(Rigidbody.AddForce), new[] { typeof(Vector3), typeof(ForceMode) });
        static int sites;

        static readonly string[] playerTypes =
            { "NewMovement", "GunControl", "Revolver", "Shotgun", "Nailgun", "RocketLauncher", "Railcannon", "Punch", "FistControl", "WeaponCharges", "HookArm", "WalkingBob" };

        internal static int Patch(Harmony harmony)
        {
            var tr = new HarmonyMethod(typeof(Sandevistan), nameof(Transpiler));
            foreach (var name in playerTypes)
            {
                var t = AccessTools.TypeByName(name);
                if (t == null) { Plugin.Log("Type not found, skipped: " + name); continue; }
                int before = sites;
                foreach (var m in AccessTools.GetDeclaredMethods(t))
                {
                    if (m.IsAbstract || m.IsGenericMethodDefinition || m.GetMethodBody() == null) continue;
                    List<object> operands;
                    try { operands = PatchProcessor.ReadMethodBody(m).Select(p => p.Value).ToList(); } catch { continue; }
                    if (!operands.Any(o => Equals(o, deltaGetter) || Equals(o, fixedGetter) || (t == typeof(NewMovement) && (Equals(o, addForce1) || Equals(o, addForce2)))))
                        continue;
                    harmony.Patch(m, transpiler: tr);
                }
                Plugin.Log($"{name}: {sites - before} sites");
            }
            return sites;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            bool isPlayer = original.DeclaringType == typeof(NewMovement);
            foreach (var c in instructions)
            {
                if (c.Calls(deltaGetter)) { c.operand = AccessTools.PropertyGetter(typeof(PlayerTime), nameof(PlayerTime.Delta)); sites++; }
                else if (c.Calls(fixedGetter)) { c.operand = AccessTools.PropertyGetter(typeof(PlayerTime), nameof(PlayerTime.FixedDelta)); sites++; }
                else if (isPlayer && c.Calls(addForce1)) { c.opcode = System.Reflection.Emit.OpCodes.Call; c.operand = AccessTools.Method(typeof(PlayerTime), nameof(PlayerTime.AddForce)); sites++; }
                else if (isPlayer && c.Calls(addForce2)) { c.opcode = System.Reflection.Emit.OpCodes.Call; c.operand = AccessTools.Method(typeof(PlayerTime), nameof(PlayerTime.AddForceMode)); sites++; }
                yield return c;
            }
        }
    }

    public static class PlayerTime
    {
        public static float Delta =>
            !Sandevistan.Active ? Time.deltaTime
            : Time.inFixedTimeStep ? SlowMo.BaseFixed
            : Time.timeScale == 0f ? 0f
            : Mathf.Min(Time.unscaledDeltaTime, Time.maximumDeltaTime);

        public static float FixedDelta => Sandevistan.Active ? SlowMo.BaseFixed : Time.fixedDeltaTime;

        public static void AddForce(Rigidbody rb, Vector3 force) => AddForceMode(rb, force, ForceMode.Force);

        // Forces act on the boosted velocity over a scaled step, so they need k² (Force/Acceleration) or k (Impulse/VelocityChange).
        public static void AddForceMode(Rigidbody rb, Vector3 force, ForceMode mode)
        {
            float k = Sandevistan.Active ? 1f / SlowMo.Scale : 1f;
            rb.AddForce(force * (mode == ForceMode.Force || mode == ForceMode.Acceleration ? k * k : k), mode);
        }
    }
}
