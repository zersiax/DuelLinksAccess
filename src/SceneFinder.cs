using System;
using System.Collections.Generic;
using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// Finds live components in the loaded scenes.
    ///
    /// Game 11.2 removed the engine code behind Object.FindObjectOfType and
    /// Object.FindObjectsOfType: every call throws "Method unstripping
    /// failed". Resources.FindObjectsOfTypeAll still works, but also returns
    /// prefabs and inactive objects, so the results are filtered here. Never
    /// call the Object.Find* methods directly.
    /// </summary>
    public static class SceneFinder
    {
        // A failing lookup in a per-frame path must not flood the log
        private static readonly HashSet<string> _loggedFailures = new();

        /// <summary>
        /// Returns the first active instance of the component, or null.
        /// </summary>
        public static T FindActive<T>() where T : Component
        {
            var all = FindAll<T>(includeInactive: false);
            return all.Count > 0 ? all[0] : null;
        }

        /// <summary>
        /// Returns every scene instance of the component. Active instances
        /// only, unless <paramref name="includeInactive"/> is set; active
        /// instances then come first.
        /// </summary>
        public static List<T> FindAll<T>(bool includeInactive = false)
            where T : Component
        {
            var active = new List<T>();
            var inactive = new List<T>();
            try
            {
                var found = Resources.FindObjectsOfTypeAll<T>();
                if (found == null) return active;

                foreach (var component in found)
                {
                    if (component == null) continue;
                    var go = component.gameObject;
                    if (go == null) continue;

                    if (go.activeInHierarchy) active.Add(component);
                    else if (includeInactive && IsInScene(go))
                        inactive.Add(component);
                }
            }
            catch (Exception ex)
            {
                if (_loggedFailures.Add(typeof(T).Name))
                    MelonLoader.MelonLogger.Warning(
                        $"[SceneFinder] Lookup of {typeof(T).Name} failed: {ex.Message}");
            }
            active.AddRange(inactive);
            return active;
        }

        /// <summary>Whether the object lives in a scene rather than a prefab asset.</summary>
        private static bool IsInScene(GameObject go)
        {
            try { return go.scene.IsValid(); }
            catch { return true; }
        }
    }
}
