/*
 * Seralyth Lighting  Source/DynamicShadows.ScreenSpace.cs
 * Screen-space ambient occlusion and reflections: the "RTX look" without ray tracing hardware, which Gorilla Tag's VR
 * setup (SteamVR on DirectX 11) can't use.
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */

using Seralyth.Managers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace SeralythLighting
{
    public static partial class DynamicShadows
    {
        /// <summary>One full-screen shader drawn into the player's view: the shared plumbing for AO and reflections.</summary>
        private class ScreenEffect
        {
            public readonly string Name;
            public Material Material;
            public FullScreenEffectPass Pass;
            private readonly string shaderAsset;
            private readonly RenderPassEvent passEvent;
            private readonly bool needsColor;
            private bool subscribed;

            public ScreenEffect(string name, string shaderAsset, RenderPassEvent passEvent, bool needsColor)
            {
                Name = name;
                this.shaderAsset = shaderAsset;
                this.passEvent = passEvent;
                this.needsColor = needsColor;
            }

            public bool Enable()
            {
                Shader shader = LoadBundleShader(shaderAsset);
                if (shader == null)
                    return false;

                if (!shader.isSupported)
                {
                    Notify($"Your graphics card or settings can't run the {Name} shader.");
                    return false;
                }

                Material = new Material(shader) { name = "Seralyth_" + shaderAsset };
                Pass = new FullScreenEffectPass(Material, Name, passEvent, needsColor);

                if (!subscribed)
                {
                    RenderPipelineManager.beginCameraRendering += Enqueue;
                    subscribed = true;
                }
                return true;
            }

            public void Disable()
            {
                if (subscribed)
                {
                    RenderPipelineManager.beginCameraRendering -= Enqueue;
                    subscribed = false;
                }

                if (Material != null)
                    Object.Destroy(Material);
                Material = null;
                Pass = null;
            }

            private void Enqueue(ScriptableRenderContext context, Camera camera)
            {
                if (Pass == null || !IsPlayerViewCamera(camera))
                    return;

                if (camera.stereoEnabled)
                    Material.EnableKeyword(StereoKeyword);
                else
                    Material.DisableKeyword(StereoKeyword);

                UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
                if (data != null && data.scriptableRenderer != null)
                    data.scriptableRenderer.EnqueuePass(Pass);
            }
        }

        private class FullScreenEffectPass : ScriptableRenderPass
        {
            private readonly Material material;
            private readonly string name;
            private readonly bool needsColor;
            private bool warnedCompatibility;

            private class PassData
            {
                public Material material;
            }

            public FullScreenEffectPass(Material material, string name, RenderPassEvent passEvent, bool needsColor)
            {
                this.material = material;
                this.name = name;
                this.needsColor = needsColor;
                renderPassEvent = passEvent;

                // Makes URP keep a depth texture, and for reflections a copy of the opaque picture, for the shader to read
                ConfigureInput(needsColor ? ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color : ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                if (!resources.activeColorTexture.IsValid() || !resources.cameraDepthTexture.IsValid())
                    return;
                if (needsColor && !resources.cameraOpaqueTexture.IsValid())
                    return;

                using IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass("Seralyth " + name, out PassData data);
                data.material = material;
                builder.UseTexture(resources.cameraDepthTexture);
                if (needsColor)
                    builder.UseTexture(resources.cameraOpaqueTexture);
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
                LogManager.LogWarning($"{name} needs URP's render graph, but the game is in compatibility mode.");
            }
#pragma warning restore CS0672, CS0618
        }

        #region Ambient occlusion
        // Drawn straight after solid objects, before URP copies the picture for reflections, so reflections include it;
        // also before transparent objects, so water and glass aren't darkened by what's behind them
        private static readonly ScreenEffect ambientOcclusion = new ScreenEffect("Ambient Occlusion", "SeralythAmbientOcclusion", RenderPassEvent.AfterRenderingOpaques, false);

        private static readonly float[] aoStrengths = { 0.35f, 0.55f, 0.75f, 0.9f };
        private static readonly string[] aoStrengthNames = { "Subtle", "Normal", "Strong", "Max" };
        private static int aoStrengthIndex = 1;

        private const float AORadius = 0.35f;
        private const float AOMaxDistance = 40f;

        private static readonly int AORadiusId = Shader.PropertyToID("_AORadius");
        private static readonly int AOIntensityId = Shader.PropertyToID("_AOIntensity");
        private static readonly int AOMaxDistanceId = Shader.PropertyToID("_AOMaxDistance");

        public static void EnableAmbientOcclusion()
        {
            if (ambientOcclusion.Enable())
                Notify("Ambient occlusion on: corners, creases and the ground under things are darker.");
        }

        public static void DisableAmbientOcclusion() => ambientOcclusion.Disable();

        public static void AmbientOcclusion()
        {
            Material material = ambientOcclusion.Material;
            if (material == null)
                return;

            material.SetFloat(AORadiusId, AORadius);
            material.SetFloat(AOIntensityId, aoStrengths[aoStrengthIndex]);
            material.SetFloat(AOMaxDistanceId, AOMaxDistance);
        }

        public static void ChangeAmbientOcclusionStrength(bool positive = true)
        {
            aoStrengthIndex = (aoStrengthIndex + (positive ? 1 : -1) + aoStrengths.Length) % aoStrengths.Length;
            SetDisplayName("Change Ambient Occlusion Strength", aoStrengthNames[aoStrengthIndex]);
        }
        #endregion

        #region Reflections
        // Needs the copy of the solid picture URP makes before transparents
        private static readonly ScreenEffect reflections = new ScreenEffect("Reflections", "SeralythReflections", RenderPassEvent.BeforeRenderingTransparents, true);

        private static readonly float[] ssrStrengths = { 0.2f, 0.35f, 0.5f, 0.7f };
        private static readonly string[] ssrStrengthNames = { "Subtle", "Normal", "Strong", "Max" };
        private static int ssrStrengthIndex = 1;
        public static bool reflectionsEverywhere;

        private const float SSRMaxDistance = 12f;
        private const float SSRThickness = 0.05f; // How closely (metres) a reflected ray must match a surface to count as a hit
        private const float SSRMaxViewDistance = 35f;

        private static readonly int SSRStrengthId = Shader.PropertyToID("_SSRStrength");
        private static readonly int SSRMaxDistanceId = Shader.PropertyToID("_SSRMaxDistance");
        private static readonly int SSRThicknessId = Shader.PropertyToID("_SSRThickness");
        private static readonly int SSRFloorsOnlyId = Shader.PropertyToID("_SSRFloorsOnly");
        private static readonly int SSRMaxViewDistanceId = Shader.PropertyToID("_SSRMaxViewDistance");

        public static void EnableReflections()
        {
            if (reflections.Enable())
                Notify("Reflections on: floors reflect what's on screen, most strongly at low angles.");
        }

        public static void DisableReflections() => reflections.Disable();

        public static void Reflections()
        {
            Material material = reflections.Material;
            if (material == null)
                return;

            material.SetFloat(SSRStrengthId, ssrStrengths[ssrStrengthIndex]);
            material.SetFloat(SSRMaxDistanceId, SSRMaxDistance);
            material.SetFloat(SSRThicknessId, SSRThickness);
            material.SetFloat(SSRFloorsOnlyId, reflectionsEverywhere ? 0f : 1f);
            material.SetFloat(SSRMaxViewDistanceId, SSRMaxViewDistance);
        }

        public static void ChangeReflectionStrength(bool positive = true)
        {
            ssrStrengthIndex = (ssrStrengthIndex + (positive ? 1 : -1) + ssrStrengths.Length) % ssrStrengths.Length;
            SetDisplayName("Change Reflection Strength", ssrStrengthNames[ssrStrengthIndex]);
        }
        #endregion

        private static void SetDisplayName(string moduleName, string value)
        {
            var button = Seralyth.Menu.Buttons.GetIndex(moduleName);
            if (button != null)
                button.overlapText = $"{moduleName} <color=grey>[</color><color=green>{value}</color><color=grey>]</color>";
        }
    }
}
