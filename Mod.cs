using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using Il2CppScheduleOne.PlayerScripts;   // PlayerMovement
using Il2CppScheduleOne;                 // GameInput
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[assembly: MelonInfo(typeof(HL1Movement.Mod), "HL1 Movement", "0.1", "gentleman")]
[assembly: MelonGame("TVGS", "Schedule I")]

namespace HL1Movement
{
    public class Mod : MelonMod
    {
        // ---------------- preferences ----------------
        internal static MelonPreferences_Entry<bool>  Enabled, AutoBhop, ShowUps;
        internal static MelonPreferences_Entry<float> MaxSpeed, Accelerate, AirAccelerate, Friction,
                                                      StopSpeed, Gravity, JumpHeight, UnitScale,
                                                      UpsOffsetY, UpsScale, LandingGraceMs, MegaBhopCap,
                                                      DuckSpeedMult, EyeDrop, SnapIterations;
        internal static MelonPreferences_Entry<string> BhopMode;
        internal static MelonPreferences_Entry<float>  Hl2MaxSpeed, Hl2Gravity, Hl2JumpHeight;

        const float AirWishCap = 30f;       // PM_AirAccelerate wishspeed cap

        // ---------------- state ----------------
        static CharacterController cc;
        static Vector3 vel;                 // HL units/sec (x,z horizontal, y up)
        static bool onGround, jumpHeld;
        static float groundTime;

        // ducking
        static bool ducked;
        static float stdH = -1f, feetLocalY;
        static Vector3 stdCenter;

        // camera
        static Camera cam;
        static Vector3 camOffsetWorld;
        static bool camBaseSet;
        static float curDrop;
        static bool camDumped;

        // helpers
        static MemberInfo canMoveMember;
        static bool canMoveSearched;
        static float ccRetry;
        static PropertyInfo isCrouchedProp; static bool crouchPropWarned;
        static Vignette[] vigs = new Vignette[0];
        static float[] vigBase = new float[0];
        static float vigScan, vigLog;

        static bool crouchDumped;
        static float dumpRetry;

        static MethodInfo updHeight;
        static bool lastDuckState;
        static float snapUntil;
        static bool snapWarned;

        internal static bool IsHl2() => string.Equals(BhopMode.Value, "HL2", StringComparison.OrdinalIgnoreCase);

