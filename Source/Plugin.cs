/*
 * Seralyth Lighting  Source/Plugin.cs
 * Lighting plugin for Seralyth Menu: shaped and ray traced shadows, god rays, light points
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

using HarmonyLib;
using Seralyth.Classes.Menu;
using Seralyth.Managers;
using Seralyth.Menu;
using System;

namespace SeralythLighting
{
    /// <summary>
    /// Entry point Seralyth Menu looks for: it reads Name and Description, calls OnEnable when the plugin is turned on
    /// (or the game starts with it on) and OnDisable when it's turned off in Settings > Plugin Settings.
    /// </summary>
    public static class Plugin
    {
        public static readonly string Name = "Seralyth Lighting";
        public static readonly string Description = "Ray traced shadows, reflections, ambient occlusion, god rays, light points and automatic sun/moon tracking. Adds buttons to Visual Mods.";

        private const string Category = "Visual Mods";
        private static Harmony harmony;
        private static ButtonInfo[] buttons;

        public static void OnEnable()
        {
            try
            {
                harmony ??= new Harmony("seralyth.lighting");
                harmony.PatchAll(typeof(Plugin).Assembly);
            }
            catch (Exception exception)
            {
                LogManager.LogWarning($"Seralyth Lighting couldn't apply its game fixes: {exception.Message}");
            }

            buttons = CreateButtons();
            Buttons.AddButtons(Buttons.GetCategory(Category), buttons);
        }

        public static void OnDisable()
        {
            if (buttons != null)
            {
                int category = Buttons.GetCategory(Category);
                foreach (ButtonInfo button in buttons)
                {
                    // Switch off anything still running so its passes and objects are cleaned up
                    if (button.enabled && button.isTogglable)
                    {
                        button.enabled = false;
                        try { button.disableMethod?.Invoke(); } catch { }
                    }

                    Buttons.RemoveButton(category, button.buttonText);
                }

                buttons = null;
            }

            harmony?.UnpatchSelf();
        }

        private static ButtonInfo[] CreateButtons() => new[]
        {
            new ButtonInfo { buttonText = "Soft Shadows", method = DynamicShadows.SoftShadows, disableMethod = DynamicShadows.DisableSoftShadows, toolTip = "Draws soft shadows on the ground under players and nearby moving objects. Only you can see them."},
            new ButtonInfo { buttonText = "Player Soft Shadows Only", enableMethod =() => DynamicShadows.includeObjects = false, disableMethod =() => DynamicShadows.includeObjects = true, toolTip = "Limits soft shadows to players, which is cheaper than also shading objects."},
            new ButtonInfo { buttonText = "Shaped Shadows (Sun/Moon)", enableMethod =() => DynamicShadows.shapedShadows = true, disableMethod =() => DynamicShadows.shapedShadows = false, toolTip = "Makes soft shadows take the shape of each player and point away from the sun or moon. Turn on Soft Shadows too."},
            new ButtonInfo { buttonText = "Ray Traced Shadows", enableMethod = DynamicShadows.EnableRayTracedShadows, method = DynamicShadows.RayTracedShadows, disableMethod = DynamicShadows.DisableRayTracedShadows, toolTip = "Traces rays from every pixel towards the sun, moon and light points for soft, correctly shaped shadows on everything. Turn off Soft Shadows while using it."},
            new ButtonInfo { buttonText = "God Rays (Prototype)", enableMethod = DynamicShadows.EnableGodRays, method = DynamicShadows.GodRays, disableMethod = DynamicShadows.DisableGodRays, toolTip = "Adds beams of light from the sun or moon that get cut off by trees, buildings and players."},
            new ButtonInfo { buttonText = "Realtime Shadows (Experimental)", enableMethod = DynamicShadows.EnableRealtimeShadows, method = DynamicShadows.RealtimeShadows, disableMethod = DynamicShadows.DisableRealtimeShadows, toolTip = "Turns on Unity's realtime sun shadows. Only shows on surfaces that support them, and costs more performance."},
            new ButtonInfo { buttonText = "Ambient Occlusion", enableMethod = DynamicShadows.EnableAmbientOcclusion, method = DynamicShadows.AmbientOcclusion, disableMethod = DynamicShadows.DisableAmbientOcclusion, toolTip = "Darkens corners, creases and the ground right under things, where less light reaches."},
            new ButtonInfo { buttonText = "Change Ambient Occlusion Strength", overlapText = "Change Ambient Occlusion Strength <color=grey>[</color><color=green>Normal</color><color=grey>]</color>", method =() => DynamicShadows.ChangeAmbientOcclusionStrength(), enableMethod =() => DynamicShadows.ChangeAmbientOcclusionStrength(), disableMethod =() => DynamicShadows.ChangeAmbientOcclusionStrength(false), incremental = true, isTogglable = false, toolTip = "Sets how dark ambient occlusion gets."},
            new ButtonInfo { buttonText = "Reflections", enableMethod = DynamicShadows.EnableReflections, method = DynamicShadows.Reflections, disableMethod = DynamicShadows.DisableReflections, toolTip = "Floors reflect what's on screen, most strongly at low angles, like polished or wet ground."},
            new ButtonInfo { buttonText = "Change Reflection Strength", overlapText = "Change Reflection Strength <color=grey>[</color><color=green>Normal</color><color=grey>]</color>", method =() => DynamicShadows.ChangeReflectionStrength(), enableMethod =() => DynamicShadows.ChangeReflectionStrength(), disableMethod =() => DynamicShadows.ChangeReflectionStrength(false), incremental = true, isTogglable = false, toolTip = "Sets how strong reflections are."},
            new ButtonInfo { buttonText = "Reflections On Every Surface", enableMethod =() => DynamicShadows.reflectionsEverywhere = true, disableMethod =() => DynamicShadows.reflectionsEverywhere = false, toolTip = "Lets walls and other surfaces reflect too, not just floors."},

            new ButtonInfo { buttonText = "Set Sky Point (Look At Sun/Moon)", method = DynamicShadows.AimSkyPoint, isTogglable = false, toolTip = "Gives you 3 seconds to look at the sun or moon, then saves it for the current time of day. Optional: the sun and moon are found automatically."},
            new ButtonInfo { buttonText = "Show Sky Point", method = DynamicShadows.ShowSkyPoint, disableMethod = DynamicShadows.HideSkyPoint, toolTip = "Shows a marker where shadows think the sun or moon is, so you can check it lines up."},
            new ButtonInfo { buttonText = "Sky Point Info", method = DynamicShadows.SkyPointInfo, isTogglable = false, toolTip = "Tells you where the sun/moon direction comes from: saved, found in the sky, or estimated."},
            new ButtonInfo { buttonText = "Clear Sky Points", method = DynamicShadows.ClearSkyPoints, isTogglable = false, toolTip = "Forgets every saved sun and moon position, so the automatic one is used."},

            new ButtonInfo { buttonText = "Change Light Point Brightness", overlapText = "Change Light Point Brightness <color=grey>[</color><color=green>7</color><color=grey>]</color> <color=grey>(8 m)</color>", method =() => DynamicShadows.ChangeLightBrightness(), enableMethod =() => DynamicShadows.ChangeLightBrightness(), disableMethod =() => DynamicShadows.ChangeLightBrightness(false), incremental = true, isTogglable = false, toolTip = "Sets how bright the next light point you place is. 7 is normal; brighter lights cast shadows from further away."},
            new ButtonInfo { buttonText = "Light Point Gun", method = DynamicShadows.LightPointGun, toolTip = "Aim at a lamp or light bulb and pull the trigger to mark it as a light that casts shadows."},
            new ButtonInfo { buttonText = "Add Light Point At Hand", method = DynamicShadows.AddLightPointAtHand, isTogglable = false, toolTip = "Marks a light point where your right hand is."},
            new ButtonInfo { buttonText = "Show Light Points", method = DynamicShadows.ShowLightPoints, disableMethod = DynamicShadows.HideLightPoints, toolTip = "Shows a small glowing ball on every light point you've marked."},
            new ButtonInfo { buttonText = "Remove Nearest Light Point", method = DynamicShadows.RemoveNearestLightPoint, isTogglable = false, toolTip = "Removes the light point closest to you (within 10 m)."},
            new ButtonInfo { buttonText = "Clear Light Points", method = DynamicShadows.ClearLightPoints, isTogglable = false, toolTip = "Removes every light point you've marked."},
        };
    }
}
