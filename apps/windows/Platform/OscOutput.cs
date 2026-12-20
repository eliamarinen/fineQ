using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Platform
{
    /// <summary>
    /// Sends the OSC packet bytes produced by the Rust core over UDP.
    ///
    /// Host and port come from the event (cue destination, falling back to the patch), so no
    /// per-show configuration is needed here. Sockets are cached per resolved endpoint and
    /// used from a dedicated background thread; a send failure is reported and the socket is
    /// dropped so the next cue reopens it.
    ///
    /// When the app tells this class about fineQ's own OSC listener, a cue addressed to the
    /// local listener on a loopback address is rejected instead of feeding back into the
    /// input trigger path (same guard as the macOS app).
    /// </summary>
    internal sealed class OscOutput : IDisposable
    {
        private readonly Dictionary<string, UdpClient> _sockets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IPAddress> _addresses = new(StringComparer.OrdinalIgnoreCase);
        private readonly SerialWorker _worker;
        private volatile bool _disposed;

        internal OscOutput()
        {
            _worker = new SerialWorker("FineQ OSC output");
            _worker.UnhandledException += exception =>
                Report(string.Empty, "AUDIO_OUTPUT_FAILED", "OSC output error: " + exception.Message);
        }

        /// <summary>Cue id (empty for worker-level failures), stable error code and message.</summary>
        internal event Action<string, string, string>? Error;

        /// <summary>Set by the sink from the show settings; enables the loopback guard.</summary>
        internal bool ListenEnabled { get; set; }

        /// <summary>The port fineQ listens on, used by the loopback guard.</summary>
        internal ushort ListenPort { get; set; }

        internal void Enqueue(OutputEvent.Osc osc) => Post(() => Send(osc));

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _worker.Post(CloseAll);
            _disposed = true;
            _worker.Dispose();
        }

        private void Post(Action action)
        {
            if (!_disposed)
            {
                _worker.Post(action);
            }
        }

        private void Send(OutputEvent.Osc e)
        {
            if (string.IsNullOrWhiteSpace(e.Host) || e.Port == 0)
            {
                Report(e.Id, "AUDIO_OUTPUT_FAILED", "Check the OSC address, host and port");
                return;
            }

            var packet = e.Packet;
            if (packet == null || packet.Length == 0 || packet[0] != (byte)'/')
            {
                Report(e.Id, "AUDIO_OUTPUT_FAILED", "Check the OSC address, host and port");
                return;
            }

            if (IsLocalLoop(e.Host, e.Port))
            {
                Report(
                    e.Id,
                    "AUDIO_OUTPUT_FAILED",
                    "OSC destination is fineQ's own listener; choose a different host or port");
                return;
            }

            try
            {
                var host = e.Host.Trim();
                IPAddress? address;
                if (!_addresses.TryGetValue(host, out address))
                {
                    address = Resolve(host);
                    if (address == null)
                    {
                        Report(e.Id, "AUDIO_OUTPUT_FAILED", "Couldn't resolve the OSC host");
                        return;
                    }
                    _addresses[host] = address;
                }
                if (address == null)
                {
                    return;
                }

                var key = address + ":" + e.Port;
                if (!_sockets.TryGetValue(key, out var socket))
                {
                    socket = new UdpClient(address.AddressFamily);
                    if (address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        socket.EnableBroadcast = true;
                    }
                    socket.Connect(address, e.Port);
                    _sockets[key] = socket;
                }

                socket.Send(packet, packet.Length);
            }
            catch (Exception exception)
            {
                DropSocketFor(e);
                Report(
                    e.Id,
                    "AUDIO_OUTPUT_FAILED",
                    "Couldn't send OSC message: " + exception.Message);
            }
        }

        private bool IsLocalLoop(string host, ushort port)
        {
            if (!ListenEnabled || ListenPort == 0 || port != ListenPort)
            {
                return false;
            }

            var value = host.Trim();
            return string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(value, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(value, "::1", StringComparison.OrdinalIgnoreCase);
        }

        private static IPAddress? Resolve(string host)
        {
            if (IPAddress.TryParse(host, out var parsed))
            {
                return parsed;
            }

            IPAddress? fallback = null;
            foreach (var address in Dns.GetHostAddresses(host))
            {
                if (address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return address;
                }
                if (address.AddressFamily == AddressFamily.InterNetworkV6 && fallback == null)
                {
                    fallback = address;
                }
            }
            return fallback;
        }

        private void DropSocketFor(OutputEvent.Osc e)
        {
            // Best effort: remove any cached socket whose key ends with this port. A DNS
            // failure leaves the cache untouched, which is harmless.
            var suffix = ":" + e.Port;
            foreach (var key in new List<string>(_sockets.Keys))
            {
                if (!key.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }
                if (_sockets.Remove(key, out var socket))
                {
                    try
                    {
                        socket.Dispose();
                    }
                    catch
                    {
                        // Best effort.
                    }
                }
            }
        }

        private void CloseAll()
        {
            foreach (var socket in _sockets.Values)
            {
                try
                {
                    socket.Dispose();
                }
                catch
                {
                    // Best effort on shutdown.
                }
            }
            _sockets.Clear();
        }

        private void Report(string id, string code, string message)
        {
            try
            {
                Error?.Invoke(id, code, message);
            }
            catch
            {
                // Error reporting must never take down the output thread.
            }
        }
    }
}
