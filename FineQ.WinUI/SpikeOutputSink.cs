using System.Collections.Concurrent;
using uniffi.fineq_ffi;

namespace FineQ_WinUI;

/// <summary>
/// Spike-only sink. It satisfies the UniFFI callback interface without touching an
/// audio device, so the WinUI spike can prove that the native library loads and the
/// live core constructs. The real WindowsOutputSink is linked in a later phase.
/// </summary>
internal sealed class SpikeOutputSink : OutputSink
{
    public ConcurrentQueue<OutputEvent> Events { get; } = new();

    public void Enqueue(OutputEvent @event) => Events.Enqueue(@event);
}
