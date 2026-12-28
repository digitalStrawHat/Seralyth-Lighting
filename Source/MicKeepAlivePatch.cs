/*
 * Seralyth Lighting  Source/MicKeepAlivePatch.cs
 * Lighting plugin for Seralyth Menu: shadows, reflections, god rays, light points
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
using UnityEngine;

namespace SeralythLighting
{
    /// <summary>
    /// Windows can cut the microphone off without the game noticing: headphones connecting or dropping off make Unity
    /// reset its audio, which ends every recording. The voice connection stays open, so you'd go silent until the next
    /// lobby. This checks each time the menu reads the microphone, and restarts a recording that ended or stopped moving.
    /// </summary>
    [HarmonyPatch(typeof(VoiceManager), nameof(VoiceManager.Read))]
    public class MicKeepAlivePatch
    {
        private const float StallSeconds = 1.5f;
        private const float RetrySeconds = 2f;

        private static VoiceManager watched;
        private static string lastDevice;
        private static int lastPosition = -1;
        private static float lastMoved;
        private static float nextRetry;

        public static void Prefix(VoiceManager __instance)
        {
            float now = Time.realtimeSinceStartup;
            if (!ReferenceEquals(watched, __instance))
            {
                watched = __instance;
                lastPosition = -1;
                lastMoved = now;
            }

            string device = __instance.CurrentDevice;
            if (!string.IsNullOrEmpty(device))
                lastDevice = device;

            bool stopped = __instance.microphoneClip == null || string.IsNullOrEmpty(device) || !Microphone.IsRecording(device);
            if (!stopped)
            {
                int position = Microphone.GetPosition(device);
                if (position != lastPosition)
                {
                    lastPosition = position;
                    lastMoved = now;
                    return;
                }

                if (now - lastMoved <= StallSeconds)
                    return;
            }

            if (now < nextRetry)
                return;
            nextRetry = now + RetrySeconds;

            // The same microphone if it's still there, otherwise whichever one Windows offers now
            bool stillThere = !string.IsNullOrEmpty(lastDevice) && Array.IndexOf(Microphone.devices, lastDevice) >= 0;
            bool restarted = __instance.SwitchMicrophone(stillThere ? lastDevice : null);
            lastPosition = -1;
            lastMoved = now;

            if (restarted)
                LogManager.LogWarning($"[{DateTime.Now:HH:mm:ss}] The microphone was cut off; restarted it on '{__instance.CurrentDevice}'.");
        }
    }
}
