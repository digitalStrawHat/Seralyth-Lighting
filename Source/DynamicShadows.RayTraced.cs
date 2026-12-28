/*
 * Seralyth Lighting  Source/DynamicShadows.RayTraced.cs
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

using Seralyth.Mods;
using Seralyth.Managers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace SeralythLighting
{
    /// <summary>
    /// Ray traced shadows. A full-screen shader (built in the ShaderBundle Unity project) traces a ray from every pixel
    /// towards the sun/moon and nearby light points, against capsules that follow each gorilla's skeleton and spheres for
    /// nearby objects. Runs on DirectX 11, so it works with SteamVR. Local only.
    /// </summary>
    public static partial class DynamicShadows
    {
        private const int MaxCapsules = 320;   // Must match the shader
        private const int MaxGroups = 48;
        private const int MaxTracedLights = 4;
        private const float TracedOpacity = 0.7f;
        private const float TracedDistance = 30f;
        private const float SunSoftness = 0.06f;   // How fast the edge blurs per metre between caster and surface
        private const float LampSoftness = 0.12f;  // Lamps are close, so they blur faster than the sun
        private const float FadeRange = 5f;        // A caster this far above a surface casts no visible shadow

        private static AssetBundle shaderBundle;
        private static Material tracedMaterial;
        private static TracedShadowPass tracedPass;
        private static bool tracingSubscribed;

        private static readonly Vector4[] capsuleData = new Vector4[MaxCapsules * 2];
        private static readonly Vector4[] groupBounds = new Vector4[MaxGroups];
        private static readonly Vector4[] groupRanges = new Vector4[MaxGroups];
        private static readonly Vector4[] groupLit = new Vector4[MaxGroups];
        private static readonly Vector4[] tracedLights = new Vector4[MaxTracedLights];
        private static readonly Vector4[] tracedLightParams = new Vector4[MaxTracedLights];
        private static readonly List<ShadowLight> tracedLightList = new List<ShadowLight>();

        private static List<(Rigidbody body, float radius, MeshFilter filter)> tracedObjects = new List<(Rigidbody, float, MeshFilter)>();
        private static float nextTracedScan;

        private const string StereoKeyword = "SERALYTH_STEREO_INSTANCING";
        private static readonly int CapsulesId = Shader.PropertyToID("_Capsules");
        private static readonly int GroupBoundsId = Shader.PropertyToID("_GroupBounds");
        private static readonly int GroupRangesId = Shader.PropertyToID("_GroupRanges");
        private static readonly int GroupLitId = Shader.PropertyToID("_GroupLit");
        private static readonly int GroupCountId = Shader.PropertyToID("_GroupCount");
        private static readonly int LightsId = Shader.PropertyToID("_Lights");
        private static readonly int LightParamsId = Shader.PropertyToID("_LightParams");
        private static readonly int LightCountId = Shader.PropertyToID("_LightCount");
        private static readonly int ShadowOpacityId = Shader.PropertyToID("_ShadowOpacity");
        private static readonly int MaxDistanceId = Shader.PropertyToID("_MaxDistance");
        private static readonly int FadeRangeId = Shader.PropertyToID("_FadeRange");

        public static void EnableRayTracedShadows()
        {
            Shader shader = LoadTracedShader();
            if (shader == null)
                return;

            if (!shader.isSupported)
            {
                Notify("Your graphics card or settings can't run the ray traced shadow shader.");
                return;
            }

            tracedMaterial = new Material(shader) { name = "Seralyth_RayTracedShadows" };
            tracedPass = new TracedShadowPass(tracedMaterial);

            if (!tracingSubscribed)
            {
                RenderPipelineManager.beginCameraRendering += EnqueueTracedPass;
                tracingSubscribed = true;
            }

            nextTracedScan = 0f;
            Notify("Ray traced shadows on. Turn off Soft Shadows to avoid doubled shadows.");
        }

        public static void DisableRayTracedShadows()
        {
            if (tracingSubscribed)
            {
                RenderPipelineManager.beginCameraRendering -= EnqueueTracedPass;
                tracingSubscribed = false;
            }

            if (tracedMaterial != null)
                Object.Destroy(tracedMaterial);
            tracedMaterial = null;
            tracedPass = null;
            tracedObjects.Clear();
        }

        private static Shader LoadTracedShader() => LoadBundleShader("SeralythRayTracedShadows");

        /// <summary>Loads one of the menu's custom shaders from the embedded shader bundle (built in ShaderBundle/).</summary>
        private static Shader LoadBundleShader(string assetName)
        {
            if (shaderBundle == null)
            {
                using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SeralythLighting.seralythshaders");
                if (stream == null)
                {
                    Notify("The ray tracing shader isn't in this build of the menu.");
                    return null;
                }

                shaderBundle = AssetBundle.LoadFromStream(stream);
                if (shaderBundle == null)
                {
                    Notify("The ray tracing shader couldn't be loaded. It may have been built with the wrong Unity version.");
                    return null;
                }
            }

            Shader shader = shaderBundle.LoadAsset<Shader>(assetName);
            if (shader == null)
                Notify($"The shader bundle loaded, but {assetName} wasn't in it.");
            return shader;
        }

        /// <summary>
        /// The cameras whose picture the player sees: the headset in VR, and on PC the "Shoulder Camera" that draws the
        /// desktop window (it isn't Camera.main, which is why effects used to be missing in PC-only play). Mirrors and
        /// other cameras are left out so they don't pay for the effects.
        /// </summary>
        private static bool IsPlayerViewCamera(Camera camera)
        {
            if (camera.cameraType != CameraType.Game)
                return false;

            if (camera.stereoEnabled || camera == Camera.main)
                return true;

            if (Seralyth.Menu.Main.TPC == null)
            {
                GameObject shoulder = GameObject.Find("Shoulder Camera");
                if (shoulder != null)
                    Seralyth.Menu.Main.TPC = shoulder.GetComponent<Camera>();
            }

            return camera == Seralyth.Menu.Main.TPC;
        }

        /// <summary>Adds the shadow pass to the cameras the player looks through.</summary>
        private static void EnqueueTracedPass(ScriptableRenderContext context, Camera camera)
        {
            if (tracedPass == null || !IsPlayerViewCamera(camera))
                return;

            // Gorilla Tag's SteamVR setup draws both eyes in one pass (single-pass instanced)
            if (camera.stereoEnabled)
                tracedMaterial.EnableKeyword(StereoKeyword);
            else
                tracedMaterial.DisableKeyword(StereoKeyword);

            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            if (data != null && data.scriptableRenderer != null)
                data.scriptableRenderer.EnqueuePass(tracedPass);
        }

        /// <summary>Runs every frame: gathers casters and lights and hands them to the shader.</summary>
        public static void RayTracedShadows()
        {
            if (tracedMaterial == null)
                return;

            Vector3 head = GorillaTagger.Instance.headCollider.transform.position;

            if (Time.time > nextTracedScan)
            {
                nextTracedScan = Time.time + 1f;
                tracedObjects = FindMovingObjects();
            }

            // Lights: the sky point, plus the closest light points to you
            tracedLightList.Clear();
            tracedLightList.Add(new ShadowLight { isPoint = false, value = SkyDirection, strength = SkyLightStrength });
            LoadLightPoints();
            foreach (LightPoint point in lightPoints
                .Where(point => Vector3.Distance(point.position, head) < point.Range + TracedDistance * 0.5f)
                .OrderBy(point => (point.position - head).sqrMagnitude)
                .Take(MaxTracedLights - 1))
                tracedLightList.Add(new ShadowLight { isPoint = true, value = point.position, range = point.Range, strength = 1f });

            for (int l = 0; l < MaxTracedLights; l++)
            {
                if (l < tracedLightList.Count)
                {
                    ShadowLight light = tracedLightList[l];
                    tracedLights[l] = new Vector4(light.value.x, light.value.y, light.value.z, light.isPoint ? 1f : 0f);
                    tracedLightParams[l] = new Vector4(light.strength, light.isPoint ? light.range : LightPointRange, light.isPoint ? LampSoftness : SunSoftness * SkySoftnessScale, 0f);
                }
                else
                {
                    tracedLights[l] = Vector4.zero;
                    tracedLightParams[l] = Vector4.zero;
                }
            }

            // Casters: every gorilla near you, then nearby objects
            int capsules = 0, groups = 0;
            foreach (VRRig rig in VRRigCache.ActiveRigs.Append(VRRig.LocalRig).Distinct()
                .Where(rig => rig != null && rig.gameObject.activeInHierarchy)
                .OrderBy(rig => (rig.transform.position - head).sqrMagnitude))
            {
                if (groups >= MaxGroups || Vector3.Distance(rig.transform.position, head) > TracedDistance + 5f)
                    break;

                AddRigCapsules(rig, ref capsules, ref groups);
            }

            foreach ((Rigidbody body, float radius, MeshFilter _) in tracedObjects)
            {
                if (groups >= MaxGroups || capsules >= MaxCapsules)
                    break;
                if (body == null || !body.gameObject.activeInHierarchy)
                    continue;

                Vector3 center = body.worldCenterOfMass;
                int first = capsules;
                SetCapsule(capsules++, center, center, radius * 0.8f);
                FinishGroup(groups++, first, capsules, center, radius * 0.8f, body.GetInstanceID());
            }

            for (int g = groups; g < MaxGroups; g++)
                groupRanges[g] = groupBounds[g] = groupLit[g] = Vector4.zero;

            tracedMaterial.SetVectorArray(CapsulesId, capsuleData);
            tracedMaterial.SetVectorArray(GroupBoundsId, groupBounds);
            tracedMaterial.SetVectorArray(GroupRangesId, groupRanges);
            tracedMaterial.SetVectorArray(GroupLitId, groupLit);
            tracedMaterial.SetInt(GroupCountId, groups);
            tracedMaterial.SetVectorArray(LightsId, tracedLights);
            tracedMaterial.SetVectorArray(LightParamsId, tracedLightParams);
            tracedMaterial.SetInt(LightCountId, tracedLightList.Count);
            tracedMaterial.SetFloat(ShadowOpacityId, TracedOpacity);
            tracedMaterial.SetFloat(MaxDistanceId, TracedDistance);
            tracedMaterial.SetFloat(FadeRangeId, FadeRange);
        }

        private static void AddRigCapsules(VRRig rig, ref int capsules, ref int groups)
        {
            SkinnedMeshRenderer skin = rig.mainSkin;
            if (skin == null)
                return;

            Transform[] bones = skin.bones;
            RigShape shape = GetRigShape(skin);
            if (bones == null || shape == null || capsules + shape.capsules.Length > MaxCapsules)
                return;

            float scale = skin.transform.lossyScale.x;
            int first = capsules;
            Vector3 sum = Vector3.zero;
            int points = 0;
            outsideBones.Clear();

            foreach ((int a, int b, float radius) in shape.capsules)
            {
                if (a >= bones.Length || b >= bones.Length || bones[a] == null || bones[b] == null)
                    continue;

                Vector3 pa = bones[a].position, pb = bones[b].position;
                if (a == b && shape.sphereCentres.TryGetValue(a, out Vector3 centre))
                    pa = pb = bones[a].localToWorldMatrix.MultiplyPoint3x4(centre);
                else
                {
                    pa = KeepOutsideSurfaces(a, pa);
                    pb = KeepOutsideSurfaces(b, pb);
                }

                // No piece thicker than about half its real length, measured in the current pose. The rest pose stored in
                // the mesh can be very different (the thumb base measured 7 cm thick on a 4.7 cm bone, a paw-sized ball)
                float worldRadius = radius * scale;
                if (a != b)
                    worldRadius = Mathf.Min(worldRadius, Mathf.Max(Vector3.Distance(pa, pb) * 0.45f, 0.012f));

                SetCapsule(capsules++, pa, pb, worldRadius);
                sum += pa + pb;
                points += 2;
            }

            if (points == 0)
                return;

            Vector3 center = sum / points;
            float extent = 0f;
            for (int c = first; c < capsules; c++)
            {
                Vector4 a = capsuleData[c * 2], b = capsuleData[c * 2 + 1];
                extent = Mathf.Max(extent, Vector3.Distance(a, center) + a.w, Vector3.Distance(b, center) + a.w);
            }

            FinishGroup(groups++, first, capsules, center, extent, rig.GetInstanceID());
        }

        private const float BoneProbeRadius = 0.006f;
        private const float BoneClearance = 0.004f;

        private static readonly Dictionary<int, Vector3> outsideBones = new Dictionary<int, Vector3>();
        private static readonly Collider[] overlapResults = new Collider[8];
        private static SphereCollider boneProbe;

        /// <summary>
        /// When a hand presses into the ground its bones can end up just inside the floor. The floor right above a
        /// buried bone faces away from it, so the shader mistakes that floor for the gorilla's own skin and leaves a
        /// hole. A bone that's inside a surface is pushed out to just a few millimetres in front of it; bones that
        /// aren't inside anything are left exactly where they are.
        /// </summary>
        private static Vector3 KeepOutsideSurfaces(int boneIndex, Vector3 bone)
        {
            if (outsideBones.TryGetValue(boneIndex, out Vector3 resolved))
                return resolved;

            resolved = bone;
            int mask = GorillaLocomotion.GTPlayer.Instance.locomotionEnabledLayers;
            int count = Physics.OverlapSphereNonAlloc(bone, BoneProbeRadius, overlapResults, mask, QueryTriggerInteraction.Ignore);

            if (count > 0)
            {
                if (boneProbe == null)
                {
                    // A collider that's never enabled, only used to measure how far a bone is inside something
                    GameObject probe = new GameObject("Seralyth_ShadowBoneProbe") { hideFlags = HideFlags.HideAndDontSave };
                    probe.SetActive(false);
                    boneProbe = probe.AddComponent<SphereCollider>();
                    boneProbe.radius = BoneProbeRadius;
                    Object.DontDestroyOnLoad(probe);
                }

                for (int i = 0; i < count; i++)
                {
                    Collider other = overlapResults[i];
                    if (other == null)
                        continue;

                    if (Physics.ComputePenetration(boneProbe, resolved, Quaternion.identity, other, other.transform.position, other.transform.rotation,
                            out Vector3 direction, out float distance))
                        resolved += direction * (distance + BoneClearance);
                }
            }

            outsideBones[boneIndex] = resolved;
            return resolved;
        }

        private static void SetCapsule(int index, Vector3 a, Vector3 b, float radius)
        {
            capsuleData[index * 2] = new Vector4(a.x, a.y, a.z, radius);
            capsuleData[index * 2 + 1] = new Vector4(b.x, b.y, b.z, 0f);
        }

        /// <summary>Stores a caster's bounds, and how much each light reaches it (roofs and trees block it).</summary>
        private static void FinishGroup(int group, int first, int end, Vector3 center, float extent, int casterId)
        {
            groupBounds[group] = new Vector4(center.x, center.y, center.z, extent);
            groupRanges[group] = new Vector4(first, end - first, 0f, 0f);

            Vector4 lit = Vector4.zero;
            for (int l = 0; l < tracedLightList.Count && l < MaxTracedLights; l++)
            {
                ShadowLight light = tracedLightList[l];
                if (light.isPoint && Vector3.Distance(light.value, center) > light.range)
                    continue; // Out of that lamp's reach; skip the raycasts

                lit[l] = LitFraction(center, Mathf.Min(extent, 0.4f), light, casterId);
            }
            groupLit[group] = lit;
        }

        #region Gorilla shape
        /// <summary>The capsules that make up one body mesh: pairs of bones and a radius in the mesh's own units.</summary>
        private class RigShape
        {
            public (int a, int b, float radius)[] capsules;

            // For spheres: the middle of the body part, in its bone's own space. A bone usually sits at one end of its
            // part (the body bone near the bottom of the torso), so a sphere centred on the bone ends up too low.
            public Dictionary<int, Vector3> sphereCentres = new Dictionary<int, Vector3>();
        }

        private static readonly Dictionary<Mesh, RigShape> rigShapes = new Dictionary<Mesh, RigShape>();

        /// <summary>
        /// Works out how thick each part of the gorilla is from the body mesh itself: every vertex is matched to the
        /// bone that moves it most, and a capsule's radius is how far its vertices sit from that bone segment.
        /// </summary>
        private static RigShape GetRigShape(SkinnedMeshRenderer skin)
        {
            Mesh mesh = skin.sharedMesh;
            if (mesh == null)
                return null;

            if (rigShapes.TryGetValue(mesh, out RigShape cached))
                return cached;

            int[] pairs = Visuals.bones;
            int pairCount = pairs.Length / 2;
            float[] radius = Enumerable.Repeat(0.07f, pairCount).ToArray(); // Fallback if the mesh can't be read
            List<(int, int, float)> capsules = new List<(int, int, float)>();
            Dictionary<int, Vector3> sphereCentres = new Dictionary<int, Vector3>();

            try
            {
                if (!mesh.isReadable)
                    throw new InvalidOperationException("mesh isn't readable");

                Vector3[] vertices = mesh.vertices;
                BoneWeight[] weights = mesh.boneWeights;
                Matrix4x4[] bindposes = mesh.bindposes;
                Vector3[] bonePositions = bindposes.Select(pose => pose.inverse.MultiplyPoint3x4(Vector3.zero)).ToArray();

                List<float>[] pairDistances = Enumerable.Range(0, pairCount).Select(_ => new List<float>()).ToArray();
                Dictionary<int, List<int>> looseVertices = new Dictionary<int, List<int>>();

                for (int v = 0; v < vertices.Length && v < weights.Length; v++)
                {
                    int bone = weights[v].boneIndex0;
                    if (bone >= bonePositions.Length)
                        continue;

                    // The closest segment among the pairs this bone belongs to
                    int bestPair = -1;
                    float bestDistance = float.MaxValue;
                    for (int p = 0; p < pairCount; p++)
                    {
                        int a = pairs[p * 2], b = pairs[p * 2 + 1];
                        if ((a != bone && b != bone) || a >= bonePositions.Length || b >= bonePositions.Length)
                            continue;

                        float distance = SegmentDistance(vertices[v], bonePositions[a], bonePositions[b]);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            bestPair = p;
                        }
                    }

                    if (bestPair >= 0)
                        pairDistances[bestPair].Add(bestDistance);
                    else
                    {
                        // A bone that isn't part of the skeleton lines (the head, for instance) becomes a sphere
                        if (!looseVertices.TryGetValue(bone, out List<int> list))
                            looseVertices[bone] = list = new List<int>();
                        list.Add(v);
                    }
                }

                for (int p = 0; p < pairCount; p++)
                {
                    List<float> distances = pairDistances[p];
                    if (distances.Count == 0)
                        continue;

                    // The middle distance, not the average: a wide flat part (the palm on the short wrist-to-hand
                    // segment) has a few far-out vertices that used to blow the capsule up into a paw-sized ball
                    distances.Sort();
                    float typical = distances[distances.Count / 2] * 1.1f;

                    // And no capsule is much thicker than it is long, which is what makes a ball
                    int a = pairs[p * 2], b = pairs[p * 2 + 1];
                    float length = a < bonePositions.Length && b < bonePositions.Length ? Vector3.Distance(bonePositions[a], bonePositions[b]) : 0f;
                    float limit = length > 0f ? Mathf.Max(length * 0.45f, 0.015f) : 0.5f;

                    radius[p] = Mathf.Clamp(Mathf.Min(typical, limit), 0.015f, 0.5f);
                }

                foreach (KeyValuePair<int, List<int>> loose in looseVertices)
                {
                    List<int> owned = loose.Value;
                    if (owned.Count < 30)
                        continue;

                    // Parts already covered by the bone capsules (a palm between the wrist and finger capsules) don't
                    // need a sphere; one there just casts a paw-sized blob over the thumb and fingers
                    int covered = 0;
                    foreach (int v in owned)
                    {
                        for (int p = 0; p < pairCount; p++)
                        {
                            int a = pairs[p * 2], b = pairs[p * 2 + 1];
                            if (a < bonePositions.Length && b < bonePositions.Length &&
                                SegmentDistance(vertices[v], bonePositions[a], bonePositions[b]) <= radius[p] * 1.2f)
                            {
                                covered++;
                                break;
                            }
                        }
                    }

                    if (covered > owned.Count * 0.5f)
                        continue;

                    // Sized to the thick middle of the part rather than its furthest reaches, so a flat or spread
                    // shape (a hand) isn't turned into a big ball
                    // Centred on the middle of the part's vertices rather than on the bone, and stored in the bone's own
                    // space so it follows the bone as the gorilla moves
                    Vector3 middle = Vector3.zero;
                    foreach (int v in owned)
                        middle += vertices[v];
                    middle /= owned.Count;
                    sphereCentres[loose.Key] = bindposes[loose.Key].MultiplyPoint3x4(middle);

                    List<float> distances = owned.Select(v => Vector3.Distance(vertices[v], middle)).OrderBy(d => d).ToList();
                    float sphere = distances[(int)(distances.Count * 0.5f)];
                    capsules.Add((loose.Key, loose.Key, Mathf.Clamp(sphere, 0.015f, 0.5f)));
                }
            }
            catch (Exception exception)
            {
                LogManager.LogWarning($"Ray traced shadows couldn't measure the gorilla body ({exception.Message}); using default thickness.");
            }

            for (int p = 0; p < pairCount; p++)
                capsules.Add((pairs[p * 2], pairs[p * 2 + 1], radius[p]));

            LogShape(skin, capsules, sphereCentres);

            RigShape shape = new RigShape { capsules = capsules.ToArray(), sphereCentres = sphereCentres };
            rigShapes[mesh] = shape;
            return shape;
        }

        /// <summary>Writes the measured shape to the log once, so a badly sized piece can be found by name.</summary>
        private static void LogShape(SkinnedMeshRenderer skin, List<(int a, int b, float radius)> capsules, Dictionary<int, Vector3> sphereCentres)
        {
            Transform[] bones = skin.bones;
            float scale = skin.transform.lossyScale.x;
            string Name(int i) => bones != null && i < bones.Length && bones[i] != null ? bones[i].name : $"#{i}";

            System.Text.StringBuilder text = new System.Text.StringBuilder($"Ray traced shadow shape for {skin.sharedMesh.name} ({capsules.Count} pieces, sizes in metres):");
            foreach ((int a, int b, float radius) in capsules)
            {
                float length = bones != null && a < bones.Length && b < bones.Length && bones[a] != null && bones[b] != null
                    ? Vector3.Distance(bones[a].position, bones[b].position) : 0f;
                float offset = a == b && sphereCentres.TryGetValue(a, out Vector3 centre) && bones != null && a < bones.Length && bones[a] != null
                    ? Vector3.Distance(bones[a].position, bones[a].localToWorldMatrix.MultiplyPoint3x4(centre)) : 0f;
                text.Append(a == b
                    ? $"\n  sphere  {Name(a)}  radius {radius * scale:0.000}  centred {offset:0.000} from the bone"
                    : $"\n  capsule {Name(a)} -> {Name(b)}  length {length:0.000}  radius {radius * scale:0.000}");
            }

            LogManager.Log(text.ToString());
        }

        private static float SegmentDistance(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float s = Mathf.Clamp01(Vector3.Dot(point - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
            return Vector3.Distance(point, a + ab * s);
        }
        #endregion

        /// <summary>Draws the shadow shader over the finished picture for the headset camera.</summary>
        private class TracedShadowPass : ScriptableRenderPass
        {
            private readonly Material material;
            private static bool warnedCompatibility;

            private class PassData
            {
                public Material material;
            }

            public TracedShadowPass(Material material)
            {
                this.material = material;
                // Straight after solid objects, before URP copies the picture for reflections, so reflections show shadows
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
                ConfigureInput(ScriptableRenderPassInput.Depth); // Makes URP keep a depth texture for the shader to read
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                if (!resources.activeColorTexture.IsValid() || !resources.cameraDepthTexture.IsValid())
                    return;

                using IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass("Seralyth Ray Traced Shadows", out PassData data);
                data.material = material;
                builder.UseTexture(resources.cameraDepthTexture);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderFunc((PassData passData, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), passData.material, 0));
            }

#pragma warning disable CS0672, CS0618
            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                // Only reached if the game turns on URP's old compatibility mode instead of the render graph
                if (warnedCompatibility)
                    return;
                warnedCompatibility = true;
                LogManager.LogWarning("Ray traced shadows need URP's render graph, but the game is in compatibility mode.");
            }
#pragma warning restore CS0672, CS0618
        }
    }
}
