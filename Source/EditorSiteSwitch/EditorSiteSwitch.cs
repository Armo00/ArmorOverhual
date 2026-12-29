using System;
using System.Collections.Generic;
using System.Globalization;
using KSP.Localization;
using KSP.UI.Screens;
using UnityEngine;

[assembly: KSPAssembly("EditorSiteSwitch", 1, 0)]
[assembly: KSPAssemblyDependency("KSCSwitcher", 2, 2)]

namespace ArmorOverhaul.EditorSites
{
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public sealed class EditorSiteSwitch : MonoBehaviour
    {
        private const string LockName = "ArmorOverhaul.EditorSiteSwitch";
        private const float Width = 408, Row = 34;
        private ApplicationLauncherButton button;
        private bool open, locked, typing;
        private Rect window;
        private Vector2 scroll;
        private float scale;
        private string query = "", active, pending;
        private readonly List<Entry> sites = new List<Entry>();
        private readonly List<Entry> filtered = new List<Entry>();
        private GUIStyle rowStyle, coordinates, current, search;

        private static string Text(string zh, string en) =>
            Localizer.CurrentLanguage == "zh-cn" ? zh : en;

        private void Start()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(RemoveButton);
            GameEvents.onHideUI.Add(Close);
            if (ApplicationLauncher.Ready) AddButton();
        }

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(RemoveButton);
            GameEvents.onHideUI.Remove(Close);
            RemoveButton();
        }

        private void AddButton()
        {
            if (button != null || ApplicationLauncher.Instance == null || !HighLogic.LoadedSceneIsEditor) return;
            var icon = GameDatabase.Instance.GetTexture("KSCSwitcher/ToolbarButton", false) ??
                       GameDatabase.Instance.GetTexture("KSCSwitcher/Plugins/Icons/launch-site-normal", false);
            button = ApplicationLauncher.Instance.AddModApplication(Open, Hide, null, null, null, Hide,
                ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH, icon);
        }

        private void RemoveButton()
        {
            Hide();
            if (button != null && ApplicationLauncher.Instance != null)
                ApplicationLauncher.Instance.RemoveModApplication(button);
            button = null;
        }

        private void Open()
        {
            var manager = SiteSwitch.Manager;
            if (manager == null || EditorLogic.fetch == null)
            {
                ScreenMessages.PostScreenMessage(Text("发射场列表尚未就绪", "Launch sites are not ready."));
                Close();
                return;
            }
            active = SiteSwitch.Current;
            sites.Clear();
            double ut = Planetarium.GetUniversalTime();
            foreach (var node in manager.Sites)
                if (SiteSwitch.Available(node, ut)) sites.Add(new Entry(node));
            sites.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) :
                string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            Filter("");
            open = true;
            Resize();
        }

        private void Filter(string value)
        {
            query = value;
            scroll = Vector2.zero;
            filtered.Clear();
            var term = query.Trim();
            foreach (var site in sites)
                if (site.Key.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                    filtered.Add(site);
        }

        private void Hide()
        {
            open = typing = false;
            pending = null;
            Lock(false);
        }

        private void Close()
        {
            Hide();
            if (button != null) button.SetFalse(false);
        }

        private void Lock(bool value)
        {
            if (locked == value) return;
            if (value) InputLockManager.SetControlLock(ControlTypes.EDITOR_LOCK, LockName);
            else InputLockManager.RemoveControlLock(LockName);
            locked = value;
        }

        private void Resize()
        {
            scale = Mathf.Clamp(Mathf.Max(GameSettings.UI_SCALE, Screen.height / 1440f), 1f, 2f);
            scale = Mathf.Min(scale, Screen.width / (Width + 16f), Screen.height / 390f);
            float w = Screen.width / scale, h = Screen.height / scale;
            if (window.width == 0) window = new Rect(w - Width - 32, h - 602, Width, 0);
            window.height = Mathf.Min(512, h - 112);
            window.x = Mathf.Clamp(window.x, 0, w - Width);
            window.y = Mathf.Clamp(window.y, 0, h - window.height);
        }

        private void Update()
        {
            if (!open) return;
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null) { Close(); return; }
            if (pending != null)
            {
                string id = pending;
                pending = null;
                try
                {
                    SiteSwitch.Select(id);
                    string name = sites.Find(s => s.Id == id).Name;
                    Close();
                    ScreenMessages.PostScreenMessage(name + "  /  " + SiteSwitch.Pad, 3f, ScreenMessageStyle.UPPER_CENTER);
                }
                catch (Exception ex)
                {
                    Debug.LogError("[EditorSiteSwitch] " + ex);
                    ScreenMessages.PostScreenMessage(Text("切换失败，请核对发射场并查看 KSP.log",
                        "Switch failed. Check the launch site and KSP.log."), 5f, ScreenMessageStyle.UPPER_CENTER);
                    Close();
                }
                return;
            }
            Resize();
            var mouse = Input.mousePosition;
            bool hover = window.Contains(new Vector2(mouse.x, Screen.height - mouse.y) / scale);
            if (!hover && Input.GetMouseButtonDown(0)) typing = false;
            Lock(hover || typing);
        }

        private void OnGUI()
        {
            if (!open || EditorLogic.fetch == null) return;
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                Close();
                return;
            }
            var oldSkin = GUI.skin;
            var oldMatrix = GUI.matrix;
            try
            {
                GUI.skin = HighLogic.Skin;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
                window = GUI.Window(GetInstanceID(), window, Draw, Text("RSS 发射场", "RSS Launch Sites"));
            }
            finally
            {
                GUI.matrix = oldMatrix;
                GUI.skin = oldSkin;
            }
        }

        private void Draw(int id)
        {
            if (rowStyle == null)
            {
                rowStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontSize = 14,
                    padding = new RectOffset(10, 142, 0, 0), clipping = TextClipping.Clip, wordWrap = false };
                coordinates = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, fontSize = 12 };
                current = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = 15,
                    clipping = TextClipping.Clip, wordWrap = false };
                current.normal.textColor = new Color(0.72f, 0.94f, 0.42f);
                search = new GUIStyle(GUI.skin.textField) { fontSize = 14, alignment = TextAnchor.MiddleLeft };
            }
            if (GUI.Button(new Rect(Width - 34, 3, 27, 23), "×")) Close();
            var selected = sites.Find(s => s.Id == active);
            GUI.Label(new Rect(14, 29, 260, 29), selected?.Name ?? active ?? "—", current);
            GUI.Label(new Rect(274, 29, 120, 29), EditorLogic.fetch.launchSiteName, coordinates);
            GUI.Label(new Rect(14, 61, 60, 28), Text("搜索", "Search"));
            GUI.SetNextControlName(LockName);
            var next = GUI.TextField(new Rect(75, 61, 241, 28), query, 64, search);
            typing = GUI.GetNameOfFocusedControl() == LockName;
            if (next != query) Filter(next);
            if (GUI.Button(new Rect(318, 61, 29, 28), "×")) Filter("");
            GUI.Label(new Rect(347, 61, 47, 28), filtered.Count + "/" + sites.Count, coordinates);
            float h = window.height - 139;
            if (filtered.Count == 0)
                GUI.Label(new Rect(16, 105, Width - 30, 28), Text("没有匹配的发射场", "No matching sites"));
            var area = new Rect(12, 98, Width - 24, h);
            var content = new Rect(0, 0, area.width - 23, Mathf.Max(h, filtered.Count * Row));
            scroll = GUI.BeginScrollView(area, scroll, content, false, true);
            for (int i = 0; i < filtered.Count; i++)
            {
                var item = filtered[i];
                float y = i * Row;
                var color = GUI.backgroundColor;
                if (item.Id == active) GUI.backgroundColor = new Color(0.55f, 0.95f, 0.45f);
                if (GUI.Button(new Rect(0, y, content.width, Row - 2), item.Name, rowStyle)) pending = item.Id;
                GUI.backgroundColor = color;
                GUI.Label(new Rect(content.width - 144, y, 135, Row - 2), item.Coords, coordinates);
            }
            GUI.EndScrollView();
            GUI.Label(new Rect(12, window.height - 37, Width - 26, 26),
                Text("选择后使用该场址的", "Select a site to use its") + " " +
                (SiteSwitch.Pad == "Runway" ? Text("跑道", "runway") : Text("发射台", "launch pad")));
            GUI.DragWindow(new Rect(0, 0, Width - 38, 27));
        }

        // Aliases only affect display, search and order. Every location comes from the live database.
        private sealed class Entry
        {
            internal readonly string Id, Name, Key, Coords;
            internal readonly int Order;
            internal Entry(ConfigNode node)
            {
                Id = node.GetValue("name");
                var label = node.GetValue("displayName") ?? Id;
                if (label.StartsWith("#", StringComparison.Ordinal)) label = Localizer.Format(label);
                string alias;
                switch (Id)
                {
                    case "us_cape_canaveral": alias = "卡纳维拉尔角"; Order = 0; break;
                    case "cn_wenchang": alias = "文昌"; Order = 1; break;
                    case "kz_baikonur": alias = "拜科努尔"; Order = 2; break;
                    case "cn_jiuquan": alias = "酒泉"; Order = 3; break;
                    case "cn_taiyuan": alias = "太原"; Order = 3; break;
                    case "cn_xichang": alias = "西昌"; Order = 3; break;
                    default: alias = ""; Order = 3; break;
                }
                Key = label + " " + Id.Replace('_', ' ') + " " + Id + " " + alias;
                Name = alias.Length == 0 ? label : Text(Id.Substring(0, 2).ToUpperInvariant() + " - " + alias, label);
                var city = node.GetNode("PQSCity");
                var lat = double.Parse(city.GetValue("latitude"), CultureInfo.InvariantCulture);
                var lon = double.Parse(city.GetValue("longitude"), CultureInfo.InvariantCulture);
                if (lon > 180) lon -= 360;
                if (lon < -180) lon += 360;
                Coords = string.Format(CultureInfo.InvariantCulture, "{0:0.00}°{1}  {2:0.00}°{3}",
                    Math.Abs(lat), lat < 0 ? "S" : "N", Math.Abs(lon), lon < 0 ? "W" : "E");
            }
        }
    }
}
