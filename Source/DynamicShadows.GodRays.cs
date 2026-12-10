/*
 * Seralyth Lighting  Source/DynamicShadows.GodRays.cs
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

using Seralyth.Managers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace SeralythLighting
{
    /// <summary>
    /// God rays (prototype): beams of light that fan out from the sun/moon and get cut off by trees, buildings and
    /// players in front of it. A full-screen shader from the shader bundle looks from each pixel towards the sun on screen
    /// and adds light for how much open sky lies along the way. Uses the same sky point as the shadows. Local only.
    /// </summary>
    public static partial class DynamicShadows
    {
        private const float GodRayStrength = 0.35f;
        private const float GodRayDensity = 0.9f;  // Fraction of the way to the sun each pixel samples
        private const float GodRayDecay = 0.965f;  // Per sample; lower makes shorter beams
        private const float GodRaySkyDistance = 120f;

        private static readonly Color DayRays = new Color(1f, 0.93f, 0.78f);
        private static readonly Color TwilightRays = new Color(1f, 0.62f, 0.32f);
        private static readonly Color NightRays = new Color(0.6f, 0.7f, 1f);

        private static Material godRayMaterial;
        private static GodRayPass godRayPass;
        private static bool godRaysSubscribed;

        private static readonly int SunDirectionId = Shader.PropertyToID("_SunDirection");
        private static readonly int RayColorId = Shader.PropertyToID("_RayColor");
        private static readonly int RayDensityId = Shader.PropertyToID("_RayDensity");
        private static readonly int RayDecayId = Shader.PropertyToID("_RayDecay");
        private static readonly int SkyDistanceId = Shader.PropertyToID("_SkyDistance");

        public static void EnableGodRays()
        {
            Shader shader = LoadBundleShader("SeralythGodRays");
            if (shader == null)
                return;

            if (!shader.isSupported)
            {
                Notify("Your graphics card or settings can't run the god ray shader.");
                return;
            }

            godRayMaterial = new Material(shader) { name = "Seralyth_GodRays" };
            godRayPass = new GodRayPass(godRayMaterial);

            if (!godRaysSubscribed)
            {
                RenderPipelineManager.beginCameraRendering += EnqueueGodRayPass;
                godRaysSubscribed = true;
            }

            Notify("God rays on. Look towards the sun (or set a sky point on it) to see them.");
        }

        public static void DisableGodRays()
        {
            if (godRaysSubscribed)
            {
                RenderPipelineManager.beginCameraRendering -= EnqueueGodRayPass;
                godRaysSubscribed = false;
            }

            if (godRayMaterial != null)
                Object.Destroy(godRayMaterial);
            godRayMaterial = null;
            godRayPass = null;
        }

        /// <summary>Runs every frame: points the beams at the sun/moon and colours them for the time of day.</summary>
        public static void GodRays()
        {
            if (godRayMaterial == null)
                return;

            string time = TimeName;
            Color color = time.Contains("night") ? NightRays
                : time.Contains("morning") || time.Contains("evening") || time.Contains("dawn") || time.Contains("dusk")
                  || time.Contains("sunrise") || time.Contains("sunset") ? TwilightRays
                : DayRays;

            color.a = GodRayStrength * SkyLightStrength;

            Camera camera = Camera.main;
            float skyDistance = camera != null ? Mathf.Min(GodRaySkyDistance, camera.farClipPlane * 0.5f) : GodRaySkyDistance;

            godRayMaterial.SetVector(SunDirectionId, SkyDirection);
            godRayMaterial.SetColor(RayColorId, color);
            godRayMaterial.SetFloat(RayDensityId, GodRayDensity);
            godRayMaterial.SetFloat(RayDecayId, GodRayDecay);
            godRayMaterial.SetFloat(SkyDistanceId, skyDistance);
        }

        private static void EnqueueGodRayPass(ScriptableRenderContext context, Camera camera)
        {
            if (godRayPass == null || !IsPlayerViewCamera(camera))
                return;

            if (camera.stereoEnabled)
                godRayMaterial.EnableKeyword(StereoKeyword);
            else
                godRayMaterial.DisableKeyword(StereoKeyword);

            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            if (data != null && data.scriptableRenderer != null)
                data.scriptableRenderer.EnqueuePass(godRayPass);
        }

        /// <summary>Adds the god ray shader over the finished picture for the headset camera.</summary>
        private class GodRayPass : ScriptableRenderPass
        {
            private readonly Material material;
            private static bool warnedCompatibility;

            private class PassData
            {
                public Material material;
            }

            public GodRayPass(Material material)
            {
                this.material = material;
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                if (!resources.activeColorTexture.IsValid() || !resources.cameraDepthTexture.IsValid())
                    return;

                using IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass("Seralyth God Rays", out PassData data);
                data.material = material;
                builder.UseTexture(resources.cameraDepthTexture);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderFunc((PassData passData, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), passData.material, 0));
            }

#pragma warning disable CS0672, CS0618
            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                if (warnedCompatibility)
                    return;
                warnedCompatibility = true;
                LogManager.LogWarning("God rays need URP's render graph, but the game is in compatibility mode.");
            }
#pragma warning restore CS0672, CS0618
        }
    }
}
