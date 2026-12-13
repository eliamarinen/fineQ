using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.Midi;
using NAudio.Wave;

namespace FineQ.Windows.Platform
{
    /// <summary>
    /// One audio output destination as shown in Settings.
    /// </summary>
    /// <param name="Id">
    /// Value stored in cue/show settings. Empty means "System Default"; otherwise it is
    /// <c>waveout:&lt;index&gt;:&lt;name&gt;</c>. A raw device name (as written by older patches
    /// or imported shows) is also accepted by <see cref="TryResolveAudioDevice"/>.
    /// </param>
    /// <param name="Name">Friendly name for the settings list.</param>
    /// <param name="WaveOutIndex">Index passed to <c>WaveOutEvent.DeviceNumber</c>; -1 = default.</param>
    internal sealed record AudioDeviceInfo(string Id, string Name, int WaveOutIndex);

    /// <summary>One MIDI output destination as shown in Settings.</summary>
    internal sealed record MidiDestinationInfo(string Id, string Name, int DeviceIndex);

    /// <summary>
    /// Enumerates the machine's audio and MIDI outputs and resolves the strings stored in
    /// cues/patch settings back to a concrete device.
    ///
    /// Audio uses the WinMM (waveOut) device list because the playback layer uses
    /// <c>WaveOutEvent</c> (see AudioOutput). WaveOut indices can shift when devices are added
    /// or removed, so a stored id carries the friendly name and is re-resolved by name first.
    /// </summary>
    internal static class DeviceRegistry
    {
        internal const string DefaultAudioDeviceId = "";
        internal const string AudioIdPrefix = "waveout:";

        /// <summary>Audio destinations, with a synthetic System Default entry first.</summary>
        internal static IReadOnlyList<AudioDeviceInfo> AudioDevices()
        {
            var devices = new List<AudioDeviceInfo>
            {
                new(DefaultAudioDeviceId, DefaultDeviceLabel(), -1)
            };

            foreach (var device in WaveOutDevices())
            {
                devices.Add(device);
            }

            return devices;
        }

        /// <summary>MIDI output destinations in WinMM order.</summary>
        internal static IReadOnlyList<MidiDestinationInfo> MidiDestinations()
        {
            var destinations = new List<MidiDestinationInfo>();

            int count;
            try
            {
                count = MidiOut.NumberOfDevices;
            }
            catch
            {
                count = 0;
            }

            for (var index = 0; index < count; index++)
            {
                try
                {
                    var name = MidiOut.DeviceInfo(index).ProductName?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        name = $"MIDI Output {index + 1}";
                    }
                    // MIDI cues store the destination by name, so the name is also the id.
                    destinations.Add(new MidiDestinationInfo(name, name, index));
                }
                catch
                {
                    // A driver that cannot answer getDevCaps is not usable; skip it.
                }
            }

            return destinations;
        }

        /// <summary>
        /// Persistable audio output ids for <c>CueDto.DeviceUid</c>, aligned 1:1 with
        /// <see cref="AudioDeviceNames"/>. The synthetic System Default entry is omitted; use
        /// <c>null</c> or an empty string for "follow the patch / system default".
        ///
        /// Ids are <c>waveout:&lt;index&gt;:&lt;friendly name&gt;</c>. The index is re-resolved
        /// against the friendly name on playback, so a stored id survives device reordering;
        /// imported shows that stored a plain friendly name are accepted too.
        /// </summary>
        internal static IReadOnlyList<string> AudioDeviceIds =>
            AudioDeviceValues(device => device.Id);

        /// <summary>Display names aligned 1:1 with <see cref="AudioDeviceIds"/>.</summary>
        internal static IReadOnlyList<string> AudioDeviceNames =>
            AudioDeviceValues(device => device.Name);

        /// <summary>
        /// Alias of <see cref="AudioDeviceIds"/>: the cue field is named <c>DeviceUid</c>, so
        /// callers that use "UID" terminology can read the same persistable values.
        /// </summary>
        internal static IReadOnlyList<string> AudioDeviceUids => AudioDeviceIds;

        /// <summary>
        /// Persistable MIDI destination ids for <c>CueDto.MidiDestination</c>, aligned with
        /// <see cref="MidiDestinationNames"/>. MIDI cues store the WinMM product name, so the
        /// id and the label are the same string.
        /// </summary>
        internal static IReadOnlyList<string> MidiDestinationIds =>
            MidiDestinationValues(destination => destination.Id);

        /// <summary>Display names aligned 1:1 with <see cref="MidiDestinationIds"/>.</summary>
        internal static IReadOnlyList<string> MidiDestinationNames =>
            MidiDestinationValues(destination => destination.Name);

