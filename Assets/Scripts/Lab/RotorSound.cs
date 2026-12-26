using System;
using SoraFlightLab.Evtol;
using UnityEngine;

namespace SoraFlightLab.Lab
{
    /// Rotor noise from one propeller recording: a voice for the lifting rotors and one for the pushers (tilting rotors lift).
    /// The pitch puts the recording's blade-passing tone on the rotor's own; the level follows thrust and tip speed.
    public sealed class RotorSound
    {
        const float ClipTone = 107.3f;      // Hz, blade-passing tone measured in PROP.wav
        const float LoudTip = 220, Level = 0.4f;
        readonly AudioSource[] voices = new AudioSource[2]; readonly float[] pitch = { 0.3f, 0.3f }, level = new float[2];

        public RotorSound(GameObject at, AudioClip clip)
        {
            if (clip != null) clip.LoadAudioData(); // or the first take-off is silent
            for (int i = 0; i < 2; i++)
            {
                AudioSource s = voices[i] = at.AddComponent<AudioSource>(); s.clip = clip; s.loop = true; s.playOnAwake = false; s.volume = 0; s.spatialBlend = 1; s.spread = 60;
                // Scrubbing and fast playback jump the aircraft about, which Doppler would turn into shrieks.
                s.dopplerLevel = 0; s.rolloffMode = AudioRolloffMode.Logarithmic; s.minDistance = 20; s.maxDistance = 3000;
            }
        }

        /// omega in rad/s and thrust in N, by rotor.
        public void Set(AircraftModel m, Func<int, double> omega, Func<int, double> thrust)
        {
            for (int v = 0; v < 2; v++)
            {
                double tone = 0, tip = 0, pull = 0; int n = 0;
                for (int i = 0; i < m.rotors.Length; i++)
                {
                    RotorDef d = m.rotors[i].def; double w = omega(i); if (d.IsLifter == (v == 1) || w < 5) continue;
                    tone += d.blades * w / (2 * Math.PI); tip += w * d.radius; pull += Math.Abs(thrust(i)); n++;
                }
                level[v] = n == 0 ? 0 : Level * Mathf.Clamp01((float)(tip / n / LoudTip * Math.Sqrt(pull / m.Weight))); if (n > 0) pitch[v] = Mathf.Clamp((float)(tone / n) / ClipTone, 0.1f, 3);
            }
            Play();
        }

        public void Silence() { level[0] = level[1] = 0; Play(); }

        void Play()
        {
            float k = 1 - Mathf.Exp(-10 * Time.unscaledDeltaTime);
            for (int v = 0; v < 2; v++)
            {
                AudioSource s = voices[v]; if (s.clip == null) continue; s.volume = Mathf.Lerp(s.volume, level[v], k); s.pitch = Mathf.Lerp(s.pitch, pitch[v], k);
                if (s.volume > 0.002f) { if (!s.isPlaying) { s.pitch = pitch[v]; s.Play(); } } else if (level[v] == 0 && s.isPlaying) s.Pause();
            }
        }
    }
}
