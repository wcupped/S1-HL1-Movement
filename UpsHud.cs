using System;
using System.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;
using Il2CppTMPro;                                   // VERIFY: game's TextMeshPro namespace
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace HL1Movement
{
    internal static class UpsHud
    {
        static GameObject go;
        static TextMeshProUGUI txt;
        static RectTransform rt, hotbar, money;
        static Canvas canvas;
        static Il2CppStructArray<Vector3> corners;
        static float retry;
        static int attempts, lastShown = -1;

        public static void Update(float ups)
        {
            try
            {
                if (!Mod.ShowUps.Value) { if (go != null) go.SetActive(false); return; }

                // HUD destroyed (scene change) -> rebuild
                if (go == null || txt == null || hotbar == null)
                {
                    go = null;
                    retry -= Time.unscaledDeltaTime;
                    if (retry > 0f) return;
                    retry = 2f;
                    if (!Build()) return;
                }

                // Hotbar hidden (menus, phone...) -> hide ours too
                if (!hotbar.gameObject.activeInHierarchy) { go.SetActive(false); return; }
                if (!go.activeSelf) go.SetActive(true);

                int v = Mathf.RoundToInt(ups);
                if (v != lastShown) { lastShown = v; txt.text = v + " UPS"; }

                Place();
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[HL1] UPS HUD error: " + e.Message);
                go = null; retry = 5f;
            }
        }

        static bool Build()
        {
            attempts++;
            corners = corners ?? new Il2CppStructArray<Vector3>(4);

            // ---- find hotbar ----
            RectTransform hb = null;
            var rects = UnityEngine.Object.FindObjectsOfType<RectTransform>();
            foreach (var r in rects)
                if (r.gameObject.activeInHierarchy && r.name.Equals("Hotbar", StringComparison.OrdinalIgnoreCase)) { hb = r; break; }
            if (hb == null)
                foreach (var r in rects)
                    if (r.gameObject.activeInHierarchy && r.name.IndexOf("hotbar", StringComparison.OrdinalIgnoreCase) >= 0) { hb = r; break; }

            if (hb == null)
            {
                if (attempts == 1 || attempts % 10 == 0)
                {
                    MelonLogger.Warning("[HL1] Hotbar not found. Candidate UI objects:");
                    foreach (var r in rects.Where(r => r.gameObject.activeInHierarchy &&
                            (r.name.IndexOf("inventory", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             r.name.IndexOf("slot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             r.name.IndexOf("hud", StringComparison.OrdinalIgnoreCase) >= 0)).Take(25))
                        MelonLogger.Msg($"[HL1]   {r.name}  (parent: {(r.parent != null ? r.parent.name : "-")})");
                }
                return false;
            }

            // ---- find money text (starts with "$") to copy its font/style ----
            TextMeshProUGUI src = null;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>())
            {
                if (!t.gameObject.activeInHierarchy) continue;
                string s = t.text;
                if (!string.IsNullOrEmpty(s) && s.TrimStart().StartsWith("$")) { src = t; break; }
            }
            if (src == null) src = hb.GetComponentInChildren<TextMeshProUGUI>(true);
            if (src == null) { MelonLogger.Warning("[HL1] No TMP text found to copy style from."); return false; }

            hotbar = hb;
            money = (src.text != null && src.text.TrimStart().StartsWith("$")) ? src.rectTransform : null;
            canvas = hb.GetComponentInParent<Canvas>();
            if (canvas != null) canvas = canvas.rootCanvas;

            // ---- create our text, same parent as the hotbar so it hides with the HUD ----
            go = new GameObject("HL1_UPS");
            go.transform.SetParent(hb.parent, false);
            txt = go.AddComponent<TextMeshProUGUI>();
            rt = go.GetComponent<RectTransform>();
            go.AddComponent<LayoutElement>().ignoreLayout = true;

            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0f);               // grows upward from the bottom-centre
            rt.sizeDelta = new Vector2(400f, 40f);
            rt.localScale = Vector3.one;

            txt.font = src.font;
            txt.fontSharedMaterial = src.fontSharedMaterial;
            txt.fontSize = src.fontSize * Mod.UpsScale.Value;
            txt.fontStyle = src.fontStyle;
            txt.color = src.color;
            txt.characterSpacing = src.characterSpacing;
            txt.alignment = TextAlignmentOptions.Bottom;
            txt.overflowMode = TextOverflowModes.Overflow;
            txt.raycastTarget = false;
            txt.text = "0 UPS";
            lastShown = -1;

            MelonLogger.Msg($"[HL1] UPS HUD built. hotbar='{hb.name}' (parent '{hb.parent.name}'), " +
                            $"style from '{src.name}', money={(money != null)}");
            return true;
        }

        static float nextScan, cachedTop;

        static float ScanTop()
        {
            float top = float.MinValue;
            foreach (var r in hotbar.GetComponentsInChildren<RectTransform>(false))
            {
                r.GetWorldCorners(corners);
                if (corners[1].y > top) top = corners[1].y;
            }
            if (money != null && money.gameObject.activeInHierarchy)
            {
                money.GetWorldCorners(corners);
                if (corners[1].y > top) top = corners[1].y;
            }
            return top;
        }

        static void Place()
        {
            hotbar.GetWorldCorners(corners);                  // 0=BL 1=TL 2=TR 3=BR
            float cx = (corners[0].x + corners[3].x) * 0.5f;
            float z  = corners[1].z;
            float fallbackTop = corners[1].y;

            if (Time.unscaledTime >= nextScan)                // rescan 4x/sec (selected slot can grow)
            {
                nextScan = Time.unscaledTime + 0.25f;
                float t = ScanTop();
                cachedTop = t > float.MinValue ? t : fallbackTop;
            }

            float scale = canvas != null ? canvas.scaleFactor : 1f;
            rt.position = new Vector3(cx, cachedTop + Mod.UpsOffsetY.Value * scale, z);
        }
    }
}
