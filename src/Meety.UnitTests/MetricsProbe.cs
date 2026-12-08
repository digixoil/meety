using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Meety.Server.Api;
using Meety.Server.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.UnitTests;

/// <summary>Real <see cref="MeetyMetrics"/> on their own meter factory, with every measurement
/// recorded: instrument name and tags.</summary>
internal sealed class MetricsProbe : IDisposable
{
    private static readonly ServiceProvider Shared = new ServiceCollection().AddMetrics().BuildServiceProvider();

    /// <summary>Metrics nobody listens to, for tests about something else.</summary>
    public static MeetyMetrics Unobserved { get; } = new(Shared.GetRequiredService<IMeterFactory>(), new UpstreamAdmission());

    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly MeterListener _listener = new();

    public MetricsProbe(UpstreamAdmission? admission = null, Meety.Server.Conferences.RoomCreationGate? gate = null)
    {
        IMeterFactory meters = _services.GetRequiredService<IMeterFactory>();
        Metrics = new MeetyMetrics(meters, admission ?? new UpstreamAdmission(), gate);
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            // Only this probe's meter: tests in parallel create meters of the same name.
            if (ReferenceEquals(instrument.Meter.Scope, meters))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.Start();
    }

    public MeetyMetrics Metrics { get; }

    public ConcurrentQueue<Measurement> Measurements { get; } = new();

    /// <summary>The tag sets recorded on <paramref name="instrument"/>, as "name=value" joined by ",".</summary>
    public IReadOnlyList<string> Tags(string instrument) =>
        [.. Measurements.Where(measurement => measurement.Instrument == instrument).Select(measurement => measurement.Tags)];

    public void Observe() => _listener.RecordObservableInstruments();

    public void Dispose()
    {
        _listener.Dispose();
        _services.Dispose();
    }

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        List<string> parts = [];
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            parts.Add($"{tag.Key}={tag.Value}");
        }

        Measurements.Enqueue(new Measurement(instrument.Name, value, string.Join(",", parts.Order(StringComparer.Ordinal))));
    }

    public sealed record Measurement(string Instrument, double Value, string Tags);
}
