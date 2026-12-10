/*
 * Seralyth Lighting  Source/DynamicShadows.SkyDetect.cs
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
using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace SeralythLighting
{
    /// <summary>
    /// Finds the sun or moon in the sky automatically. Gorilla Tag paints the sun and moon into its sky textures instead of
    /// having a light that points at them, so every few seconds a tiny hidden camera photographs the sky around you
    /// (straight up and the four sides, 48x48 pixels each) and the brightest spot is taken as the sun or moon. Shadows,
    /// realtime shadows and god rays all follow it. A sky point you set by hand for the current time still wins.
    /// </summary>
    public static partial class DynamicShadows
    {
        private const int SkyProbeSize = 48;
        private const float SkyProbeInterval = 5f;   // Seconds between looks at the sky
        private const float DetectedSkyLifetime = 20f;
        private const float MinSkyBrightness = 60f;  // 0-255; a sky darker than this has no sun or moon worth following
        private const float MaxSkySpread = 0.94f;    // The bright spot must be tight (within ~20°), not a sky full of white clouds
        private const float FallbackSkyNearClip = 150f;

        // Up, then the four sides; the probe never looks down
        private static readonly Quaternion[] skyProbeFaces =
        {
            Quaternion.LookRotation(Vector3.up, Vector3.forward),
            Quaternion.LookRotation(Vector3.forward),
            Quaternion.LookRotation(Vector3.back),
            Quaternion.LookRotation(Vector3.right),
            Quaternion.LookRotation(Vector3.left),
        };

        private static Camera skyProbeCamera;
        private static RenderTexture skyProbeTarget;
        private static Texture2D skyProbeImage;
        private static float nextSkyProbe;
        private static Vector3 detectedSky;
        private static float detectedSkyTime = -100f;
        private static bool skyProbeFailedLogged;

        /// <summary>The sun or moon direction found in the sky, if a recent look found one.</summary>
        private static bool TryGetDetectedSky(out Vector3 direction)
        {
            if (Time.unscaledTime >= nextSkyProbe)
            {
                nextSkyProbe = Time.unscaledTime + SkyProbeInterval;
                ProbeSky();
            }

            direction = detectedSky;
            return Time.unscaledTime - detectedSkyTime < DetectedSkyLifetime;
        }

        private static void ProbeSky()
        {
            Camera view = Camera.main;
            if (view == null)
                return;

            try
            {
                EnsureSkyProbe();

                // Only draw the sky itself, so a bright white wall can't be mistaken for the sun
                int skyLayers = 0;
                foreach (SkyboxController sky in Object.FindObjectsByType<SkyboxController>(FindObjectsSortMode.None))
                {
                    if (sky.skyFront != null) skyLayers |= 1 << sky.skyFront.gameObject.layer;
                    if (sky.skyBack != null) skyLayers |= 1 << sky.skyBack.gameObject.layer;
                }

                skyProbeCamera.transform.position = view.transform.position;
                skyProbeCamera.farClipPlane = Mathf.Max(view.farClipPlane, 1000f);
                if (skyLayers != 0)
                {
                    skyProbeCamera.cullingMask = skyLayers;
                    skyProbeCamera.nearClipPlane = 1f;
                }
                else
                {
                    // No sky controller in this map: draw everything, but start far enough out that only the sky remains
                    skyProbeCamera.cullingMask = view.cullingMask;
                    skyProbeCamera.nearClipPlane = FallbackSkyNearClip;
                }

                RenderTexture previous = RenderTexture.active;
                for (int face = 0; face < skyProbeFaces.Length; face++)
                {
                    skyProbeCamera.transform.rotation = skyProbeFaces[face];
                    skyProbeCamera.Render();

                    RenderTexture.active = skyProbeTarget;
                    skyProbeImage.ReadPixels(new Rect(0, 0, SkyProbeSize, SkyProbeSize), face * SkyProbeSize, 0, false);
                }
                RenderTexture.active = previous;

                if (FindBrightestSpot(skyProbeImage.GetPixels32(), out Vector3 found))
                {
                    detectedSky = ClampElevation(found);
                    detectedSkyTime = Time.unscaledTime;
                }
            }
            catch (Exception exception)
            {
                if (!skyProbeFailedLogged)
                {
                    skyProbeFailedLogged = true;
                    LogManager.LogWarning($"Couldn't look for the sun/moon in the sky: {exception.Message}");
                }
            }
        }

        /// <summary>The direction of the brightest tight spot in the probe images, or false if the sky has none.</summary>
        private static bool FindBrightestSpot(Color32[] pixels, out Vector3 direction)
        {
            direction = Vector3.zero;
            int width = SkyProbeSize * skyProbeFaces.Length;

            float max = 0f;
            for (int i = 0; i < pixels.Length; i++)
                max = Mathf.Max(max, Luminance(pixels[i]));
            if (max < MinSkyBrightness)
                return false;

            float threshold = max * 0.97f;
            Vector3 sum = Vector3.zero;
            float totalWeight = 0f;
            int count = 0;

            for (int i = 0; i < pixels.Length; i++)
            {
                float luminance = Luminance(pixels[i]);
                if (luminance < threshold)
                    continue;

                int x = i % width, y = i / width;
                int face = x / SkyProbeSize;
                float u = ((x % SkyProbeSize) + 0.5f) / SkyProbeSize * 2f - 1f;
                float v = (y + 0.5f) / SkyProbeSize * 2f - 1f;

                // 90° field of view: the image edge is at 45°, so a pixel's direction is (u, v, 1) in the camera's space
                Vector3 pixelDirection = skyProbeFaces[face] * new Vector3(u, v, 1f).normalized;
                float weight = luminance - threshold + 1f;
                sum += pixelDirection * weight;
                totalWeight += weight;
                count++;
            }

            // Too much of the sky is this bright (clouds or a white sky); there's no single sun to follow
            if (count == 0 || count > pixels.Length * 0.06f || sum.magnitude / totalWeight < MaxSkySpread)
                return false;

            direction = sum.normalized;
            return direction.y > -0.05f;
        }

        private static float Luminance(Color32 color) => color.r * 0.2126f + color.g * 0.7152f + color.b * 0.0722f;

        private static void EnsureSkyProbe()
        {
            if (skyProbeCamera != null)
                return;

            GameObject holder = new GameObject("Seralyth_SkyProbe") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(holder);

            skyProbeCamera = holder.AddComponent<Camera>();
            skyProbeCamera.enabled = false; // Only renders when asked
            skyProbeCamera.fieldOfView = 90f;
            skyProbeCamera.aspect = 1f;
            skyProbeCamera.clearFlags = CameraClearFlags.SolidColor;
            skyProbeCamera.backgroundColor = Color.black;
            skyProbeCamera.allowHDR = false;
            skyProbeCamera.allowMSAA = false;

            UniversalAdditionalCameraData data = skyProbeCamera.GetUniversalAdditionalCameraData();
            data.renderShadows = false;
            data.renderPostProcessing = false;
            data.requiresDepthTexture = false;
            data.requiresColorTexture = false;

            skyProbeTarget = new RenderTexture(SkyProbeSize, SkyProbeSize, 16, RenderTextureFormat.ARGB32) { name = "Seralyth_SkyProbe", hideFlags = HideFlags.HideAndDontSave };
            skyProbeCamera.targetTexture = skyProbeTarget;

            skyProbeImage = new Texture2D(SkyProbeSize * skyProbeFaces.Length, SkyProbeSize, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        }
    }
}
