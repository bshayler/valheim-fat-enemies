using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace InstantCartographer
{
    /// <summary>
    /// Opening the large map runs the Cartography Table's own Read and Write commands on every
    /// table loaded around you, as if you had walked up and pressed E on each side.
    /// </summary>
    [BepInPlugin(Guid, "Instant Cartographer", "1.0.0")]
    public class InstantCartographerPlugin : BaseUnityPlugin
    {
        public const string Guid = "com.bshayler.instantcartographer";

        internal static InstantCartographerPlugin Instance;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> MaxDistance;
        internal static ConfigEntry<float> Cooldown;
        internal static ConfigEntry<bool> Notify;
        internal static ConfigEntry<bool> ReadTables;
        internal static ConfigEntry<bool> WriteTables;

        private static float _lastSync = -999f;

        private void Awake()
        {
            Instance = this;
            Enabled = Config.Bind("General", "Enabled", true, "Sync Cartography Tables whenever the map is opened.");
            MaxDistance = Config.Bind("General", "MaxDistance", 0f,
                "Only sync tables within this many metres of you. 0 = no limit (every table currently loaded in the world around you).");
            Cooldown = Config.Bind("General", "CooldownSeconds", 5f,
                "Minimum seconds between syncs, so toggling the map repeatedly doesn't redo the work.");
            ReadTables = Config.Bind("General", "ReadTables", true,
                "Run the table's Read command (merge what the table holds into your map).");
            WriteTables = Config.Bind("General", "WriteTables", true,
                "Run the table's Write command (publish your exploration and pins to the table).");
            Notify = Config.Bind("General", "ShowMessage", true, "Show a message when a sync merged table data.");
            new Harmony(Guid).PatchAll(typeof(InstantCartographerPlugin).Assembly);
        }

        internal static void SyncAll()
        {
            if (!Enabled.Value || Minimap.instance == null || Player.m_localPlayer == null) return;
            if (Time.time - _lastSync < Cooldown.Value) return;
            _lastSync = Time.time;

            var player = Player.m_localPlayer;
            var origin = player.transform.position;
            float max = MaxDistance.Value;
            var onRead = AccessTools.Method(typeof(MapTable), "OnRead");
            var onWrite = AccessTools.Method(typeof(MapTable), "OnWrite");
            if (onRead == null || onWrite == null)
            {
                Instance.Logger.LogWarning("MapTable.OnRead/OnWrite not found; this game version is not supported.");
                return;
            }

            var tables = new List<MapTable>();
            foreach (var table in UnityEngine.Object.FindObjectsOfType<MapTable>())
            {
                var nview = table.GetComponent<ZNetView>();
                if (nview == null || !nview.IsValid()) continue;
                if (max > 0f && Vector3.Distance(table.transform.position, origin) > max) continue;
                tables.Add(table);
            }

            int read = 0, written = 0;
            // The table's two commands, exactly as pressing E on each side: (switch, user, item).
            var args = new object[] { null, player, null };

            // Read first so what we then write contains everyone's data.
            if (ReadTables.Value)
                foreach (var t in tables)
                    try { onRead.Invoke(t, args); read++; }
                    catch (Exception e) { Instance.Logger.LogWarning("Table read failed: " + e.Message); }

            if (WriteTables.Value)
                foreach (var t in tables)
                    try { onWrite.Invoke(t, args); written++; }
                    catch (Exception e) { Instance.Logger.LogWarning("Table write failed: " + e.Message); }

            if ((read > 0 || written > 0) && Notify.Value)
                player.Message(MessageHud.MessageType.TopLeft,
                    "Cartography synced (read " + read + ", wrote " + written + ")");
        }
    }

    [HarmonyPatch(typeof(Minimap), nameof(Minimap.SetMapMode))]
    internal static class MapOpenPatch
    {
        private static void Postfix(Minimap.MapMode mode)
        {
            if (mode == Minimap.MapMode.Large) InstantCartographerPlugin.SyncAll();
        }
    }

    /// <summary>Adds an on/off toggle to the large map, stacked just above the vanilla "publish position" toggle.</summary>
    [HarmonyPatch(typeof(Minimap), "Start")]
    internal static class MapToggleBuilder
    {
        internal static Toggle Toggle;

        private static void Postfix(Minimap __instance)
        {
            try
            {
                var source = __instance.m_publicPosition;
                if (source == null) return;
                var go = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent);
                go.name = "InstantCartographerToggle";
                foreach (var loc in go.GetComponentsInChildren<Localize>(true)) UnityEngine.Object.Destroy(loc);
                var label = go.GetComponentInChildren<Text>(true);
                if (label != null) label.text = "Instant Cartographer";

                var srcRect = (RectTransform)source.transform;
                var rect = (RectTransform)go.transform;
                rect.anchoredPosition = srcRect.anchoredPosition + new Vector2(0f, srcRect.rect.height + 6f);

                Toggle = go.GetComponent<Toggle>();
                Toggle.onValueChanged.RemoveAllListeners();
                Toggle.SetIsOnWithoutNotify(InstantCartographerPlugin.Enabled.Value);
                Toggle.onValueChanged.AddListener(on => InstantCartographerPlugin.Enabled.Value = on);
            }
            catch (Exception e) { InstantCartographerPlugin.Instance.Logger.LogWarning("Could not add map toggle: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Minimap), nameof(Minimap.SetMapMode))]
    internal static class MapToggleRefresh
    {
        // Keep the checkbox in step with the config file if it was edited while playing.
        private static void Postfix()
        {
            if (MapToggleBuilder.Toggle != null)
                MapToggleBuilder.Toggle.SetIsOnWithoutNotify(InstantCartographerPlugin.Enabled.Value);
        }
    }
}
