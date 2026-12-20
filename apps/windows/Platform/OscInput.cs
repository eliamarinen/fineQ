using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Platform
{
    /// <summary>
    /// Inbound OSC remote control: a UDP listener bound to <c>127.0.0.1:&lt;listenPort&gt;</c>
    /// that hands each received datagram to <see cref="Core.HandleOscPacket(byte[])"/>.
    ///
    /// OSC decoding and address resolution (standard commands, bundles and per-cue triggers)
    /// live in the Rust core, exactly as on macOS; this class is only the socket transport.
    /// Packets larger than the core's 4096-byte limit are dropped before the call.
    ///
    /// <see cref="Configure"/> is idempotent: enabling with the same port is a no-op, disabling
    /// closes the socket, and a port change rebinds. Receiving runs on its own background
    /// thread, so callers (App/WorkspaceViewModel settings) never block.
    /// </summary>
    internal sealed class OscInput : IDisposable
    {
        /// <summary>Matches the core's inbound packet limit.</summary>
        private const int MaxPacketBytes = 4096;

        private readonly Func<Core?> _coreProvider;
        private readonly object _gate = new();

        private Socket? _socket;
        private Thread? _thread;
        private ushort _port;
        private bool _listening;
        private bool _disposed;

        internal OscInput(Func<Core?> coreProvider)
        {
            _coreProvider = coreProvider ?? throw new ArgumentNullException(nameof(coreProvider));
        }

        /// <summary>
        /// Cue id is always empty here; the code and message explain a bind/receive failure.
        /// Raised on whichever thread hit the failure (UI when binding, listener thread when receiving).
        /// </summary>
        internal event Action<string, string, string>? Error;

        /// <summary>True while a socket is bound and the receive thread is running.</summary>
        internal bool IsListening
        {
            get
            {
                lock (_gate)
                {
                    return _listening;
                }
            }
        }

        /// <summary>The port currently bound, or 0 when stopped.</summary>
        internal ushort Port
        {
            get
            {
                lock (_gate)
                {
                    return _port;
                }
            }
        }

        /// <summary>
        /// Starts, keeps, or stops the listener. Returns true when the listener is bound and
        /// running after the call. A port of 0 is rejected while enabling.
        /// </summary>
        internal bool Configure(bool enabled, ushort port)
        {
            Socket? previousSocket;
            var result = false;
            string? error = null;

            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }

                if (enabled && _listening && _port == port)
                {
                    return true;
                }

                previousSocket = _socket;
                _socket = null;
                _thread = null;
                _listening = false;
                _port = 0;

                // Close while holding the gate so the old receive loop's IsActive check
                // cannot observe it as current once a replacement is installed. The loop
                // exits on its own; Configure never waits for it, so settings calls stay
                // non-blocking even with a driver that is slow to unblock a receive.
                previousSocket?.Dispose();

                if (enabled)
                {
                    if (port == 0)
                    {
                        error = "Can\u2019t listen for OSC: the listen port is 0.";
                    }
                    else
                    {
                        try
                        {
                            StartLocked(port);
                            result = true;
                        }
                        catch (Exception exception)
                        {
                            error = $"Can\u2019t listen on 127.0.0.1:{port}: {exception.Message}";
                        }
                    }
                }
            }

            if (error != null)
            {
                Report(error);
            }

            return result;
        }

        public void Dispose()
        {
            Socket? socket;
            Thread? thread;

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                socket = _socket;
                thread = _thread;
                _socket = null;
                _thread = null;
                _listening = false;
                _port = 0;
                socket?.Dispose();
            }

            if (thread != null && thread != Thread.CurrentThread)
            {
                thread.Join(500);
            }
        }

        private void StartLocked(ushort port)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                socket.ReceiveBufferSize = 64 * 1024;
                socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            _socket = socket;
            _port = port;
            _listening = true;
            _thread = new Thread(ReceiveLoop)
            {
                IsBackground = true,
                Name = $"FineQ OSC input :{port}"
            };
            _thread.Start(socket);
        }

        private void ReceiveLoop(object? state)
        {
            var socket = (Socket)state!;
            var buffer = new byte[MaxPacketBytes + 1];

            while (true)
            {
                int count;
                try
                {
                    count = socket.Receive(buffer);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException exception)
                {
                    if (!IsActive(socket))
                    {
                        return;
                    }
                    // Windows can surface an ICMP "port unreachable" from an earlier send as
                    // WSAECONNRESET on the next receive. That is transient for a listener.
                    if (exception.SocketErrorCode == SocketError.ConnectionReset ||
                        exception.SocketErrorCode == SocketError.Interrupted)
                    {
                        continue;
                    }
                    Fail(socket, "OSC listener stopped: " + exception.Message);
                    return;
                }
                catch (Exception exception)
                {
                    if (IsActive(socket))
                    {
                        Fail(socket, "OSC listener stopped: " + exception.Message);
                    }
                    return;
                }

                if (count <= 0 || count > MaxPacketBytes)
                {
                    // Oversized datagrams are truncated by the socket; the core would reject
                    // them anyway, so drop without allocating.
                    continue;
                }

                var core = _coreProvider();
                if (core == null)
                {
                    // The sink exists before Core.Live/AttachCore on startup; ignore early
                    // packets rather than queueing remote control for a stale show.
                    continue;
                }

                var packet = new byte[count];
                Buffer.BlockCopy(buffer, 0, packet, 0, count);

                try
                {
                    // Decodes standard commands, bundles and per-cue triggers in the core.
                    core.HandleOscPacket(packet);
                }
                catch (Exception exception)
                {
                    Report("OSC packet was rejected: " + exception.Message);
                }
            }
        }

        private bool IsActive(Socket socket)
        {
            lock (_gate)
            {
                return !_disposed && _listening && ReferenceEquals(_socket, socket);
            }
        }

        private void Fail(Socket socket, string message)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_socket, socket))
                {
                    return;
                }
                _socket = null;
                _thread = null;
                _listening = false;
                _port = 0;
            }

            try
            {
                socket.Dispose();
            }
            catch
            {
                // Best effort.
            }

            Report(message);
        }

        private void Report(string message)
        {
            try
            {
                Error?.Invoke(string.Empty, "AUDIO_OUTPUT_FAILED", message);
            }
            catch
            {
                // Error reporting must never take down the listener thread.
            }
        }
    }
}
