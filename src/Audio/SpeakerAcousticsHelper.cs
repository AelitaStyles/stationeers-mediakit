// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System.Collections.Generic;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Inventory;
using Assets.Scripts.Objects.Electrical;
using Stationeers.ModKit;
using UnityEngine;

namespace Stationeers.MediaKit;

/// <summary>
/// Shared 3D <see cref="AudioSource"/> / <see cref="AudioLowPassFilter"/> creation, proximity checks,
/// and acoustic evaluation wrappers for <see cref="PassiveSpeaker"/> voices.
/// </summary>
public static class SpeakerAcousticsHelper {
	/// <summary>Distance (metres) at which spatial speaker audio starts attenuating.</summary>
	public const float MinDistanceMeters = 2.5f;

	/// <summary>Maximum audible distance (metres) for spatial speaker voices.</summary>
	public const float MaxDistanceMeters = 41f;

	/// <summary>Squared proximity distance (~45 m) for streaming audio on nearby speakers.</summary>
	public const float ProximityStreamDistanceSq = 45f * 45f;

	/// <summary>Interval (seconds) between atmospheric pressure and occlusion linecasts.</summary>
	public const float AcousticsIntervalSeconds = 0.15f;

	/// <summary>Local-space offset applied to audio emitter hosts mounted on a Passive Speaker.</summary>
	public static readonly Vector3 SpeakerAudioOffset = new(0f, 0.5f, 0.3f);

	/// <summary>Default unobstructed low-pass filter cutoff frequency.</summary>
	public const float DefaultCutoffHz = WorldAcoustics.DefaultCutoffHz;

	/// <summary>Creates a child emitter <see cref="GameObject"/> positioned at <see cref="SpeakerAudioOffset"/> on <paramref name="speaker"/>.</summary>
	public static GameObject CreateVoiceHost(PassiveSpeaker speaker, string hostName) {
		if (speaker == null) {
			return null;
		}
		GameObject host = new(hostName);
		host.transform.SetParent(speaker.transform, worldPositionStays: false);
		host.transform.localPosition = SpeakerAudioOffset;
		host.transform.localRotation = Quaternion.identity;
		return host;
	}

	/// <summary>Adds and configures a spatial 3D <see cref="AudioSource"/> wired to the game's Master mixer group.</summary>
	public static AudioSource AddSpatialAudioSource(GameObject host, bool loop) {
		if (host == null) {
			return null;
		}
		return SpatialAudioHelper.ConfigureSpatialSource(
			host.AddComponent<AudioSource>(),
			MinDistanceMeters,
			MaxDistanceMeters,
			loop,
			AudioMixerHelper.Master
		);
	}

	/// <summary>Adds an <see cref="AudioLowPassFilter"/> initialised to <see cref="DefaultCutoffHz"/>.</summary>
	public static AudioLowPassFilter AddLowPassFilter(GameObject host) {
		if (host == null) {
			return null;
		}
		AudioLowPassFilter lpf = host.AddComponent<AudioLowPassFilter>();
		lpf.cutoffFrequency = DefaultCutoffHz;
		return lpf;
	}

	/// <summary>Smoothly interpolates <paramref name="lowPass"/> towards <paramref name="targetCutoffHz"/>.</summary>
	public static void LerpLowPass(AudioLowPassFilter lowPass, float targetCutoffHz) {
		if (lowPass != null) {
			lowPass.cutoffFrequency = Mathf.Lerp(lowPass.cutoffFrequency, targetCutoffHz, 0.25f);
		}
	}

	/// <summary>Updates a looping or streaming <see cref="AudioSource"/> clip, volume, and play/stop state.</summary>
	public static void ApplyAudioLayer(AudioSource src, AudioClip clip, bool play, float volume) {
		if (src == null) {
			return;
		}
		if (!play || clip == null) {
			if (src.isPlaying) {
				src.Stop();
			}
			return;
		}
		src.volume = volume;
		if (src.clip != clip) {
			src.clip = clip;
		}
		if (!src.isPlaying) {
			src.Play();
		}
	}

	/// <summary>Returns <c>true</c> when the local listener is within <paramref name="maxDistanceSq"/> of <paramref name="consolePos"/> or any alive speaker.</summary>
	public static bool IsListenerInRange(Vector3 consolePos, IEnumerable<PassiveSpeaker> speakers, float maxDistanceSq = ProximityStreamDistanceSq) {
		if (ModRuntime.IsHeadless) {
			return false;
		}
		Vector3 listenerPos = InventoryManager.ParentPosition;
		if ((consolePos - listenerPos).sqrMagnitude <= maxDistanceSq) {
			return true;
		}
		if (speakers == null) {
			return false;
		}
		foreach (PassiveSpeaker speaker in speakers) {
			if (ThingLifetime.IsAlive(speaker) && (speaker.Position - listenerPos).sqrMagnitude <= maxDistanceSq) {
				return true;
			}
		}
		return false;
	}

	/// <summary>Computes atmospheric + line-of-sight volume multiplier and low-pass cutoff for a speaker.</summary>
	public static void Evaluate(WorldGrid speakerGrid, Vector3 speakerPos, Vector3 listenerPos, out float volumeScale, out float targetCutoffHz) =>
		WorldAcoustics.Evaluate(speakerGrid, speakerPos, listenerPos, out volumeScale, out targetCutoffHz);
}
