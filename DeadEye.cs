using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Overclock
{
    /// <summary>Hold to slow time, left-click enemies to mark them, release to fire one revolver shot per mark.</summary>
    public class DeadEye : MonoBehaviour
    {
        public static bool Active;

        struct Mark
        {
            public Transform t;
            public Vector3 local;
            public EnemyIdentifier eid;
            public bool crit; // marked on a critical spot (head)
            public bool Valid => t && eid && !eid.dead;
            public Vector3 World => t.TransformPoint(local);
        }

        // RDR2-style critical spots: Dead Eye head hits are lethal. Huge crit multiplier so the kill still goes through the game's own damage/death/style path.
        const float CritBonus = 999f;
        readonly List<Mark> marks = new List<Mark>();
        float timeLeft, cooldown;
        bool firing, gunWasActive;
        GUIStyle markStyle;

        void Update()
        {
            float dt = Time.timeScale == 0f ? 0f : Time.unscaledDeltaTime;
            cooldown = Mathf.Max(0f, cooldown - dt);
            var player = MonoSingleton<NewMovement>.Instance;
            if (player && player.dead) { if (Active) Stop(fire: false); cooldown = 0f; } // dying refreshes Dead Eye
            var key = Plugin.DeadEyeKey.Value;
            if (!Active)
            {
                if (Input.GetKeyDown(key) && cooldown <= 0f && !SlowMo.Active && Plugin.CanUse()) Begin();
                return;
            }
            if (firing) return;
            var nm = MonoSingleton<NewMovement>.Instance;
            if (!nm || nm.dead) { Stop(fire: false); return; }
            if (dt == 0f) return; // paused or hitstop
            timeLeft -= dt;
            if (Input.GetMouseButtonDown(0)) TryMark();
            marks.RemoveAll(m => !m.Valid);
            if (!Input.GetKey(key) || timeLeft <= 0f || marks.Count >= Plugin.DeadEyeMaxMarks.Value)
                StartCoroutine(Fire());
        }

        void Begin()
        {
            SlowMo.Begin(Plugin.DeadEyeScale.Value);
            if (!SlowMo.Active) return;
            Active = true;
            firing = false;
            timeLeft = Plugin.DeadEyeDuration.Value;
            marks.Clear();
            var gc = MonoSingleton<GunControl>.Instance;
            if (gc) { gunWasActive = gc.activated; gc.activated = false; } // left click marks instead of firing
        }

        public void Stop(bool fire)
        {
            if (!Active) return;
            StopAllCoroutines();
            Active = false;
            firing = false;
            marks.Clear();
            var gc = MonoSingleton<GunControl>.Instance;
            if (gc && gunWasActive) gc.activated = true;
            cooldown = Plugin.DeadEyeCooldown.Value;
            SlowMo.End();
        }

        void TryMark()
        {
            var cc = MonoSingleton<CameraController>.Instance;
            if (!cc) return;
            var origin = cc.transform.position;
            var hits = Physics.RaycastAll(origin, cc.transform.forward, 1000f, LayerMaskDefaults.Get(LMD.EnemiesAndEnvironment), QueryTriggerInteraction.Collide);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits)
            {
                EnemyIdentifier eid = null;
                if (h.collider.TryGetComponent<EnemyIdentifierIdentifier>(out var eii) && eii.eid) eid = eii.eid;
                if (!eid) eid = h.collider.GetComponentInParent<EnemyIdentifier>();
                if (eid && !eid.dead)
                {
                    marks.Add(new Mark { t = h.collider.transform, local = h.collider.transform.InverseTransformPoint(h.point), eid = eid, crit = h.collider.CompareTag("Head") });
                    return;
                }
                if (!h.collider.isTrigger) return; // wall in the way
            }
        }

        IEnumerator Fire()
        {
            firing = true;
            var rev = FindRevolver();
            var cc = MonoSingleton<CameraController>.Instance;
            if (!rev) Plugin.Log("Dead Eye needs a revolver.");
            int shots = 0;
            foreach (var m in marks.ToArray())
            {
                if (!rev || !cc) break;
                if (!m.Valid) continue;
                Shoot(rev, cc, m.World);
                shots++;
                yield return new WaitForSecondsRealtime(0.1f);
            }
            Stop(fire: false);
            if (shots == 0) cooldown = 0f; // released without marking anything: no penalty
        }

        static Revolver FindRevolver()
        {
            var gc = MonoSingleton<GunControl>.Instance;
            if (!gc) return null;
            if (gc.currentWeapon && gc.currentWeapon.TryGetComponent<Revolver>(out var cur)) return cur;
            var all = Traverse.Create(gc).Field("allWeapons").GetValue<List<GameObject>>();
            if (all != null)
                foreach (var w in all)
                    if (w && w.TryGetComponent<Revolver>(out var r)) return r;
            return null;
        }

        // Mirrors Revolver.Shoot(1): the beam does its own raycast, damage, style and effects in Start().
        static void Shoot(Revolver rev, CameraController cc, Vector3 target)
        {
            var origin = cc.transform.position;
            var go = Instantiate(rev.revolverBeam, origin, Quaternion.LookRotation(target - origin));
            var beam = go.GetComponent<RevolverBeam>();
            beam.sourceWeapon = rev.gameObject;
            beam.gunVariation = rev.gunVariation;
            beam.critDamageOverride = CritBonus; // only counts on head hits
            if (rev.gunBarrel && rev.gunBarrel.activeInHierarchy) beam.alternateStartPoint = rev.gunBarrel.transform.position;
            if (rev.gunShots != null && rev.gunShots.Length > 0)
                AudioSource.PlayClipAtPoint(rev.gunShots[UnityEngine.Random.Range(0, rev.gunShots.Length)], origin, 0.6f);
        }

        void OnGUI()
        {
            if (Active)
            {
                Plugin.DrawTint(new Color(1f, 0.55f, 0.25f, 0.12f), 0.7f);
                Plugin.DrawBar(1, $"DEAD EYE  {marks.Count}/{Plugin.DeadEyeMaxMarks.Value}", timeLeft / Plugin.DeadEyeDuration.Value, new Color(1f, 0.35f, 0.2f));
                var cc = MonoSingleton<CameraController>.Instance;
                if (!cc || !cc.cam) return;
                if (markStyle == null)
                    markStyle = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(1f, 0.15f, 0.1f) } };
                if (Event.current.type == EventType.Repaint && MonoSingleton<EnemyTracker>.Instance)
                {
                    // highlight visible critical spots
                    var old = GUI.color;
                    GUI.color = new Color(1f, 0.85f, 0.2f, 0.5f + 0.3f * Mathf.PingPong(Time.unscaledTime * 3f, 1f));
                    var origin = cc.transform.position;
                    foreach (var e in MonoSingleton<EnemyTracker>.Instance.GetCurrentEnemies())
                    {
                        if (!e || e.dead || !e.weakPoint) continue;
                        var wp = e.weakPoint.transform.position;
                        var sp = cc.cam.WorldToScreenPoint(wp);
                        if (sp.z <= 0f || Physics.Linecast(origin, wp, LayerMaskDefaults.Get(LMD.Environment), QueryTriggerInteraction.Ignore)) continue;
                        GUI.DrawTexture(new Rect(sp.x - 5, Screen.height - sp.y - 5, 10, 10), Texture2D.whiteTexture);
                    }
                    GUI.color = old;
                }
                foreach (var m in marks)
                {
                    if (!m.Valid) continue;
                    var sp = cc.cam.WorldToScreenPoint(m.World);
                    markStyle.normal.textColor = m.crit ? new Color(1f, 0.85f, 0.2f) : new Color(1f, 0.15f, 0.1f);
                    if (sp.z > 0f) GUI.Label(new Rect(sp.x - 20, Screen.height - sp.y - 20, 40, 40), "X", markStyle);
                }
            }
            else if (cooldown > 0f && MonoSingleton<NewMovement>.Instance)
                Plugin.DrawBar(1, "dead eye cooling", 1f - cooldown / Plugin.DeadEyeCooldown.Value, new Color(0.5f, 0.25f, 0.15f));
        }
    }
}
