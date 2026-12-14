using System;
using System.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Il2CppTMPro;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace HL1Movement
{
    internal static class SettingsUi
    {
        const string RowName = "HL1MOD_BhopRow";
        const string Label   = "Bunnyhop Mode";
        const float  Gap     = 30f;

        static GameObject row;
        static TMP_Dropdown tmpDd;
        static Dropdown legacyDd;
        static float scan;
        static bool announced, loggedMiss;
        static float scanAt = -1f;

        static bool IsCyan(Color c) => c.a > 0.3f && c.r < 0.15f && c.g > 0.45f && c.g < 0.85f && c.b > 0.8f;

        // strip anything on the clone that could draw a highlight box
        static void KillBlue(GameObject go)
        {
            foreach (var sh in go.GetComponentsInChildren<Shadow>(true))        // Outline is a Shadow
                if (sh != null) UnityEngine.Object.Destroy(sh);                // no selected/highlight tint

            foreach (var g in go.GetComponentsInChildren<Graphic>(true))
            {
                if (g == null || PathOf(g.transform).Contains("/Template")) continue;
                if (IsCyan(g.color))
                {
                    g.enabled = false;
                    MelonLogger.Msg($"[HL1UI] disabled cyan graphic on clone: {PathOf(g.transform)}");
                }
            }
        }

        // logs every active cyan UI graphic in the scene (also on F8)
        public static void ScanBlue()
        {
            try
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                MelonLogger.Msg($"[HL1UI] selected object: {(es != null && es.currentSelectedGameObject != null ? PathOf(es.currentSelectedGameObject.transform) : "none")}");
                int n = 0;
                foreach (var g in UnityEngine.Object.FindObjectsOfType<Graphic>(true))
                {
                    if (g == null || !g.gameObject.activeInHierarchy || !IsCyan(g.color)) continue;
                    if (n++ >= 15) break;
                    MelonLogger.Msg($"[HL1UI] CYAN: {PathOf(g.transform)} [{g.GetIl2CppType().Name}] color={g.color} rect={g.rectTransform.rect.width:F0}x{g.rectTransform.rect.height:F0}");
                }
                MelonLogger.Msg($"[HL1UI] cyan scan done ({n} found)");
            }
            catch (Exception e) { MelonLogger.Warning("[HL1UI] scan failed: " + e.Message); }
        }

        static string PathOf(Transform t)
        {
            var s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        static bool Has(string name, string part) =>
            name != null && name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        static bool InsideDropdown(Transform t, Transform root)
        {
            for (var a = t; a != null && a != root; a = a.parent)
                if (Has(a.name, "dropdown")) return true;
            return false;
        }

        static void DumpTree(Transform t, int depth, int maxDepth, ref int lines)
        {
            if (t == null || depth > maxDepth || lines > 160) return;
            lines++;
            string comps = "";
            foreach (var c in t.GetComponents<Component>())
                if (c != null) comps += c.GetIl2CppType().Name + ",";
            MelonLogger.Msg($"[HL1UI] {new string(' ', depth * 2)}{t.name} (active={t.gameObject.activeSelf}) [{comps.TrimEnd(',')}]");
            for (int i = 0; i < t.childCount; i++) DumpTree(t.GetChild(i), depth + 1, maxDepth, ref lines);
        }

        static bool Locate(out Transform content, out Transform srcRow, out Transform otherPanel)
        {
            content = null; srcRow = null; otherPanel = null;
            foreach (var v in UnityEngine.Object.FindObjectsOfType<VerticalLayoutGroup>(true))
            {
                if (v == null) continue;
                string p = PathOf(v.transform);
                if (!p.Contains("SettingsScreen_Ingame/Content/")) continue;

                if (content == null)
                    for (var a = v.transform; a != null; a = a.parent)
                        if (a.name == "Content" && a.parent != null && a.parent.name.StartsWith("SettingsScreen")) { content = a; break; }

                if (srcRow == null)
                    for (int i = 0; i < v.transform.childCount; i++)
                    {
                        var ch = v.transform.GetChild(i);
                        if (Has(ch.name, "PopupSelector") &&
                            (ch.GetComponentInChildren<TMP_Dropdown>(true) != null || ch.GetComponentInChildren<Dropdown>(true) != null))
                        { srcRow = ch; break; }
                    }
            }
            if (content != null)
                for (int i = 0; i < content.childCount; i++)
                    if (Has(content.GetChild(i).name, "other")) { otherPanel = content.GetChild(i); break; }
            return content != null;
        }

        public static void Update()
        {
            try
            {
                if (!announced) { announced = true; MelonLogger.Msg("[HL1UI] SettingsUi v4 active"); }

                scan -= Time.unscaledDeltaTime;
                if (scan > 0f) return;
                scan = 1f;

                if (row != null)
                {
                    Sync();
                    if (scanAt > 0f && Time.unscaledTime > scanAt) { scanAt = -1f; ScanBlue(); }
                    return;
                }
                Build();
            }
            catch (Exception e) { MelonLogger.Warning("[HL1UI] " + e.Message); scan = 10f; }
        }

        static void Sync()
        {
            int v = Mod.IsHl2() ? 1 : 0;
            if (tmpDd != null) { if (tmpDd.value != v) { tmpDd.SetValueWithoutNotify(v); tmpDd.RefreshShownValue(); } }
            else if (legacyDd != null) { if (legacyDd.value != v) { legacyDd.SetValueWithoutNotify(v); legacyDd.RefreshShownValue(); } }
        }

        static void Build()
        {
            if (!Locate(out var content, out var srcRow, out var other)) { scan = 3f; return; }

            if (other == null)
            {
                if (!loggedMiss)
                {
                    loggedMiss = true;
                    MelonLogger.Warning("[HL1UI] no 'Other' panel under Settings/Content. Children:");
                    for (int i = 0; i < content.childCount; i++) MelonLogger.Msg($"[HL1UI]   {content.GetChild(i).name}");
                }
                scan = 5f; return;
            }

            var existing = other.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x != null && x.name == RowName);
            if (existing != null) { if (Setup(existing.gameObject)) row = existing.gameObject; return; }

            if (srcRow == null) { scan = 5f; return; }

            var panel = other.GetComponent<RectTransform>();
            if (panel == null) { scan = 5f; return; }

            var go = UnityEngine.Object.Instantiate(srcRow.gameObject, other);
            go.name = RowName;
            go.SetActive(true);

            // ignore every layout group, we position by hand
            var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.ignoreLayout = true;

            // strip the game's own scripts from the clone
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                string tn = mb.GetIl2CppType().FullName ?? "";
                if (tn.StartsWith("UnityEngine.") || tn.StartsWith("TMPro.")) continue;
                UnityEngine.Object.Destroy(mb);
            }

            foreach (var o in go.GetComponentsInChildren<Outline>(true)) if (o != null) UnityEngine.Object.Destroy(o);
            foreach (var s in go.GetComponentsInChildren<Selectable>(true))
            {
                if (s == null) continue;
                var nav = s.navigation; nav.mode = Navigation.Mode.None; s.navigation = nav;
            }

            foreach (var tx in go.GetComponentsInChildren<TextMeshProUGUI>(true))
                if (tx != null && !InsideDropdown(tx.transform, go.transform)) { tx.text = Label; break; }

            if (!Setup(go)) { UnityEngine.Object.Destroy(go); MelonLogger.Warning("[HL1UI] cloned row has no dropdown"); scan = 10f; return; }

            KillBlue(go);
            scanAt = Time.unscaledTime + 3f;      // auto-scan 3s after the row appears

            PlaceBelow(go, panel, srcRow.GetComponent<RectTransform>());
            row = go;
        }

        // put the row under the lowest button/text of the panel, at the left edge of the content
        static void PlaceBelow(GameObject go, RectTransform panel, RectTransform src)
        {
            var rt = go.GetComponent<RectTransform>();
            var corners = new Il2CppStructArray<Vector3>(4);
            float minY = float.MaxValue, minX = float.MaxValue; bool any = false;

            void Measure(RectTransform r)
            {
                if (r == null || r.transform.IsChildOf(go.transform)) return;
                if (!r.gameObject.activeInHierarchy) return;
                if (PathOf(r).Contains("/Template")) return;
                if (r.rect.width < 2f || r.rect.height < 2f) return;
                r.GetWorldCorners(corners);
                for (int k = 0; k < 4; k++)
                {
                    Vector3 lp = panel.InverseTransformPoint(corners[k]);
                    if (lp.y < minY) minY = lp.y;
                    if (lp.x < minX) minX = lp.x;
                }
                any = true;
            }
            foreach (var s in panel.GetComponentsInChildren<Selectable>(false)) if (s != null) Measure(s.GetComponent<RectTransform>());
            foreach (var t in panel.GetComponentsInChildren<TMP_Text>(false))    if (t != null) Measure(t.GetComponent<RectTransform>());

            var r0 = panel.rect;
            float h = src.rect.height > 1f ? src.rect.height : 60f;
            if (!any) { minY = r0.yMin + h + 40f; minX = r0.xMin + 25f; }
            float left = Mathf.Max(0f, minX - r0.xMin);
            float w = Mathf.Min(src.rect.width > 1f ? src.rect.width : 500f, r0.width - 2f * left);

            float top = minY - Gap;                               // top edge of the new row
            if (top - h < r0.yMin + 5f) top = r0.yMin + h + 5f;   // never fall off the bottom

            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(left, top - r0.yMax);
            go.transform.SetAsLastSibling();

            MelonLogger.Msg($"[HL1UI] row placed: any={any} lowest={minY:F0} left={left:F0} size={w:F0}x{h:F0} panel={r0.width:F0}x{r0.height:F0}");
        }

        static bool Setup(GameObject go)
        {
            var options = new Il2CppSystem.Collections.Generic.List<string>();
            options.Add("HL1");
            options.Add("HL2 (ABH)");

            tmpDd = go.GetComponentInChildren<TMP_Dropdown>(true);
            legacyDd = null;
            if (tmpDd != null)
            {
                tmpDd.ClearOptions();
                tmpDd.AddOptions(options);
                tmpDd.onValueChanged.RemoveAllListeners();
                tmpDd.onValueChanged.AddListener((UnityAction<int>)new Action<int>(OnPicked));
                tmpDd.SetValueWithoutNotify(Mod.IsHl2() ? 1 : 0);
                tmpDd.RefreshShownValue();
                return true;
            }
            legacyDd = go.GetComponentInChildren<Dropdown>(true);
            if (legacyDd != null)
            {
                legacyDd.ClearOptions();
                legacyDd.AddOptions(options);
                legacyDd.onValueChanged.RemoveAllListeners();
                legacyDd.onValueChanged.AddListener((UnityAction<int>)new Action<int>(OnPicked));
                legacyDd.SetValueWithoutNotify(Mod.IsHl2() ? 1 : 0);
                legacyDd.RefreshShownValue();
                return true;
            }
            return false;
        }

        static void OnPicked(int i)
        {
            Mod.BhopMode.Value = i == 1 ? "HL2" : "HL1";
            MelonPreferences.Save();
            MelonLogger.Msg($"[HL1] bhop mode -> {Mod.BhopMode.Value} (settings menu)");
            try { UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(null); } catch { }
        }

        public static void Dump()
        {
            try
            {
                if (!Locate(out var content, out var src, out var other)) { MelonLogger.Msg("[HL1UI] Settings 'Content' not found"); return; }
                MelonLogger.Msg($"[HL1UI] Content='{PathOf(content)}' srcRow={(src != null ? src.name : "none")}");
                if (other != null) { int n = 0; DumpTree(other, 0, 8, ref n); }
            }
            catch (Exception e) { MelonLogger.Warning("[HL1UI] dump failed: " + e.Message); }
        }
    }
}
