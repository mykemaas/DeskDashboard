using System.Device.Gpio;
using DeskDashboard.Core.Kvm;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App.Kvm;

/// <summary>
/// The KVM button through the PC817C optocoupler on GPIO17 (plan/09 § Interface circuit; Phase 0.7). The pin is opened
/// once, driven low, and held high for the pulse. Low again on dispose, so a crash mid-pulse can't hold the button.
/// </summary>
public sealed class GpioKvmSwitchDriver : IKvmSwitchDriver, IDisposable
{
    private readonly GpioController _gpio;
    private readonly int _pin;

    public GpioKvmSwitchDriver(IOptions<KvmOptions> options, ILogger<GpioKvmSwitchDriver> logger)
    {
        _pin = options.Value.Switch.GpioPin;
        _gpio = new GpioController();
        _gpio.OpenPin(_pin, PinMode.Output, PinValue.Low);
        logger.LogInformation("KVM button on GPIO{Pin}", _pin);
    }

    public string Name => $"gpio{_pin}";

    public bool IsHardware => true;

    public async Task PulseAsync(TimeSpan duration, CancellationToken ct)
    {
        _gpio.Write(_pin, PinValue.High);
        try
        {
            // Not cancellable: a half-length press is worse than finishing it.
            await Task.Delay(duration, CancellationToken.None);
        }
        finally
        {
            _gpio.Write(_pin, PinValue.Low);
        }
    }

    public void Dispose()
    {
        try { _gpio.Write(_pin, PinValue.Low); } catch (InvalidOperationException) { }
        _gpio.Dispose();
    }

    /// <summary>The GPIO driver on the Pi, or the fake (simulating agents in Development) anywhere else.</summary>
    public static IKvmSwitchDriver Create(IServiceProvider sp)
    {
        var env = sp.GetRequiredService<IHostEnvironment>();
        var logger = sp.GetRequiredService<ILogger<GpioKvmSwitchDriver>>();
        if (OperatingSystem.IsLinux() && File.Exists("/dev/gpiochip0"))
        {
            try
            {
                return new GpioKvmSwitchDriver(sp.GetRequiredService<IOptions<KvmOptions>>(), logger);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
            {
                logger.LogError(ex, "Couldn't open the KVM button's GPIO pin; switching is disabled");
            }
        }
        return new FakeKvmSwitchDriver(sp.GetRequiredService<KvmStateService>(), simulate: env.IsDevelopment());
    }
}
