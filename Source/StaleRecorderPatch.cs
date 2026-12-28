/*
 * Seralyth Lighting  Source/StaleRecorderPatch.cs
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
using Photon.Voice.PUN;
using Photon.Voice.Unity;
using Seralyth.Managers;
using UnityEngine;

namespace SeralythLighting
{
    /// <summary>
    /// After leaving your first room, the voice object that owns your microphone recorder gets destroyed and a new one
    /// is made for the next room, but the game still holds on to the old, destroyed recorder. Starting it throws a
    /// NullReferenceException inside Photon's recorder setup, so your microphone never starts ("Your mic is not
    /// recording" on the computer) until you restart. This hands the game a working recorder instead: the new voice
    /// object's one if it has it, any other live recorder, or a fresh one added to the voice object.
    /// </summary>
    [HarmonyPatch(typeof(Recorder), nameof(Recorder.StartRecording))]
    public class StaleRecorderPatch
    {
        public static bool Prefix(Recorder __instance)
        {
            // Unity's == treats a destroyed component as null; a live recorder starts normally
            if (__instance != null)
                return true;

            Recorder live = FindOrCreateRecorder();
            if (live == null)
            {
                LogManager.LogWarning("Microphone: the game tried to start a destroyed recorder and no voice object exists to replace it.");
                return false; // Still better than throwing in the middle of joining the room
            }

            if (NetworkSystem.Instance is NetworkSystemPUN pun)
                pun.localRecorder = live;

            // The game starts the mic while it's still connecting to the room's voice server, before Photon counts it as
            // joined. The game's own recorder allows that; a replacement would refuse with "RecordOnlyWhenJoined is true".
            live.RecordOnlyWhenJoined = false;

            LogManager.Log("Microphone: replaced the destroyed recorder from the last room, so your mic keeps working.");
            live.StartRecording();
            LogManager.Log($"Microphone: replacement recorder is {(live.IsRecording ? "recording" : "NOT recording")}, transmit {(live.TransmitEnabled ? "on" : "off")}.");
            return false;
        }

        private static Recorder FindOrCreateRecorder()
        {
            PhotonVoiceNetwork voice = PhotonVoiceNetwork.Instance;

            Recorder recorder = voice != null ? voice.PrimaryRecorder : null;
            if (recorder == null)
            {
                foreach (Recorder candidate in Object.FindObjectsByType<Recorder>(FindObjectsSortMode.None))
                {
                    if (candidate != null)
                    {
                        recorder = candidate;
                        break;
                    }
                }
            }

            if (recorder == null && voice != null)
            {
                recorder = voice.gameObject.AddComponent<Recorder>();
                recorder.TransmitEnabled = true; // A brand new recorder starts muted; the game's own one transmits
            }

            // The voice view sends whatever the voice object's primary recorder records
            if (recorder != null && voice != null && voice.PrimaryRecorder != recorder)
                voice.PrimaryRecorder = recorder;

            return recorder;
        }
    }
}
