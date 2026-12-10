/*
 * Seralyth Lighting  Source/DynamicShadows.cs
 * Lighting plugin for Seralyth Menu: shaped and ray traced shadows, god rays, light points
 *
 * Copyright (C) 2026  Seralyth Software
 * https://github.com/Seralyth/Seralyth-Menu
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using GorillaLocomotion;
using Seralyth;
using Seralyth.Managers;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace SeralythLighting
{
    /// <summary>
    /// Local-only shadows:
    /// - Soft shadows: a soft dark spot on the ground under players and moving objects.
    /// - Shaped shadows: the player's (or object's) actual mesh flattened onto the ground along the direction of the
    ///   sky point, so the shadow has the gorilla's shape and points away from the sun or moon.
    /// - Realtime shadows: Unity's own sun shadows, with the sun aimed at the sky point.
    /// The sky is a painted texture in Gorilla Tag, so the sun and moon have no position the game exposes. The sky point
    /// is set by looking at them; until then it's estimated from the time of day.
    /// </summary>
    public static partial class DynamicShadows
    {
        #region Sky point
        public static bool showSkyPoint;

        private const float MinElevation = 0.3f; // About 17 degrees; lower suns make shadows too long to be useful
        private static readonly Dictionary<int, Vector3> skyPoints = new Dictionary<int, Vector3>();
        private static bool skyPointsLoaded;
        private static Vector3 smoothedDirection = Vector3.zero;
        private static int smoothedFrame = -1;
        private static GameObject skyMarker;
        private static Coroutine aimRoutine;

        private static string SkyPointsPath => $"{PluginInfo.BaseDirectory}/Shadows/SkyPoints.txt";

        private static int TimeIndex => BetterDayNightManager.instance != null ? BetterDayNightManager.instance.currentTimeIndex : -1;
        private static string TimeName
        {
            get
            {
                string name = BetterDayNightManager.instance != null ? BetterDayNightManager.instance.currentTimeOfDay : null;
                return string.IsNullOrEmpty(name) ? "this time of day" : name.ToLower();
            }
        }
        private static bool IsNight => TimeName.Contains("night");

        /// <summary>Unit vector from the ground towards the sun or moon, smoothed so it doesn't snap when the time changes.</summary>
        public static Vector3 SkyDirection
        {
            get
            {
                if (smoothedFrame == Time.frameCount)
                    return smoothedDirection;

                Vector3 target = TargetSkyDirection();
                smoothedDirection = smoothedDirection == Vector3.zero ? target : Vector3.Slerp(smoothedDirection, target, Time.deltaTime * 2f).normalized;
                smoothedFrame = Time.frameCount;
                return smoothedDirection;
            }
        }

        private static Vector3 TargetSkyDirection()
        {
            LoadSkyPoints();
            int index = TimeIndex;

            if (skyPoints.TryGetValue(index, out Vector3 saved))
                return saved;

            // Next best: where the sun or moon actually is in the sky right now
            if (TryGetDetectedSky(out Vector3 detected))
                return detected;

            // The sun only moves between the sky textures, so the closest saved time is a good stand-in
            if (skyPoints.Count > 0 && index >= 0)
            {
                int count = Math.Max(BetterDayNightManager.TIME_OF_DAY_COUNT, skyPoints.Keys.Max() + 1);
                int closest = skyPoints.Keys.OrderBy(key => Math.Min(Math.Abs(key - index), count - Math.Abs(key - index))).First();
                return skyPoints[closest];
            }

            return EstimatedSkyDirection();
        }

        /// <summary>A rough sun arc from the time of day; at night the moon sits opposite the sun.</summary>
        private static Vector3 EstimatedSkyDirection()
        {
            float time = BetterDayNightManager.instance != null ? BetterDayNightManager.instance.NormalizedTimeOfDay : 0.4f;
            float angle = (time - 0.25f) * Mathf.PI * 2f;
            Vector3 direction = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0.35f);
            if (direction.y < 0f)
                direction = new Vector3(-direction.x, -direction.y, direction.z);

            return ClampElevation(direction);
        }

        private static Vector3 ClampElevation(Vector3 direction)
        {
            direction.Normalize();
            if (direction.y >= MinElevation)
                return direction;

            Vector3 flat = new Vector3(direction.x, 0f, direction.z);
            flat = flat.sqrMagnitude < 0.0001f ? Vector3.forward : flat.normalized;
            return (flat * Mathf.Sqrt(1f - MinElevation * MinElevation) + Vector3.up * MinElevation).normalized;
        }

        /// <summary>Gives you 3 seconds to look at the sun or moon, then saves that direction for the current time of day.</summary>
        public static void AimSkyPoint()
        {
            if (aimRoutine != null)
                CoroutineManager.instance.StopCoroutine(aimRoutine);
            aimRoutine = CoroutineManager.instance.StartCoroutine(AimSkyPointRoutine());
        }

        private static IEnumerator AimSkyPointRoutine()
        {
            string target = IsNight ? "moon" : "sun";
            for (int seconds = 3; seconds > 0; seconds--)
            {
                Notify($"Look at the {target}... {seconds}");
                yield return new WaitForSeconds(1f);
            }

            Transform view = Camera.main != null ? Camera.main.transform : GorillaTagger.Instance.headCollider.transform;
            Vector3 direction = view.forward;
            aimRoutine = null;

            if (direction.y < 0.1f)
            {
                Notify($"You were looking too low. Look up at the {target} and try again.");
                yield break;
            }

            LoadSkyPoints();
            skyPoints[TimeIndex] = ClampElevation(direction);
            SaveSkyPoints();
            smoothedDirection = skyPoints[TimeIndex]; // Snap straight to it so the result is visible right away

            float elevation = Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;
            Notify($"Saved the {target} for {TimeName} ({elevation:0}° up). Set the other times of day as they come round.");
        }

        public static void ClearSkyPoints()
        {
            LoadSkyPoints();
            skyPoints.Clear();
            SaveSkyPoints();
            smoothedDirection = Vector3.zero;
            Notify("Cleared every saved sky point; shadows now follow the estimated sun.");
        }

        public static void SkyPointInfo()
        {
            LoadSkyPoints();
            Vector3 direction = SkyDirection;
            string source = skyPoints.ContainsKey(TimeIndex) ? "saved"
                : TryGetDetectedSky(out _) ? $"found in the sky ({(IsNight ? "moon" : "sun")})"
                : skyPoints.Count > 0 ? "borrowed from the closest saved time" : "estimated (no sun or moon found in the sky)";
            float elevation = Mathf.Asin(direction.y) * Mathf.Rad2Deg;
            float heading = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            Notify($"It's {TimeName}. Sky point is {source}: {elevation:0}° up, heading {heading:0}°. {skyPoints.Count} time(s) saved.");
        }

        /// <summary>Draws a marker in the sky where shadows think the sun or moon is, so it can be lined up.</summary>
        public static void ShowSkyPoint()
        {
            Transform view = Camera.main != null ? Camera.main.transform : GorillaTagger.Instance.headCollider.transform;

            if (skyMarker == null)
            {
                skyMarker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                skyMarker.name = "Seralyth_SkyPoint";
                Object.Destroy(skyMarker.GetComponent<Collider>());

                Renderer renderer = skyMarker.GetComponent<Renderer>();
                renderer.sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            // Kept a fixed distance from your head so it reads as a point in the sky rather than an object
            skyMarker.transform.position = view.position + SkyDirection * 80f;
            skyMarker.transform.localScale = Vector3.one * 2.5f;
            skyMarker.GetComponent<Renderer>().sharedMaterial.SetColor(BaseColorId, IsNight ? new Color(0.7f, 0.8f, 1f) : new Color(1f, 0.85f, 0.3f));
        }

        public static void HideSkyPoint()
        {
            if (skyMarker != null)
                Object.Destroy(skyMarker);
            skyMarker = null;
        }

        private static void LoadSkyPoints()
        {
            if (skyPointsLoaded)
                return;
            skyPointsLoaded = true;

            try
            {
                if (!File.Exists(SkyPointsPath))
                    return;

                foreach (string line in File.ReadAllLines(SkyPointsPath))
                {
                    string[] parts = line.Split(' ');
                    if (parts.Length != 4 || !int.TryParse(parts[0], out int index))
                        continue;

                    if (float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                        float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                        skyPoints[index] = ClampElevation(new Vector3(x, y, z));
                }
            }
            catch (Exception exception)
            {
                LogManager.LogWarning($"Could not load sky points: {exception.Message}");
            }
        }

        private static void SaveSkyPoints()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SkyPointsPath));
                File.WriteAllLines(SkyPointsPath, skyPoints.Select(pair =>
                    string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3}", pair.Key, pair.Value.x, pair.Value.y, pair.Value.z)));
            }
            catch (Exception exception)
            {
                LogManager.LogWarning($"Could not save sky points: {exception.Message}");
            }
        }
        #endregion

        #region Light points
        // Spots you mark on lamps and bulbs; each casts its own shaped shadow away from it on anything nearby
        private const float LightPointRange = 8f;
        private const int MaxLightsPerCaster = 2;
        private const float LightPointOffset = 0.12f; // Placed slightly off the surface you aimed at, so rays start in open air

        private const float DefaultLightBrightness = 7f; // Brightness 7 reaches LightPointRange; range grows in step with brightness
        private const int MinLightBrightness = 1, MaxLightBrightness = 20;

        private struct LightPoint
        {
            public Vector3 position;
            public float brightness;

            /// <summary>How far this light casts shadows: 8 m at brightness 7, about 17 m at 15, and so on.</summary>
            public float Range => LightPointRange * brightness / DefaultLightBrightness;
        }

        private static readonly List<LightPoint> lightPoints = new List<LightPoint>();
        private static int lightBrightness = (int)DefaultLightBrightness; // Used for the next light point you place
        private static readonly List<GameObject> lightMarkers = new List<GameObject>();
        private static bool lightPointsLoaded;
        private static bool lastLightGunTrigger;

        private static string LightPointsPath => $"{PluginInfo.BaseDirectory}/Shadows/LightPoints.txt";

        /// <summary>Aim at a lamp or bulb and pull the trigger to mark it.</summary>
        public static void LightPointGun()
        {
            if (Seralyth.Menu.Main.GetGunInput(false))
            {
                RaycastHit ray = Seralyth.Menu.Main.RenderGun().Ray;
                bool trigger = Seralyth.Menu.Main.GetGunInput(true);

                if (trigger && !lastLightGunTrigger && ray.collider != null)
                    AddLightPoint(ray.point + ray.normal * LightPointOffset);

                lastLightGunTrigger = trigger;
            }
            else
                lastLightGunTrigger = false;
        }

        /// <summary>Hold your right hand where the light is, then press this.</summary>
        public static void AddLightPointAtHand() =>
            AddLightPoint(GorillaTagger.Instance.rightHandTransform.position);

        private static void AddLightPoint(Vector3 position)
        {
            LoadLightPoints();
            LightPoint light = new LightPoint { position = position, brightness = lightBrightness };
            lightPoints.Add(light);
            SaveLightPoints();
            Notify($"Marked a brightness {lightBrightness} light point ({lightPoints.Count} total). Things within {light.Range:0} m of it now cast a shadow away from it.");
        }

        /// <summary>Sets the brightness of the next light point you place. Brighter lights cast shadows from further away.</summary>
        public static void ChangeLightBrightness(bool positive = true)
        {
            lightBrightness += positive ? 1 : -1;
            if (lightBrightness > MaxLightBrightness)
                lightBrightness = MinLightBrightness;
            if (lightBrightness < MinLightBrightness)
                lightBrightness = MaxLightBrightness;

            float range = LightPointRange * lightBrightness / DefaultLightBrightness;
            Seralyth.Menu.Buttons.GetIndex("Change Light Point Brightness").overlapText =
                $"Change Light Point Brightness <color=grey>[</color><color=green>{lightBrightness}</color><color=grey>]</color> <color=grey>({range:0} m)</color>";
        }

        public static void RemoveNearestLightPoint()
        {
            LoadLightPoints();
            Vector3 head = GorillaTagger.Instance.headCollider.transform.position;
            if (lightPoints.Count == 0)
            {
                Notify("There are no light points to remove.");
                return;
            }

            int nearest = Enumerable.Range(0, lightPoints.Count).OrderBy(i => (lightPoints[i].position - head).sqrMagnitude).First();
            float distance = Vector3.Distance(lightPoints[nearest].position, head);
            if (distance > 10f)
            {
                Notify("The closest light point is over 10 m away; walk up to the one you want removed.");
                return;
            }

            lightPoints.RemoveAt(nearest);
            SaveLightPoints();
            Notify($"Removed the light point {distance:0.0} m away. {lightPoints.Count} left.");
        }

        public static void ClearLightPoints()
        {
            LoadLightPoints();
            lightPoints.Clear();
            SaveLightPoints();
            Notify("Cleared every light point.");
        }

        /// <summary>Shows a small glowing ball on each light point.</summary>
        public static void ShowLightPoints()
        {
            LoadLightPoints();

            while (lightMarkers.Count < lightPoints.Count)
            {
                GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                marker.name = "Seralyth_LightPoint";
                Object.Destroy(marker.GetComponent<Collider>());

                Renderer renderer = marker.GetComponent<Renderer>();
                renderer.sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                renderer.sharedMaterial.SetColor(BaseColorId, new Color(1f, 0.9f, 0.5f));
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;

                marker.transform.localScale = Vector3.one * 0.12f;
                lightMarkers.Add(marker);
            }

            while (lightMarkers.Count > lightPoints.Count)
            {
                Object.Destroy(lightMarkers[lightMarkers.Count - 1]);
                lightMarkers.RemoveAt(lightMarkers.Count - 1);
            }

            for (int i = 0; i < lightPoints.Count; i++)
            {
                // Brighter lights get a bigger ball, so you can tell them apart
                lightMarkers[i].transform.position = lightPoints[i].position;
                lightMarkers[i].transform.localScale = Vector3.one * 0.12f * Mathf.Sqrt(lightPoints[i].brightness / DefaultLightBrightness);
            }
        }

        public static void HideLightPoints()
        {
            foreach (GameObject marker in lightMarkers)
                if (marker != null)
                    Object.Destroy(marker);
            lightMarkers.Clear();
        }

        private static void LoadLightPoints()
        {
            if (lightPointsLoaded)
                return;
            lightPointsLoaded = true;

            try
            {
                if (!File.Exists(LightPointsPath))
                    return;

                foreach (string line in File.ReadAllLines(LightPointsPath))
                {
                    string[] parts = line.Split(' ');
                    // "x y z brightness"; points saved before brightness existed have no fourth value and get the default
                    if (parts.Length >= 3 &&
                        float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                    {
                        float brightness = DefaultLightBrightness;
                        if (parts.Length >= 4 && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float saved))
                            brightness = Mathf.Clamp(saved, MinLightBrightness, MaxLightBrightness);
                        lightPoints.Add(new LightPoint { position = new Vector3(x, y, z), brightness = brightness });
                    }
                }
            }
            catch (Exception exception)
            {
                LogManager.LogWarning($"Could not load light points: {exception.Message}");
            }
        }

        private static void SaveLightPoints()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LightPointsPath));
                File.WriteAllLines(LightPointsPath, lightPoints.Select(point =>
                    string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3}", point.position.x, point.position.y, point.position.z, point.brightness)));
            }
            catch (Exception exception)
            {
                LogManager.LogWarning($"Could not save light points: {exception.Message}");
            }
        }
        #endregion

        #region Soft and shaped shadows
        public static bool includeObjects = true;
        public static bool shapedShadows;

        private const float MaxCastHeight = 6f;
        private const float PlayerShadowRadius = 0.55f;
        private const float ObjectRange = 20f;
        private const int MaxObjects = 30;
        private const float MaxOpacity = 0.7f;
        private const float MaxShapedOpacity = 0.65f;

        private static Material blobMaterial;
        private static Material shapedMaterial;
        private static MaterialPropertyBlock propertyBlock;
        private static MaterialPropertyBlock shapedPropertyBlock;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private static readonly Dictionary<int, GameObject> blobs = new Dictionary<int, GameObject>();
        private static readonly HashSet<int> seenThisFrame = new HashSet<int>();
        private static readonly List<int> staleBlobs = new List<int>();

        private static readonly Dictionary<int, Mesh> bakedRigMeshes = new Dictionary<int, Mesh>();
        private static readonly HashSet<int> unbakeableRigs = new HashSet<int>();
        private static readonly Dictionary<(int caster, int light), Mesh> shadowMeshes = new Dictionary<(int, int), Mesh>();
        private static readonly HashSet<(int, int)> shadowMeshesUsed = new HashSet<(int, int)>();
        private static readonly List<(int, int)> staleShadowMeshes = new List<(int, int)>();
        private static readonly List<Color32> whiteColors = new List<Color32>();

        // Scratch lists reused every frame so shadows don't allocate
        private static readonly List<Vector3> localVertices = new List<Vector3>();
        private static readonly List<Vector3> worldVertices = new List<Vector3>();
        private static readonly List<Vector3> projectedVertices = new List<Vector3>();
        private static readonly HashSet<int> castersSeen = new HashSet<int>();
        private static readonly List<int> staleCasters = new List<int>();

        // Layers found on tracked objects and on players, refreshed with the object scan
        private static int objectLayers;
        private static int playerLayers;
        private static readonly List<ShadowLight> lights = new List<ShadowLight>();

        private struct ShadowLight
        {
            public bool isPoint;
            public Vector3 value;   // Direction towards the sun/moon, or the lamp's position
            public float strength;  // 0 to 1
            public float range;     // How far a lamp's shadows reach (point lights only)

            /// <summary>Which way light travels when it passes <paramref name="point"/>.</summary>
            public Vector3 TravelAt(Vector3 point) => isPoint ? (point - value).normalized : -value;
        }

        private static List<(Rigidbody body, float radius, MeshFilter filter)> trackedObjects = new List<(Rigidbody, float, MeshFilter)>();
        private static float nextObjectScan;

        /// <summary>Runs every frame while soft shadows are on.</summary>
        public static void SoftShadows()
        {
            EnsureMaterials();
            seenThisFrame.Clear();
            shadowMeshesUsed.Clear();
            castersSeen.Clear();

            if (Time.time > nextObjectScan)
            {
                // Finding every rigidbody is expensive, so the list is refreshed once a second
                nextObjectScan = Time.time + 1f;
                trackedObjects = includeObjects ? FindMovingObjects() : new List<(Rigidbody, float, MeshFilter)>();
                playerLayers = FindPlayerLayers();
            }

            // Straight down for plain blobs; along the sun or moon for shaped shadows
            Vector3 toLight = shapedShadows ? SkyDirection : Vector3.up;

            foreach (VRRig rig in VRRigCache.ActiveRigs.Append(VRRig.LocalRig).Distinct())
            {
                if (rig == null || !rig.gameObject.activeInHierarchy)
                    continue;

                int id = rig.GetInstanceID();
                if (shapedShadows && TryDrawRigShadow(rig, id, toLight))
                    continue;

                UpdateBlob(id, rig.transform.position, PlayerShadowRadius * rig.transform.lossyScale.x, toLight);
            }

            if (includeObjects)
            {
                foreach ((Rigidbody body, float radius, MeshFilter filter) in trackedObjects)
                {
                    if (body == null || !body.gameObject.activeInHierarchy)
                        continue;

                    if (shapedShadows && TryDrawObjectShadow(body, filter, toLight))
                        continue;

                    UpdateBlob(body.GetInstanceID(), body.worldCenterOfMass, radius, toLight);
                }
            }

            // Remove blobs for players who left, objects that went away, and anything now drawn as a shaped shadow
            staleBlobs.Clear();
            foreach (KeyValuePair<int, GameObject> pair in blobs)
                if (!seenThisFrame.Contains(pair.Key))
                    staleBlobs.Add(pair.Key);

            foreach (int id in staleBlobs)
            {
                Object.Destroy(blobs[id]);
                blobs.Remove(id);
            }

            // Same for shaped shadow meshes (a player who left, or a lamp that's now out of range)
            staleShadowMeshes.Clear();
            foreach ((int, int) key in shadowMeshes.Keys)
                if (!shadowMeshesUsed.Contains(key))
                    staleShadowMeshes.Add(key);

            foreach ((int, int) key in staleShadowMeshes)
            {
                Object.Destroy(shadowMeshes[key]);
                shadowMeshes.Remove(key);
            }

            staleCasters.Clear();
            foreach (int caster in anchorSets.Keys)
                if (!castersSeen.Contains(caster))
                    staleCasters.Add(caster);
            foreach (int caster in staleCasters)
                anchorSets.Remove(caster);
        }

        public static void DisableSoftShadows()
        {
            foreach (GameObject blob in blobs.Values)
                if (blob != null)
                    Object.Destroy(blob);
            blobs.Clear();

            foreach (Mesh mesh in bakedRigMeshes.Values)
                if (mesh != null)
                    Object.Destroy(mesh);
            bakedRigMeshes.Clear();
            unbakeableRigs.Clear();

            foreach (Mesh mesh in shadowMeshes.Values)
                if (mesh != null)
                    Object.Destroy(mesh);
            shadowMeshes.Clear();
            anchorSets.Clear();
            DisposeRayBuffers();

            trackedObjects.Clear();
            nextObjectScan = 0f;
        }

        /// <summary>Finds where a shadow cast from <paramref name="position"/> lands, following the light.</summary>
        private static bool CastToGround(Vector3 position, Vector3 toLight, out RaycastHit hit, out float height)
        {
            // A lower sun means the shadow lands further away, so the ray is lengthened to match
            float maxDistance = MaxCastHeight / Mathf.Max(toLight.y, MinElevation);
            bool found = Physics.Raycast(position, -toLight, out hit, maxDistance, GTPlayer.Instance.locomotionEnabledLayers, QueryTriggerInteraction.Ignore);
            height = found ? Mathf.Clamp01(hit.distance * toLight.y / MaxCastHeight) : 1f;
            return found;
        }

        private static void UpdateBlob(int id, Vector3 position, float radius, Vector3 toLight)
        {
            seenThisFrame.Add(id);

            if (!blobs.TryGetValue(id, out GameObject blob) || blob == null)
            {
                blob = GameObject.CreatePrimitive(PrimitiveType.Quad);
                blob.name = "Seralyth_SoftShadow";
                Object.Destroy(blob.GetComponent<Collider>());

                // Assigned after CreatePrimitive so the menu's ShaderFix patch doesn't restyle it
                Renderer renderer = blob.GetComponent<Renderer>();
                renderer.sharedMaterial = blobMaterial;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;

                blobs[id] = blob;
            }

            if (!CastToGround(position, toLight, out RaycastHit hit, out float height))
            {
                blob.SetActive(false);
                return;
            }

            // Higher objects cast bigger, fainter shadows
            float size = radius * 2f * (1f + height * 0.8f);
            float opacity = MaxOpacity * (1f - height);

            blob.SetActive(true);
            blob.transform.position = hit.point + hit.normal * 0.015f; // Lifted slightly so it doesn't flicker into the ground
            blob.transform.rotation = Quaternion.LookRotation(-hit.normal); // A quad's visible side faces -Z
            blob.transform.localScale = new Vector3(size, size, 1f);

            propertyBlock ??= new MaterialPropertyBlock();
            propertyBlock.SetColor(BaseColorId, new Color(0f, 0f, 0f, opacity));
            blob.GetComponent<Renderer>().SetPropertyBlock(propertyBlock);
        }

        /// <summary>
        /// Draws the rig's body mesh, in its current pose, wrapped onto whatever it's cast on: once for the sun/moon
        /// and once for each nearby light point. Returns false if the body can't be read, so a blob is used instead.
        /// </summary>
        private static bool TryDrawRigShadow(VRRig rig, int id, Vector3 toLight)
        {
            if (shapedMaterial == null || unbakeableRigs.Contains(id))
                return false;

            SkinnedMeshRenderer skin = rig.mainSkin;
            if (skin == null || skin.sharedMesh == null)
                return false;

            if (!bakedRigMeshes.TryGetValue(id, out Mesh baked) || baked == null)
            {
                baked = new Mesh { name = "Seralyth_ShadowBake" };
                bakedRigMeshes[id] = baked;
            }

            try
            {
                skin.BakeMesh(baked, true);
            }
            catch (Exception exception)
            {
                LogManager.LogWarning($"Shaped shadows can't read a player's body ({exception.Message}); using a soft shadow for them.");
                unbakeableRigs.Add(id);
                return false;
            }

            if (baked.vertexCount == 0)
            {
                unbakeableRigs.Add(id);
                return false;
            }

            // The baked mesh already includes the renderer's scale, so only position and rotation are applied
            baked.GetVertices(localVertices);
            ToWorld(Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one));

            // Players land on the world and on objects, but not on players, so a body never shades itself
            int receivers = GTPlayer.Instance.locomotionEnabledLayers | objectLayers;
            DrawForEachLight(id, baked, rig.transform.position, 0.25f * rig.transform.lossyScale.x, null, receivers, toLight);
            return true;
        }

        private static bool TryDrawObjectShadow(Rigidbody body, MeshFilter filter, Vector3 toLight)
        {
            if (shapedMaterial == null || filter == null)
                return false;

            Mesh source = filter.sharedMesh;
            if (source == null || !source.isReadable || source.vertexCount > 20000)
                return false;

            source.GetVertices(localVertices);
            ToWorld(filter.transform.localToWorldMatrix);

            Renderer renderer = filter.GetComponent<Renderer>();
            Bounds bounds = renderer != null ? renderer.bounds : new Bounds(body.worldCenterOfMass, Vector3.one * 0.2f);

            // Objects can also shade players (a ball between you and the sun lands on your hitbox)
            int receivers = GTPlayer.Instance.locomotionEnabledLayers | objectLayers | playerLayers;
            DrawForEachLight(body.GetInstanceID(), source, body.worldCenterOfMass, bounds.extents.magnitude * 0.5f, bounds, receivers, toLight);
            return true;
        }

        private static void ToWorld(Matrix4x4 model)
        {
            worldVertices.Clear();
            for (int i = 0; i < localVertices.Count; i++)
                worldVertices.Add(model.MultiplyPoint3x4(localVertices[i]));
        }

        /// <summary>Casts one shadow per light: the sky point, plus the closest light points in range.</summary>
        private static void DrawForEachLight(int casterId, Mesh template, Vector3 center, float radius, Bounds? ownBounds, int receivers, Vector3 toLight)
        {
            GatherLights(center, toLight);
            AnchorSet anchors = GetAnchors(casterId, template);
            castersSeen.Add(casterId);

            for (int index = 0; index < lights.Count; index++)
            {
                ShadowLight light = lights[index];

                // Something between this caster and the light (a roof, a tree, a ball) means it's already in shade
                (int, int) key = (casterId, index);
                shadowMeshesUsed.Add(key); // Kept even while blocked, so walking out from cover doesn't rebuild it

                float lit = LitFraction(center, radius, light, casterId);
                if (lit <= 0.01f)
                    continue;

                if (!shadowMeshes.TryGetValue(key, out Mesh output) || output == null || output.vertexCount != template.vertexCount)
                {
                    if (output != null)
                        Object.Destroy(output);

                    // Same vertices as the body; positions and triangles are rewritten each frame
                    output = Object.Instantiate(template);
                    output.name = "Seralyth_ShapedShadow";
                    output.MarkDynamic();
                    PaintWhite(output);
                    shadowMeshes[key] = output;
                }

                if (ProjectOntoHitboxes(center, light, anchors, ownBounds, receivers, output, out float height))
                    DrawFlattened(output, Matrix4x4.identity, MaxShapedOpacity * (1f - height) * light.strength * lit);
            }
        }

        private static void GatherLights(Vector3 center, Vector3 toLight)
        {
            lights.Clear();
            lights.Add(new ShadowLight { isPoint = false, value = toLight, strength = SkyLightStrength });

            LoadLightPoints();
            foreach (LightPoint point in lightPoints
                .Where(point => (point.position - center).sqrMagnitude < point.Range * point.Range)
                .OrderBy(point => (point.position - center).sqrMagnitude)
                .Take(MaxLightsPerCaster))
            {
                float distance = Vector3.Distance(point.position, center);
                if (distance < 0.25f)
                    continue; // Standing inside the lamp; there's no sensible shadow

                lights.Add(new ShadowLight { isPoint = true, value = point.position, range = point.Range, strength = 1f - distance / point.Range });
            }
        }

        #region Light blocking
        private const float SkyCheckDistance = 150f;

        /// <summary>
        /// How much of the caster can see the light, from 0 (fully blocked) to 1. Five rays are sent towards the light
        /// from the middle and edges of the caster, so a shadow fades out as you walk under cover instead of popping.
        /// </summary>
        private static float LitFraction(Vector3 center, float radius, ShadowLight light, int casterId)
        {
            Vector3 toward = -light.TravelAt(center);
            Vector3 side = Vector3.Cross(toward, Mathf.Abs(toward.y) > 0.9f ? Vector3.forward : Vector3.up).normalized * radius;
            Vector3 up = Vector3.Cross(side, toward).normalized * radius;
            int blockers = GTPlayer.Instance.locomotionEnabledLayers | objectLayers;

            int open = 0;
            for (int i = 0; i < 5; i++)
            {
                Vector3 origin = center + (i == 1 ? side : i == 2 ? -side : i == 3 ? up : i == 4 ? -up : Vector3.zero);
                Vector3 direction = light.isPoint ? light.value - origin : toward;
                float distance = light.isPoint ? direction.magnitude - 0.15f : SkyCheckDistance; // Stop just short of the lamp itself
                if (distance <= 0f || !Physics.Raycast(origin, direction.normalized, out RaycastHit hit, distance, blockers, QueryTriggerInteraction.Ignore)
                    || (hit.rigidbody != null && hit.rigidbody.GetInstanceID() == casterId) // An object doesn't block its own light
                    || IsPlayerHitbox(hit.collider)) // Nor does your own head, or another gorilla
                    open++;
            }

            return open / 5f;
        }

        private static bool IsPlayerHitbox(Collider collider) =>
            collider.transform.IsChildOf(GTPlayer.Instance.transform) || collider.GetComponentInParent<VRRig>() != null;
        #endregion

        #region Projection onto hitboxes
        private const int MaxAnchors = 160;

        /// <summary>
        /// A spread-out subset of a mesh's vertices that rays are cast from, and which of them each vertex follows.
        /// Casting from every vertex would be thousands of rays per player; this keeps it to at most 160.
        /// </summary>
        private class AnchorSet
        {
            public int vertexCount;
            public int[] anchors;        // Vertex index of each anchor
            public int[] follows;        // For each vertex, which anchor it follows
            public List<int>[] triangles; // The source triangles, per submesh
        }

        private static readonly Dictionary<int, AnchorSet> anchorSets = new Dictionary<int, AnchorSet>();
        private static readonly List<int> keptTriangles = new List<int>();
        private static readonly List<bool> vertexValid = new List<bool>();
        private static NativeArray<RaycastCommand> rayCommands;
        private static NativeArray<RaycastHit> rayHits;

        private static AnchorSet GetAnchors(int casterId, Mesh template)
        {
            int count = worldVertices.Count;
            if (anchorSets.TryGetValue(casterId, out AnchorSet set) && set.vertexCount == count)
                return set;

            set = new AnchorSet { vertexCount = count };

            // Farthest-point sampling: each new anchor is the vertex furthest from all the anchors so far
            int anchorCount = Mathf.Min(MaxAnchors, count);
            set.anchors = new int[anchorCount];
            float[] closest = new float[count];
            for (int i = 0; i < count; i++)
                closest[i] = float.MaxValue;

            int next = 0;
            for (int a = 0; a < anchorCount; a++)
            {
                set.anchors[a] = next;
                Vector3 anchor = localVertices[next];
                float furthest = -1f;
                for (int i = 0; i < count; i++)
                {
                    float distance = (localVertices[i] - anchor).sqrMagnitude;
                    if (distance < closest[i])
                        closest[i] = distance;
                    if (closest[i] > furthest)
                    {
                        furthest = closest[i];
                        next = i;
                    }
                }
            }

            set.follows = new int[count];
            for (int i = 0; i < count; i++)
            {
                float best = float.MaxValue;
                for (int a = 0; a < anchorCount; a++)
                {
                    float distance = (localVertices[i] - localVertices[set.anchors[a]]).sqrMagnitude;
                    if (distance < best)
                    {
                        best = distance;
                        set.follows[i] = a;
                    }
                }
            }

            set.triangles = new List<int>[template.subMeshCount];
            for (int submesh = 0; submesh < template.subMeshCount; submesh++)
            {
                set.triangles[submesh] = new List<int>();
                template.GetTriangles(set.triangles[submesh], submesh);
            }

            anchorSets[casterId] = set;
            return set;
        }

        /// <summary>
        /// Casts a ray from each anchor along the light onto the real colliders (floors, walls, objects, players), then
        /// puts every vertex on the surface its anchor hit. Triangles that tear across a gap (a ledge, the edge of a
        /// ball) are dropped rather than stretched, which is what kept the old shadow from looking warped.
        /// </summary>
        private static bool ProjectOntoHitboxes(Vector3 center, ShadowLight light, AnchorSet set, Bounds? ownBounds, int receivers, Mesh output, out float height)
        {
            height = 1f;
            float maxDistance = light.isPoint ? MaxCastHeight * 1.5f : MaxCastHeight / Mathf.Max(light.value.y, MinElevation);
            int anchorCount = set.anchors.Length;

            if (!rayCommands.IsCreated || rayCommands.Length < anchorCount)
            {
                DisposeRayBuffers();
                rayCommands = new NativeArray<RaycastCommand>(MaxAnchors, Allocator.Persistent);
                rayHits = new NativeArray<RaycastHit>(MaxAnchors, Allocator.Persistent);
            }

            QueryParameters query = new QueryParameters(receivers, false, QueryTriggerInteraction.Ignore, false);
            for (int a = 0; a < anchorCount; a++)
            {
                Vector3 origin = worldVertices[set.anchors[a]];
                Vector3 travel = light.TravelAt(origin);
                rayCommands[a] = new RaycastCommand(origin + travel * ExitDistance(origin, travel, ownBounds), travel, query, maxDistance);
            }

            // Run on Unity's worker threads, then wait; it's still far quicker than 160 separate raycasts
            RaycastCommand.ScheduleBatch(rayCommands.GetSubArray(0, anchorCount), rayHits.GetSubArray(0, anchorCount), 16, 1).Complete();

            int hits = 0;
            float totalDistance = 0f;
            for (int a = 0; a < anchorCount; a++)
            {
                if (rayHits[a].collider == null)
                    continue;
                hits++;
                totalDistance += rayHits[a].distance;
            }

            if (hits == 0)
                return false; // Nothing behind the caster to land on

            height = Mathf.Clamp01(totalDistance / hits * (light.isPoint ? 1f : light.value.y) / MaxCastHeight);

            // Each vertex slides along its own light ray onto the surface its anchor hit
            int count = worldVertices.Count;
            projectedVertices.Clear();
            vertexValid.Clear();
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = rayHits[set.follows[i]];
                Vector3 vertex = worldVertices[i];

                if (hit.collider == null)
                {
                    projectedVertices.Add(vertex);
                    vertexValid.Add(false);
                    continue;
                }

                Vector3 travel = light.TravelAt(vertex);
                float facing = Vector3.Dot(hit.normal, travel);
                Vector3 point;
                if (facing < -0.05f)
                    point = vertex + travel * (Vector3.Dot(hit.normal, hit.point - vertex) / facing);
                else
                {
                    // The surface is edge-on to the light; keep the vertex's offset from its anchor, flattened onto it
                    Vector3 offset = vertex - worldVertices[set.anchors[set.follows[i]]];
                    point = hit.point + offset - hit.normal * Vector3.Dot(hit.normal, offset);
                }

                point += hit.normal * 0.012f; // Lifted so it doesn't flicker into the surface
                projectedVertices.Add(point);
                vertexValid.Add(true);
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }

            output.SetVertices(projectedVertices);

            // Keep triangles whose corners all landed and didn't get pulled far apart
            float stretchLimit = light.isPoint ? 6f : 1.5f / Mathf.Max(light.value.y, MinElevation);
            for (int submesh = 0; submesh < set.triangles.Length && submesh < output.subMeshCount; submesh++)
            {
                List<int> source = set.triangles[submesh];
                keptTriangles.Clear();

                for (int t = 0; t + 2 < source.Count; t += 3)
                {
                    int a = source[t], b = source[t + 1], c = source[t + 2];
                    if (!vertexValid[a] || !vertexValid[b] || !vertexValid[c])
                        continue;

                    if (Torn(a, b, stretchLimit) || Torn(b, c, stretchLimit) || Torn(c, a, stretchLimit))
                        continue;

                    keptTriangles.Add(a);
                    keptTriangles.Add(b);
                    keptTriangles.Add(c);
                }

                output.SetTriangles(keptTriangles, submesh, false);
            }

            output.bounds = new Bounds((min + max) * 0.5f, max - min + Vector3.one * 0.05f);
            return true;
        }

        private static bool Torn(int a, int b, float stretchLimit)
        {
            float original = (worldVertices[a] - worldVertices[b]).magnitude;
            float projected = (projectedVertices[a] - projectedVertices[b]).magnitude;
            return projected > original * stretchLimit + 0.06f;
        }

        /// <summary>How far a ray from <paramref name="origin"/> has to go to leave the caster, so objects don't shade themselves.</summary>
        private static float ExitDistance(Vector3 origin, Vector3 travel, Bounds? ownBounds)
        {
            if (ownBounds == null)
                return 0f;

            Bounds bounds = ownBounds.Value;
            float span = bounds.size.magnitude + 0.1f;
            Ray back = new Ray(origin + travel * span, -travel);
            return bounds.IntersectRay(back, out float entry) ? Mathf.Max(0f, span - entry) + 0.01f : 0f;
        }

        private static void DisposeRayBuffers()
        {
            if (rayCommands.IsCreated)
                rayCommands.Dispose();
            if (rayHits.IsCreated)
                rayHits.Dispose();
        }
        #endregion

        private static void DrawFlattened(Mesh mesh, Matrix4x4 matrix, float opacity)
        {
            if (opacity <= 0.01f)
                return;

            shapedPropertyBlock ??= new MaterialPropertyBlock();
            shapedPropertyBlock.SetColor(ColorId, new Color(0f, 0f, 0f, opacity));

            for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                Graphics.DrawMesh(mesh, matrix, shapedMaterial, 0, null, submesh, shapedPropertyBlock, false, false);
        }

        /// <summary>The shadow shader multiplies by vertex colour, so meshes get solid white colours to stay fully dark.</summary>
        private static void PaintWhite(Mesh mesh)
        {
            int count = mesh.vertexCount;
            while (whiteColors.Count < count)
                whiteColors.Add(new Color32(255, 255, 255, 255));
            mesh.SetColors(whiteColors, 0, count);
        }

        /// <summary>Nearby physics objects small enough to cast a sensible shadow, excluding players.</summary>
        private static List<(Rigidbody, float, MeshFilter)> FindMovingObjects()
        {
            Vector3 origin = GorillaTagger.Instance.bodyCollider.transform.position;
            List<(Rigidbody body, float radius, MeshFilter filter, float distance)> candidates = new List<(Rigidbody, float, MeshFilter, float)>();
            int layers = 0;

            foreach (Rigidbody body in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
            {
                if (body == null || body.isKinematic || body == GorillaTagger.Instance.rigidbody || body.GetComponentInParent<VRRig>() != null)
                    continue;

                float distance = Vector3.Distance(body.worldCenterOfMass, origin);
                if (distance > ObjectRange)
                    continue;

                Renderer renderer = body.GetComponentInChildren<Renderer>();
                if (renderer == null || !renderer.enabled)
                    continue;

                Vector3 extents = renderer.bounds.extents;
                float radius = Mathf.Max(extents.x, extents.z);
                if (radius < 0.03f || radius > 1.5f)
                    continue;

                candidates.Add((body, radius, renderer.GetComponent<MeshFilter>(), distance));
                foreach (Collider collider in body.GetComponentsInChildren<Collider>())
                    if (!collider.isTrigger)
                        layers |= 1 << collider.gameObject.layer;
            }
            objectLayers = layers;

            return candidates.OrderBy(candidate => candidate.distance)
                .Take(MaxObjects)
                .Select(candidate => (candidate.body, candidate.radius, candidate.filter))
                .ToList();
        }

        /// <summary>The layers of players' solid hitboxes, so objects can cast shadows onto them.</summary>
        private static int FindPlayerLayers()
        {
            int layers = 0;
            if (GorillaTagger.Instance.bodyCollider != null)
                layers |= 1 << GorillaTagger.Instance.bodyCollider.gameObject.layer;
            if (GorillaTagger.Instance.headCollider != null)
                layers |= 1 << GorillaTagger.Instance.headCollider.gameObject.layer;

            foreach (VRRig rig in VRRigCache.ActiveRigs)
                if (rig != null)
                    foreach (Collider collider in rig.GetComponentsInChildren<Collider>())
                        if (!collider.isTrigger)
                            layers |= 1 << collider.gameObject.layer;

            return layers;
        }

        private static void EnsureMaterials()
        {
            if (blobMaterial == null)
            {
                blobMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                blobMaterial.SetTexture("_BaseMap", CreateSoftCircle(64));
                blobMaterial.SetColor(BaseColorId, new Color(0f, 0f, 0f, MaxOpacity));

                // Transparent, no depth writes, drawn after opaque geometry
                blobMaterial.SetFloat("_Surface", 1);
                blobMaterial.SetFloat("_Blend", 0);
                blobMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                blobMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                blobMaterial.SetFloat("_ZWrite", 0);
                blobMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                blobMaterial.renderQueue = (int)RenderQueue.Transparent;
            }

            if (shapedMaterial == null)
            {
                // UI/Default ships with every Unity game and, unlike URP's shaders, exposes stencil settings. The stencil
                // stops a flattened mesh's overlapping triangles (arms over chest, etc.) from darkening the same spot twice.
                Shader shader = Shader.Find("UI/Default");
                if (shader == null)
                {
                    LogManager.LogWarning("UI/Default shader not found; shaped shadows fall back to soft shadows.");
                    return;
                }

                shapedMaterial = new Material(shader) { name = "Seralyth_ShapedShadow" };
                shapedMaterial.SetColor(ColorId, new Color(0f, 0f, 0f, MaxShapedOpacity));
                shapedMaterial.SetFloat("_Stencil", 64);
                shapedMaterial.SetFloat("_StencilComp", (float)CompareFunction.NotEqual);
                shapedMaterial.SetFloat("_StencilOp", (float)StencilOp.Replace);
                shapedMaterial.SetFloat("_StencilReadMask", 64);
                shapedMaterial.SetFloat("_StencilWriteMask", 64);
                shapedMaterial.SetFloat("_ColorMask", 15);
                shapedMaterial.SetFloat("unity_GUIZTestMode", (float)CompareFunction.LessEqual); // Hidden behind walls
                shapedMaterial.renderQueue = (int)RenderQueue.Transparent - 10;
            }
        }

        /// <summary>A white circle that fades to transparent at the edges; tinted black by the material colour.</summary>
        private static Texture2D CreateSoftCircle(int size)
        {
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            float center = (size - 1) / 2f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = Mathf.Sqrt((x - center) * (x - center) + (y - center) * (y - center)) / center;
                    float alpha = Mathf.Clamp01(1f - distance);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha * alpha * (3f - 2f * alpha))); // Smooth falloff
                }
            }

            texture.Apply();
            return texture;
        }
        #endregion

        #region Realtime shadows
        private static Light sun;
        private static bool createdSun;
        private static LightShadows previousSunShadows;
        private static Quaternion previousSunRotation;
        private static float previousShadowDistance;
        private static object previousMainLightShadowsSupported;
        private static readonly Dictionary<Renderer, ShadowCastingMode> previousCastingModes = new Dictionary<Renderer, ShadowCastingMode>();
        private static float nextRendererScan;

        // URP doesn't expose a setter for this, so it's changed by reflection and restored on disable
        private static readonly FieldInfo MainLightShadowsSupportedField =
            typeof(UniversalRenderPipelineAsset).GetField("m_MainLightShadowsSupported", BindingFlags.Instance | BindingFlags.NonPublic);

        public static void EnableRealtimeShadows()
        {
            UniversalRenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (pipeline == null)
            {
                Notify("This game version doesn't use URP; realtime shadows aren't available.");
                return;
            }

            previousShadowDistance = pipeline.shadowDistance;
            pipeline.shadowDistance = 30f;

            if (MainLightShadowsSupportedField != null)
            {
                previousMainLightShadowsSupported = MainLightShadowsSupportedField.GetValue(pipeline);
                MainLightShadowsSupportedField.SetValue(pipeline, true);
            }
            else
                LogManager.LogWarning("Could not find URP's main light shadow setting; shadows may not appear.");

            sun = Object.FindObjectsByType<Light>(FindObjectsSortMode.None)
                .Where(light => light.type == LightType.Directional && light.isActiveAndEnabled)
                .OrderByDescending(light => light.intensity)
                .FirstOrDefault();

            createdSun = sun == null;
            if (createdSun)
            {
                // Most maps are baked with no realtime sun; a dim one is added so there's something to cast shadows
                sun = new GameObject("Seralyth_ShadowSun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 0.35f;
                Notify("No realtime sun on this map, so a dim one was added. Shadows only show on surfaces that support them.");
            }

            previousSunRotation = sun.transform.rotation;
            previousSunShadows = sun.shadows;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.8f;
            nextRendererScan = 0f;
        }

        /// <summary>Keeps the sun aimed from the sky point, and makes players cast shadows (new ones picked up once a second).</summary>
        public static void RealtimeShadows()
        {
            if (sun == null)
                return;

            // A map's own sun is only moved once you've set a sky point; the added one always follows it
            LoadSkyPoints();
            if (createdSun || skyPoints.Count > 0)
                sun.transform.rotation = Quaternion.LookRotation(-SkyDirection);

            if (Time.time < nextRendererScan)
                return;

            nextRendererScan = Time.time + 1f;
            foreach (VRRig rig in VRRigCache.ActiveRigs.Append(VRRig.LocalRig).Distinct())
            {
                if (rig == null)
                    continue;

                foreach (Renderer renderer in rig.GetComponentsInChildren<Renderer>())
                {
                    if (renderer == null || previousCastingModes.ContainsKey(renderer))
                        continue;

                    previousCastingModes[renderer] = renderer.shadowCastingMode;
                    renderer.shadowCastingMode = ShadowCastingMode.On;
                }
            }
        }

        public static void DisableRealtimeShadows()
        {
            foreach (KeyValuePair<Renderer, ShadowCastingMode> pair in previousCastingModes)
                if (pair.Key != null)
                    pair.Key.shadowCastingMode = pair.Value;
            previousCastingModes.Clear();

            if (sun != null)
            {
                if (createdSun)
                    Object.Destroy(sun.gameObject);
                else
                {
                    sun.shadows = previousSunShadows;
                    sun.transform.rotation = previousSunRotation;
                }
            }
            sun = null;

            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)
            {
                pipeline.shadowDistance = previousShadowDistance;
                if (MainLightShadowsSupportedField != null && previousMainLightShadowsSupported != null)
                    MainLightShadowsSupportedField.SetValue(pipeline, previousMainLightShadowsSupported);
            }
        }
        #endregion

        private static void Notify(string message) =>
            NotificationManager.SendNotification($"<color=grey>[</color><color=purple>SHADOWS</color><color=grey>]</color> {message}");
    }
}