        static void SnapHeight(PlayerMovement pm)
        {
            try
            {
                if (updHeight == null)
                    updHeight = typeof(PlayerMovement).GetMethod("UpdatePlayerHeight",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (updHeight == null)
                {
                    if (!snapWarned) { snapWarned = true; MelonLogger.Warning("[HL1] UpdatePlayerHeight not found"); }
                    return;
                }
                int n = Mathf.Clamp((int)SnapIterations.Value, 1, 200);
                for (int i = 0; i < n; i++) updHeight.Invoke(pm, null);
            }
            catch (Exception e)
            {
                if (!snapWarned) { snapWarned = true; MelonLogger.Warning("[HL1] SnapHeight: " + e.Message); }
            }
        }

        static void DumpCrouchFields()
        {
            if (crouchDumped) return;
            dumpRetry -= Time.unscaledDeltaTime;
            if (dumpRetry > 0f) return;
            dumpRetry = 2f;

            try
            {
                var pc = UnityEngine.Object.FindObjectOfType<PlayerCamera>();
                var pm = PlayerMovement.Instance;
                MelonLogger.Msg($"[HL1MEM] start: PlayerCamera={(pc != null)} PlayerMovement={(pm != null)}");
                if (pc == null || pm == null) return;          // try again in 2s
                crouchDumped = true;

                var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                string[] keys = { "crouch", "duck", "height", "lerp", "smooth", "speed", "offset", "vignette", "fov", "bob", "sway" };

                foreach (var (type, obj) in new[] { (typeof(PlayerCamera), (object)pc), (typeof(PlayerMovement), (object)pm) })
                {
                    int n = 0;
                    foreach (var p in type.GetProperties(flags))
                    {
                        if (p.GetIndexParameters().Length != 0) continue;
                        if (!keys.Any(k => p.Name.ToLower().Contains(k))) continue;
                        string val; try { val = p.GetValue(obj)?.ToString(); } catch { val = "?"; }
                        MelonLogger.Msg($"[HL1MEM] {type.Name}.{p.Name} ({p.PropertyType.Name}) = {val}"); n++;
                    }
                    foreach (var f in type.GetFields(flags))
                    {
                        if (!keys.Any(k => f.Name.ToLower().Contains(k))) continue;
                        string val; try { val = f.GetValue(obj)?.ToString(); } catch { val = "?"; }
                        MelonLogger.Msg($"[HL1MEM] {type.Name}.{f.Name} ({f.FieldType.Name}) = {val}"); n++;
                    }
                    foreach (var m in type.GetMethods(flags))
                        if (keys.Any(k => m.Name.ToLower().Contains(k)) && !m.Name.StartsWith("get_") && !m.Name.StartsWith("set_"))
                        { MelonLogger.Msg($"[HL1MEM] {type.Name}.{m.Name}()"); n++; }
                    MelonLogger.Msg($"[HL1MEM] {type.Name}: {n} matches");
                }
            }
            catch (Exception e) { MelonLogger.Warning("[HL1MEM] failed: " + e); }
        }

        static void SuppressVignette()
        {
            try
            {
                vigScan -= Time.unscaledDeltaTime;
                if (vigScan <= 0f)                       // re-find volumes every 2s (scene loads, etc.)
                {
                    vigScan = 2f;
                    var list = new System.Collections.Generic.List<Vignette>();
                    foreach (var v in UnityEngine.Object.FindObjectsOfType<Volume>())
                        if (v != null && v.profile != null && v.profile.TryGet<Vignette>(out var vg) && vg != null) list.Add(vg);
                    vigs = list.ToArray();
                    if (vigBase.Length != vigs.Length) { vigBase = new float[vigs.Length]; for (int i = 0; i < vigBase.Length; i++) vigBase[i] = -1f; }
                }

                for (int i = 0; i < vigs.Length; i++)
                {
                    var vg = vigs[i]; if (vg == null) continue;
                    if (!ducked) { vigBase[i] = vg.intensity.value; continue; }   // remember the standing value
                    if (vigBase[i] < 0f) continue;

                    vigLog += Time.unscaledDeltaTime;
                    if (vigLog > 1f)
                    {
                        vigLog = 0;
                        MelonLogger.Msg($"[HL1VIG] #{i} ducked intensity={vg.intensity.value:F3} standing={vigBase[i]:F3} -> forcing");
                    }
                    vg.intensity.value = vigBase[i];                              // hold the standing look while ducked
                }
            }
            catch { }
        }

        static void SetGameCrouch(PlayerMovement pm, bool v)
        {
            try
            {
                if (isCrouchedProp == null)
                    isCrouchedProp = typeof(PlayerMovement).GetProperty("IsCrouched",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var set = isCrouchedProp?.GetSetMethod(true);
                if (set != null) set.Invoke(pm, new object[] { v });
                else if (!crouchPropWarned) { crouchPropWarned = true; MelonLogger.Warning("[HL1] IsCrouched has no setter"); }
            }
            catch (Exception e) { if (!crouchPropWarned) { crouchPropWarned = true; MelonLogger.Warning("[HL1] SetGameCrouch: " + e.Message); } }
        }

        // =====================================================
        public override void OnInitializeMelon()
        {
            var cat = MelonPreferences.CreateCategory("HL1Movement");
            Enabled        = cat.CreateEntry("Enabled", true);
            AutoBhop       = cat.CreateEntry("AutoBhop", false);
            ShowUps        = cat.CreateEntry("ShowUps", true);
            MaxSpeed       = cat.CreateEntry("sv_maxspeed", 320f);
            Accelerate     = cat.CreateEntry("sv_accelerate", 10f);
            AirAccelerate  = cat.CreateEntry("sv_airaccelerate", 10f);
            Friction       = cat.CreateEntry("sv_friction", 4f);
            StopSpeed      = cat.CreateEntry("sv_stopspeed", 100f);
            Gravity        = cat.CreateEntry("sv_gravity", 800f);
            JumpHeight     = cat.CreateEntry("jump_height_units", 45f);
            UnitScale      = cat.CreateEntry("meters_per_unit", 0.0254f);
            UpsOffsetY     = cat.CreateEntry("ups_offset_px", 12f);
            UpsScale       = cat.CreateEntry("ups_font_scale", 1.0f);
            LandingGraceMs = cat.CreateEntry("landing_grace_ms", 100f);   // no friction this long after landing
            MegaBhopCap    = cat.CreateEntry("mega_bhop_cap", 0f);        // 0 = off, 1.7 = real HL1
            DuckSpeedMult  = cat.CreateEntry("duck_speed_mult", 0.333f);  // HL1 = 0.333
            EyeDrop = cat.CreateEntry("duck_eye_drop_m", 0.7f);    // metres the view lowers when ducked
            SnapIterations = cat.CreateEntry("duck_snap_iterations", 1000f);   // higher = snappier
            BhopMode      = cat.CreateEntry("bhop_mode", "HL1");        // "HL1" or "HL2"
            Hl2MaxSpeed   = cat.CreateEntry("hl2_maxspeed", 190f);      // HL2 run speed
            Hl2Gravity    = cat.CreateEntry("hl2_gravity", 600f);
            Hl2JumpHeight = cat.CreateEntry("hl2_jump_height_units", 21f);

            // Cancel vanilla movement
            var prefix = new HarmonyMethod(typeof(Mod).GetMethod(nameof(SkipVanilla),
                BindingFlags.Static | BindingFlags.NonPublic));
            var targets = typeof(PlayerMovement)
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(m => m.Name == "Move").ToList();
            if (targets.Count == 0) LoggerInstance.Error("PlayerMovement.Move not found!");
            foreach (var m in targets)
            {
                HarmonyInstance.Patch(m, prefix: prefix);
                LoggerInstance.Msg($"Patched {m}");
            }

            // Re-apply the ducked camera offset right after the game's camera script runs
            var camType = AccessTools.TypeByName("Il2CppScheduleOne.PlayerScripts.PlayerCamera");   // VERIFY
            if (camType == null)
            {
                LoggerInstance.Warning("[HL1] PlayerCamera type not found, camera hook skipped");
            }
            else
            {
                var post = new HarmonyMethod(typeof(Mod).GetMethod(nameof(CamPostfix),
                    BindingFlags.Static | BindingFlags.NonPublic));
                foreach (var m in camType.GetMethods(BindingFlags.Instance | BindingFlags.Public |
                                                     BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                                         .Where(m => (m.Name == "Update" || m.Name == "LateUpdate") && m.GetParameters().Length == 0))
                {
                    HarmonyInstance.Patch(m, postfix: post);
                    LoggerInstance.Msg($"[HL1] camera hook on {m.DeclaringType.Name}.{m.Name}");
                }
            }
        }

        // false = skip original. Only skip while our movement can actually run.
        static bool SkipVanilla() => !(Enabled.Value && cc != null && cc.enabled);

        // =====================================================
        public override void OnUpdate()
        {
            if (!Enabled.Value) return;

            SettingsUi.Update();
            try { if (Input.GetKeyDown(KeyCode.F7)) SettingsUi.Dump(); } catch { }
            try { if (Input.GetKeyDown(KeyCode.F8)) SettingsUi.ScanBlue(); } catch { }

            UpsHud.Update(new Vector2(vel.x, vel.z).magnitude);

            var pm = PlayerMovement.Instance;
            if (pm == null) { cc = null; return; }
            if (cc == null) cc = FindCC(pm);
            if (cc == null || !cc.enabled) return;
            DumpCrouchFields();

            bool crouchBtn = GameInput.GetButton(GameInput.ButtonCode.Crouch);   // VERIFY enum name
            UpdateDuck(crouchBtn);
            curDrop = Mathf.MoveTowards(curDrop, ducked ? EyeDrop.Value : 0f, Time.deltaTime * 4f);
            SetGameCrouch(pm, ducked);

            if (ducked != lastDuckState) { lastDuckState = ducked; snapUntil = Time.unscaledTime + 0.4f; }
            if (Time.unscaledTime < snapUntil) SnapHeight(pm);

            if (!CanMove(pm)) { Tick(0, 0, false, Time.deltaTime, true, ducked); return; }

            Vector2 axis = GameInput.MotionAxis;
            bool jump = GameInput.GetButton(GameInput.ButtonCode.Jump);
            Tick(axis.y, axis.x, jump, Time.deltaTime, false, ducked);
        }

        public override void OnLateUpdate()
        {
            if (!Enabled.Value || cc == null) return;
            DumpCameraOnce();
            SuppressVignette();
            ApplyCam();     // fallback in case the Harmony hook misses
        }

        // =====================================================
        //                    MOVEMENT
        // =====================================================
        static void Tick(float fwd, float side, bool jumpBtn, float dt, bool frozen, bool isDucked)
        {
            if (dt <= 0f || dt > 0.1f) return;
            bool hl2 = IsHl2();
            float scale = UnitScale.Value;
            float g       = hl2 ? Hl2Gravity.Value    : Gravity.Value;
            float maxSpd  = hl2 ? Hl2MaxSpeed.Value   : MaxSpeed.Value;
            float jumpH   = hl2 ? Hl2JumpHeight.Value : JumpHeight.Value;

            // Wish direction from player yaw
            Transform t = cc.transform;
            Vector3 f = t.forward; f.y = 0; f.Normalize();
            Vector3 r = t.right;   r.y = 0; r.Normalize();
            Vector3 wishvel = (f * fwd + r * side) * maxSpd;
            Vector3 wishdir = wishvel; float wishspeed = wishdir.magnitude;
            if (wishspeed > 0.0001f) wishdir /= wishspeed;
            if (wishspeed > maxSpd) wishspeed = maxSpd;
            if (isDucked) wishspeed *= DuckSpeedMult.Value;   // PM_Duck speed scaling

            // Ground state from last CharacterController.Move
            onGround = cc.isGrounded;
            groundTime = onGround ? groundTime + dt : 0f;

            // Half gravity before move
            if (!onGround) vel.y -= g * 0.5f * dt;

            // Jump (HL1: must release between jumps unless AutoBhop)
            if (!jumpBtn) jumpHeld = false;
            if (jumpBtn && onGround && !frozen && (!jumpHeld || AutoBhop.Value))
            {
                if (hl2)
                {
                    // HL2 CheckJumpButton "jump boost": this is the code that makes ABH work
                    float perc = isDucked ? 0.1f : 0.5f;                 // 0.1 when ducked/sprinting
                    float forwardMove = fwd * maxSpd;                    // like mv->m_flForwardMove
                    float add = Mathf.Abs(forwardMove * perc);
                    float maxBoost = maxSpd + maxSpd * perc;
                    float newSpeed = add + new Vector2(vel.x, vel.z).magnitude;
                    if (newSpeed > maxBoost) add -= newSpeed - maxBoost; // goes negative when over the cap
                    if (forwardMove < 0f) add = -add;
                    vel.x += f.x * add; vel.z += f.z * add;             // f = flattened view-forward
                }
                else
                {
                    // HL1: optional mega-bhop cap (off unless mega_bhop_cap > 0)
                    float cm = MegaBhopCap.Value;
                    if (cm > 0f)
                    {
                        float spd = new Vector2(vel.x, vel.z).magnitude, cap = maxSpd * cm;
                        if (spd > cap) { float k = cap / spd; vel.x *= k; vel.z *= k; }
                    }
                }
                vel.y = Mathf.Sqrt(2f * g * jumpH);
                groundTime = 0f;
                onGround = false;
                jumpHeld = true;
            }

            if (onGround)
            {
                vel.y = 0;
                if (groundTime * 1000f >= LandingGraceMs.Value) ApplyFriction(dt);
                Accelerate_(wishdir, wishspeed, Accelerate.Value, dt);
            }
            else
            {
                AirAccelerate_(wishdir, wishspeed, AirAccelerate.Value, dt);
            }

            // Move in Unity metres. Small downward push keeps isGrounded stable.
            Vector3 delta = new Vector3(vel.x, vel.y, vel.z) * scale * dt;
            if (onGround) delta.y = -0.05f;
            var flags = cc.Move(delta);

            // Ceiling / wall collision
            if ((flags & CollisionFlags.Above) != 0 && vel.y > 0) vel.y = 0;
            if ((flags & CollisionFlags.Sides) != 0)
            {
                Vector3 real = cc.velocity / scale;
                if (Mathf.Abs(real.x) < Mathf.Abs(vel.x) * 0.5f) vel.x = real.x;
                if (Mathf.Abs(real.z) < Mathf.Abs(vel.z) * 0.5f) vel.z = real.z;
            }

            // Half gravity after move
            if (!cc.isGrounded) vel.y -= g * 0.5f * dt;
            else if (vel.y < 0) vel.y = 0;
        }

        // PM_Friction
        static void ApplyFriction(float dt)
        {
            float speed = new Vector2(vel.x, vel.z).magnitude;
            if (speed < 0.1f) { vel.x = vel.z = 0; return; }
            float control = speed < StopSpeed.Value ? StopSpeed.Value : speed;
            float drop = control * Friction.Value * dt;
            float ns = Mathf.Max(speed - drop, 0f) / speed;
            vel.x *= ns; vel.z *= ns;
        }

        // PM_Accelerate
        static void Accelerate_(Vector3 wishdir, float wishspeed, float accel, float dt)
        {
            float cur = vel.x * wishdir.x + vel.z * wishdir.z;
            float add = wishspeed - cur;
            if (add <= 0) return;
            float a = Mathf.Min(accel * dt * wishspeed, add);
            vel.x += a * wishdir.x; vel.z += a * wishdir.z;
        }

        // PM_AirAccelerate (30 u/s wishspeed cap = the strafe-jumping trick)
        static void AirAccelerate_(Vector3 wishdir, float wishspeed, float accel, float dt)
        {
            float wishspd = Mathf.Min(wishspeed, AirWishCap);
            float cur = vel.x * wishdir.x + vel.z * wishdir.z;
            float add = wishspd - cur;
            if (add <= 0) return;
            float a = Mathf.Min(accel * wishspeed * dt, add);
            vel.x += a * wishdir.x; vel.z += a * wishdir.z;
        }

        // =====================================================
        //                     DUCKING
        // =====================================================
        static bool HasHeadroom()
        {
            float r = cc.radius;
            Vector3 pos = cc.transform.position;
            Vector3 bottom = pos + new Vector3(0, feetLocalY + r + 0.02f, 0);
            Vector3 top    = pos + new Vector3(0, feetLocalY + stdH - r, 0);
            var hits = Physics.OverlapCapsule(bottom, top, r * 0.95f, ~0, QueryTriggerInteraction.Ignore);
            foreach (var h in hits)
            {
                if (h == null) continue;
                if (h.gameObject == cc.gameObject || h.transform.IsChildOf(cc.transform)) continue;   // ignore ourselves
                return false;
            }
            return true;
        }

        static void UpdateDuck(bool crouchBtn)
        {
            if (stdH < 0f)
            {
                stdH = cc.height; stdCenter = cc.center;
                feetLocalY = stdCenter.y - stdH * 0.5f;
                MelonLogger.Msg($"[HL1] duck init: height={stdH} radius={cc.radius} center={stdCenter}");
            }

            float duckH = Mathf.Max(stdH * 0.5f, cc.radius * 2f + 0.01f);
            bool want = crouchBtn || (ducked && !HasHeadroom());
            if (want == ducked) return;

            ducked = want;
            cc.height = ducked ? duckH : stdH;
            cc.center = new Vector3(stdCenter.x, feetLocalY + cc.height * 0.5f, stdCenter.z);   // feet never move
            MelonLogger.Msg($"[HL1] ducked={ducked} (key={crouchBtn}) height={cc.height}");
        }

        // =====================================================
        //                     CAMERA
        // =====================================================
        static void CamPostfix() => ApplyCam();

        static void ApplyCam()
        {
            try
            {
                if (!Enabled.Value || cc == null) return;
                if (cam == null) { cam = Camera.main; if (cam == null) return; }
                var t = cam.transform;

                // standing: remember where the game keeps the camera relative to the player
                if (!ducked && curDrop <= 0.0001f)
                {
                    camOffsetWorld = t.position - cc.transform.position;
                    camBaseSet = true;
                    return;
                }
                if (!camBaseSet) return;

                // absolute, not cumulative, so running it twice per frame is harmless
                t.position = cc.transform.position + camOffsetWorld - Vector3.up * curDrop;
            }
            catch { }
        }

        static void DumpCameraOnce()
        {
            try
            {
                if (camDumped) return;
                var c = Camera.main;
                if (c == null) return;
                camDumped = true;
                var path = "";
                for (var t = c.transform; t != null; t = t.parent) path = t.name + "/" + path;
                MelonLogger.Msg($"[HL1] camera path: {path}");
                for (var t = c.transform; t != null; t = t.parent)
                    foreach (var comp in t.GetComponents<Component>())
                        if (comp != null) MelonLogger.Msg($"[HL1]   '{t.name}': {comp.GetIl2CppType().Name}");
            }
            catch { }
        }

        // =====================================================
        //                      HELPERS
        // =====================================================
        static bool CanMove(PlayerMovement pm)
        {
            if (!canMoveSearched)
            {
                canMoveSearched = true;
                var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var t = typeof(PlayerMovement);
                foreach (var n in new[] { "CanMove", "canMove", "_canMove" })
                {
                    canMoveMember = (MemberInfo)t.GetProperty(n, flags) ?? t.GetField(n, flags);
                    if (canMoveMember != null) { MelonLogger.Msg($"[HL1] using '{n}' as canMove"); break; }
                }
                if (canMoveMember == null) MelonLogger.Warning("[HL1] no canMove flag found, movement always enabled.");
            }
            try
            {
                if (canMoveMember is PropertyInfo pi) return (bool)pi.GetValue(pm);
                if (canMoveMember is FieldInfo fi) return (bool)fi.GetValue(pm);
            }
            catch { }
            return true;
        }

        static CharacterController FindCC(PlayerMovement pm)
        {
            ccRetry -= Time.deltaTime;
            if (ccRetry > 0) return null;
            ccRetry = 2f;

            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var t = typeof(PlayerMovement);
            CharacterController found = null;

            foreach (var p in t.GetProperties(flags).Where(p => p.PropertyType == typeof(CharacterController)))
            {
                try { var v = p.GetValue(pm) as CharacterController; if (v != null && found == null) found = v; } catch { }
            }
            foreach (var f in t.GetFields(flags).Where(f => f.FieldType == typeof(CharacterController)))
            {
                try { var v = f.GetValue(pm) as CharacterController; if (v != null && found == null) found = v; } catch { }
            }

            if (found == null) found = pm.GetComponent<CharacterController>();
            if (found == null) found = pm.GetComponentInChildren<CharacterController>(true);
            if (found == null) found = pm.GetComponentInParent<CharacterController>();
            if (found == null) found = UnityEngine.Object.FindObjectOfType<CharacterController>();

            if (found != null)
            {
                MelonLogger.Msg($"[HL1] CharacterController found on '{found.gameObject.name}'");
                stdH = -1f;          // re-capture standing height for this controller
                ducked = false; curDrop = 0f; camBaseSet = false; cam = null;
            }
            return found;
        }
    }
}
