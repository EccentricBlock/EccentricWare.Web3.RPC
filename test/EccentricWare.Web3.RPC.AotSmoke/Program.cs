using System.Diagnostics.Tracing;
using EccentricWare.Web3.DataTypes;

// P0: the library has no public types yet, so the app calls DataTypes directly.
// The csproj roots both assemblies whole; see its comment for the EF Core converters it cannot cover.
if (!uint256.TryParse("0x1a", null, out var value) || (ulong)value != 26UL)
{
    Console.Error.WriteLine("uint256 parse failed");
    return 1;
}

Console.WriteLine($"uint256 parse: {(ulong)value}");

// Spec U12. EventSource.IsSupported is internal; it reads this feature switch and
// defaults to true when the switch is absent. Native AOT sets it from EventSourceSupport.
const string EventSourceSwitch = "System.Diagnostics.Tracing.EventSource.IsSupported";
var switchSet = AppContext.TryGetSwitch(EventSourceSwitch, out var switchValue);
var isSupported = !switchSet || switchValue;
Console.WriteLine($"{EventSourceSwitch} switch set: {switchSet}, value: {switchValue}");
Console.WriteLine($"EventSource.IsSupported (effective): {isSupported}");

// Behavioural check: a listener sees the runtime's built-in event sources only when supported.
using var listener = new SourceCountingListener();
Console.WriteLine($"EventSources seen by an EventListener: {listener.SourceCount}");
return 0;

internal sealed class SourceCountingListener : EventListener
{
    public int SourceCount { get; private set; }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        SourceCount++;
        base.OnEventSourceCreated(eventSource);
    }
}
