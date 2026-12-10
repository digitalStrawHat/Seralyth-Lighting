/*
 * Seralyth Lighting  Source/DynamicShadows.SkyLight.cs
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

using UnityEngine;

namespace SeralythLighting
{
    /// <summary>
    /// How strong and how soft the sun/moon's shadows are for the time of day: full and crisp in the day, a bit weaker
    /// and softer at morning and evening when the sun is low, and faint and blurry under the moon. Changes blend over a
    /// few seconds rather than snapping when the game switches time.
    /// </summary>
    public static partial class DynamicShadows
    {
        private const float DayStrength = 1f, DaySoftness = 1f;
        private const float TwilightStrength = 0.7f, TwilightSoftness = 1.6f;  // Morning and evening
        private const float NightStrength = 0.4f, NightSoftness = 2.5f;        // Moonlight
        private const float SkyBlendSpeed = 0.25f;                             // Fraction of the way per second

        private static float skyStrength = -1f, skySoftness = -1f;
        private static int skyLightFrame = -1;

        /// <summary>0 to 1: how dark the sun or moon's shadows are right now.</summary>
        public static float SkyLightStrength
        {
            get
            {
                UpdateSkyLight();
                return skyStrength;
            }
        }

        /// <summary>Multiplier on how quickly sun/moon shadow edges blur with distance.</summary>
        public static float SkySoftnessScale
        {
            get
            {
                UpdateSkyLight();
                return skySoftness;
            }
        }

        private static void UpdateSkyLight()
        {
            if (skyLightFrame == Time.frameCount)
                return;
            skyLightFrame = Time.frameCount;

            (float strength, float softness) = SkyLightTarget();

            // First use snaps; after that it eases towards the new time of day
            if (skyStrength < 0f)
            {
                skyStrength = strength;
                skySoftness = softness;
                return;
            }

            float blend = 1f - Mathf.Exp(-SkyBlendSpeed * 4f * Time.deltaTime);
            skyStrength = Mathf.Lerp(skyStrength, strength, blend);
            skySoftness = Mathf.Lerp(skySoftness, softness, blend);
        }

        private static (float strength, float softness) SkyLightTarget()
        {
            string time = TimeName; // e.g. "night", "morning", "day", "evening"

            if (time.Contains("night") || time.Contains("midnight"))
                return (NightStrength, NightSoftness);

            if (time.Contains("morning") || time.Contains("evening") || time.Contains("dawn") || time.Contains("dusk")
                || time.Contains("sunrise") || time.Contains("sunset"))
                return (TwilightStrength, TwilightSoftness);

            return (DayStrength, DaySoftness);
        }
    }
}
