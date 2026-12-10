/*
 * Seralyth Lighting  Source/RigActivatedPatch.cs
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

using HarmonyLib;
using Seralyth.Managers;
using System;

namespace SeralythLighting
{
    /// <summary>
    /// When a player's gorilla is set up, VRRigCache tells every listener the rig is now active. A snowball that has
    /// already been destroyed can still be listening, and it throws a NullReferenceException. That exception escapes
    /// VRRigCache.TryGetVrrig and cuts the setup short, so the gorilla is never moved from the rig pool (a spot under the
    /// beach map) while the player's voice, which is set up separately, keeps working. Swallowing the exception lets the
    /// game finish setting the rig up.
    /// </summary>
    [HarmonyPatch(typeof(GrowingSnowballThrowable), nameof(GrowingSnowballThrowable.VRRigActivated))]
    public class RigActivatedPatch
    {
        private static bool logged;

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception != null && !logged)
            {
                logged = true;
                LogManager.LogWarning($"Caught a snowball error during player rig setup, so the player isn't left under the map: {__exception.Message}");
            }

            return null; // Never let it reach VRRigCache
        }
    }
}
