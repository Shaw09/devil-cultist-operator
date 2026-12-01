using System;
using System.Collections.Generic;
using BepInEx.Logging;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace Devil.Client.Spawn.Integrations
{
    /// <summary>
    /// Optional compatibility with Maps Expanded 2.x.
    /// Uses reflection so Devil does not need a compile-time reference to MapsExpanded.dll.
    /// </summary>
    internal static class MapsExpandedColorIntegration
    {
        private const int DevilWildSpawnType = 960234;

        private static readonly Color DevilColor =
            new Color32(59, 10, 94, 255);

        private static readonly Color CultistColor =
            new Color32(59, 10, 94, 255);

        private static readonly Color LightPurpleColor =
            new Color32(105, 65, 135, 255);

        private static readonly HashSet<string> LoggedRoles =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static ManualLogSource _log;
        private static bool _tryTintPatched;
        private static bool _applyPatched;
        private static bool _errorLogged;

        public static void Initialize(Harmony harmony, ManualLogSource log)
        {
            _log = log;

            var factionColoursType = AccessTools.TypeByName(
                "MapsExtended.Integration.FactionColours");

            if (factionColoursType == null)
            {
                _log.LogInfo(
                    "[MapsExpanded] Not installed. Color integration skipped.");
                return;
            }

            // This is called for each player marker. Patching it also covers vanilla
            // cultist roles that Maps Expanded does not classify as a custom faction.
            var tryTintMarker = AccessTools.Method(
                factionColoursType,
                "TryTintMarker");

            if (tryTintMarker != null)
            {
                harmony.Patch(
                    tryTintMarker,
                    postfix: new HarmonyMethod(
                        typeof(MapsExpandedColorIntegration),
                        nameof(TryTintMarkerPostfix)));

                _tryTintPatched = true;
            }

            // Maps Expanded can refresh existing custom-role tints when its F12
            // faction-colour settings change. Reapply Devil's palette after that refresh.
            var tintType = AccessTools.TypeByName(
                "MapsExtended.Integration.FactionMarkerTint");

            var apply = tintType == null
                ? null
                : AccessTools.Method(tintType, "Apply", new[] { typeof(bool) });

            if (apply != null)
            {
                harmony.Patch(
                    apply,
                    postfix: new HarmonyMethod(
                        typeof(MapsExpandedColorIntegration),
                        nameof(FactionMarkerTintApplyPostfix)));

                _applyPatched = true;
            }

            if (_tryTintPatched || _applyPatched)
            {
                _log.LogInfo(
                    "[MapsExpanded] Custom Devil/Cultist marker colors enabled.");
            }
            else
            {
                _log.LogWarning(
                    "[MapsExpanded] Faction marker methods not found; color integration skipped.");
            }
        }

        private static void TryTintMarkerPostfix(object player, object marker)
        {
            if (player == null || marker == null)
                return;

            try
            {
                object profile = GetMember(player, "Profile");
                object info = GetMember(profile, "Info");
                object settings = GetMember(info, "Settings");
                object role = GetMember(settings, "Role");

                if (role == null)
                    return;

                int roleId = Convert.ToInt32(role);
                string roleName = role.ToString();
                Color? selectedColor = SelectColor(roleId, roleName);

                if (!selectedColor.HasValue)
                    return;

                SetGraphicColor(GetMember(marker, "Image"), selectedColor.Value);
                SetGraphicColor(GetMember(marker, "Label"), selectedColor.Value);
                LogAppliedRole(roleName);
            }
            catch (Exception ex)
            {
                LogErrorOnce("marker tint", ex);
            }
        }

        private static void FactionMarkerTintApplyPostfix(
            object __instance,
            bool restore)
        {
            if (__instance == null || restore)
                return;

            try
            {
                int roleId = Convert.ToInt32(
                    GetMember(__instance, "_roleId"));

                string roleName = Enum.GetName(
                    typeof(WildSpawnType),
                    (WildSpawnType)roleId);

                if (string.IsNullOrEmpty(roleName))
                    roleName = ((WildSpawnType)roleId).ToString();

                Color? selectedColor = SelectColor(roleId, roleName);

                if (!selectedColor.HasValue)
                    return;

                SetGraphicColor(GetMember(__instance, "_image"), selectedColor.Value);
                SetGraphicColor(GetMember(__instance, "_label"), selectedColor.Value);
                LogAppliedRole(roleName);
            }
            catch (Exception ex)
            {
                LogErrorOnce("tint refresh", ex);
            }
        }

        private static Color? SelectColor(int roleId, string roleName)
        {
            if (roleId == DevilWildSpawnType)
                return DevilColor;

            if (string.Equals(roleName, "sectantPriest",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(roleName, "sectantWarrior",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(roleName, "bossZryachiy",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(roleName, "followerZryachiy",
                    StringComparison.OrdinalIgnoreCase))
            {
                return LightPurpleColor;
            }

            if (!string.IsNullOrEmpty(roleName) &&
                roleName.StartsWith("sectant", StringComparison.OrdinalIgnoreCase))
            {
                return CultistColor;
            }

            return null;
        }

        private static object GetMember(object instance, string name)
        {
            if (instance == null)
                return null;

            var type = instance.GetType();
            var field = AccessTools.Field(type, name);

            if (field != null)
                return field.GetValue(instance);

            var property = AccessTools.Property(type, name);
            return property?.GetValue(instance, null);
        }

        private static void SetGraphicColor(object graphic, Color selectedColor)
        {
            if (graphic == null)
                return;

            var type = graphic.GetType();
            var property = AccessTools.Property(type, "color") ??
                           AccessTools.Property(type, "Color");

            if (property != null &&
                property.PropertyType == typeof(Color) &&
                property.CanRead && property.CanWrite)
            {
                var current = (Color)property.GetValue(graphic, null);
                selectedColor.a = current.a;
                property.SetValue(graphic, selectedColor, null);
                return;
            }

            var field = AccessTools.Field(type, "color");
            if (field != null && field.FieldType == typeof(Color))
            {
                var current = (Color)field.GetValue(graphic);
                selectedColor.a = current.a;
                field.SetValue(graphic, selectedColor);
            }
        }

        private static void LogAppliedRole(string roleName)
        {
            if (LoggedRoles.Add(roleName))
            {
                _log?.LogInfo(
                    $"[MapsExpanded] Applied Devil palette to role '{roleName}'.");
            }
        }

        private static void LogErrorOnce(string context, Exception ex)
        {
            if (_errorLogged)
                return;

            _errorLogged = true;
            _log?.LogWarning(
                $"[MapsExpanded] Marker color error ({context}): {ex.Message}");
        }
    }
}