        private static IReadOnlyList<string> AudioDeviceValues(Func<AudioDeviceInfo, string> selector)
        {
            var values = new List<string>();
            foreach (var device in AudioDevices())
            {
                // Skip the synthetic System Default entry: callers add a null/empty option.
                if (device.WaveOutIndex < 0)
                {
                    continue;
                }
                values.Add(selector(device));
            }
            return values;
        }

        private static IReadOnlyList<string> MidiDestinationValues(Func<MidiDestinationInfo, string> selector)
        {
            var values = new List<string>();
            foreach (var destination in MidiDestinations())
            {
                values.Add(selector(destination));
            }
            return values;
        }

        /// <summary>
        /// Resolves a cue/patch audio device string to a WaveOut device number.
        /// Null, empty, "default" and "system default" mean the current default device.
        /// Returns false when an explicit device is no longer present (the caller reports the
        /// output as offline, matching the macOS app).
        /// </summary>
        internal static bool TryResolveAudioDevice(string? device, out int waveOutIndex)
        {
            waveOutIndex = -1;
            if (string.IsNullOrWhiteSpace(device) || IsDefaultName(device))
            {
                return true;
            }

            var value = device.Trim();
            if (value.StartsWith("System Default", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Our own ids carry the index; prefer the index when the slot still has the same
            // name, otherwise fall through to name matching.
            if (value.StartsWith(AudioIdPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = value.Substring(AudioIdPrefix.Length);
                var separator = rest.IndexOf(':');
                if (separator > 0 && int.TryParse(rest.Substring(0, separator), out var index))
                {
                    var recordedName = rest.Substring(separator + 1);
                    var currentName = CapabilityName(index);
                    if (currentName != null &&
                        (recordedName.Length == 0 ||
                         string.Equals(currentName, recordedName, StringComparison.OrdinalIgnoreCase)))
                    {
                        waveOutIndex = index;
                        return true;
                    }
                }
            }

            foreach (var candidate in WaveOutDevices())
            {
                if (string.Equals(candidate.Name, value, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.Id, value, StringComparison.OrdinalIgnoreCase))
                {
                    waveOutIndex = candidate.WaveOutIndex;
                    return true;
                }
            }

            // A raw WaveOut index (some imported shows store the integer).
            if (int.TryParse(value, out var numeric) && numeric >= 0)
            {
                if (CapabilityName(numeric) != null)
                {
                    waveOutIndex = numeric;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// WaveOut endpoints without the synthetic default entry or the COM-based default
        /// label, so resolution on the audio thread does not touch WASAPI/COM.
        /// </summary>
        private static IEnumerable<AudioDeviceInfo> WaveOutDevices()
        {
            int count;
            try
            {
                count = WaveOut.DeviceCount;
            }
            catch
            {
                count = 0;
            }

            for (var index = 0; index < count; index++)
            {
                var name = CapabilityName(index);
                if (name == null)
                {
                    continue;
                }
                yield return new AudioDeviceInfo($"{AudioIdPrefix}{index}:{name}", name, index);
            }
        }

        /// <summary>Resolves a MIDI cue destination by name (or numeric index).</summary>
        internal static bool TryResolveMidiDestination(string? destination, out MidiDestinationInfo info)
        {
            info = null!;
            if (string.IsNullOrWhiteSpace(destination))
            {
                return false;
            }

            var value = destination.Trim();
            foreach (var candidate in MidiDestinations())
            {
                if (string.Equals(candidate.Name, value, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.Id, value, StringComparison.OrdinalIgnoreCase))
                {
                    info = candidate;
                    return true;
                }
            }

            // A numeric destination index is accepted so settings can store a compact id.
            if (int.TryParse(value, out var index))
            {
                foreach (var candidate in MidiDestinations())
                {
                    if (candidate.DeviceIndex == index)
                    {
                        info = candidate;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsDefaultName(string value) =>
            string.Equals(value.Trim(), "default", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value.Trim(), "system default", StringComparison.OrdinalIgnoreCase);

        private static string? CapabilityName(int index)
        {
            try
            {
                var name = WaveOut.GetCapabilities(index).ProductName?.Trim();
                return string.IsNullOrWhiteSpace(name) ? $"Output {index + 1}" : name;
            }
            catch
            {
                return null;
            }
        }

        private static string DefaultDeviceLabel()
        {
            var name = DefaultDeviceName();
            return string.IsNullOrWhiteSpace(name) ? "System Default" : $"System Default ({name})";
        }

        /// <summary>
        /// Friendly name of the current default render endpoint, used only as a label.
        /// Playback still opens WaveOut device -1 so it follows default-device changes.
        /// </summary>
        private static string? DefaultDeviceName()
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return device.FriendlyName?.Trim();
            }
            catch
            {
                return null;
            }
        }
    }
}
