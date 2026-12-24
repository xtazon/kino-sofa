using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace KinoSofa;

/// <summary>
/// The microphone of a Google TV remote (Chromecast). Windows does not know it as a microphone: the remote sends its sound
/// through Google's "voice over Bluetooth" service while the microphone button is held.
/// </summary>
public sealed class RemoteVoice : IDisposable
{
    private static readonly Guid ServiceId = new("AB5E0001-5A21-4F05-BC7D-AF01F617B664");
    private static readonly Guid CommandId = new("AB5E0002-5A21-4F05-BC7D-AF01F617B664");
    private static readonly Guid AudioId = new("AB5E0003-5A21-4F05-BC7D-AF01F617B664");
    private static readonly Guid ControlId = new("AB5E0004-5A21-4F05-BC7D-AF01F617B664");
    /// <summary>What can you do? Version 1.0, both sound qualities, all ways of using the button. The remote answers and then sends sound by itself.</summary>
    private static readonly byte[] AskAbilities = [0x0A, 0x01, 0x00, 0x00, 0x03, 0x03];
    private static readonly byte[] OpenMicrophone = [0x0C, 0x00];

    private BluetoothLEDevice? _device;
    private GattDeviceService? _service;
    private GattCharacteristic? _command, _audio, _control;
    private readonly Adpcm _decoder = new();
    private bool _connecting;
    private bool _doubled;   // 8 kHz sound: every value is given twice, because the speech model wants 16 kHz

    /// <summary>The button is held and sound comes. All three come from a thread of Windows.</summary>
    public event Action? Started;
    /// <summary>Sound: 16 kHz, 16 bit, one channel.</summary>
    public event Action<byte[]>? Sound;
    /// <summary>The button was let go.</summary>
    public event Action? Stopped;

    /// <summary>A remote is paired with this PC. It can be asleep.</summary>
    public bool IsFound => _service is not null;

    /// <summary>Finds a paired remote. Without one, or without Bluetooth, nothing happens. Safe to call again and again.</summary>
    public async Task ConnectAsync()
    {
        if (_connecting || _service is not null) return;
        _connecting = true;
        try
        {
            {
                var found = await DeviceInformation.FindAllAsync(GattDeviceService.GetDeviceSelectorFromUuid(ServiceId));
                foreach (var one in found)
                {
                    if (await GattDeviceService.FromIdAsync(one.Id) is not { } service) continue;
                    var all = (await service.GetCharacteristicsAsync(BluetoothCacheMode.Cached)).Characteristics;
                    _command = all.FirstOrDefault(c => c.Uuid == CommandId);
                    _audio = all.FirstOrDefault(c => c.Uuid == AudioId);
                    _control = all.FirstOrDefault(c => c.Uuid == ControlId);
                    if (_command is null || _audio is null || _control is null)
                    {
                        service.Dispose();
                        _control = null;
                        continue;
                    }
                    _service = service;
                    _audio.ValueChanged += (_, e) => OnSound(e.CharacteristicValue.ToArray());
                    _control.ValueChanged += (_, e) => OnControl(e.CharacteristicValue.ToArray());
                    _device = await BluetoothLEDevice.FromIdAsync(service.Session.DeviceId.Id);
                    // The remote sleeps when nobody uses it. After waking up it must be asked again.
                    if (_device is not null) _device.ConnectionStatusChanged += (device, _) =>
                    {
                        if (device.ConnectionStatus == BluetoothConnectionStatus.Connected) _ = PrepareAsync();
                        else Stopped?.Invoke();
                    };
                    break;
                }
            }
            if (_service is not null) await PrepareAsync();
        }
        catch (Exception ex) { App.Log("Remote microphone: " + ex.Message); }
        finally { _connecting = false; }
    }

    private async Task PrepareAsync()
    {
        try
        {
            foreach (var c in new[] { _audio!, _control! })
                await c.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify);
            await SendAsync(AskAbilities);
        }
        catch (Exception ex) { App.Log("Remote microphone: " + ex.Message); }
    }

    private async Task SendAsync(byte[] data) => await _command!.WriteValueAsync(data.AsBuffer(), GattWriteOption.WriteWithoutResponse);

    private void OnControl(byte[] data)
    {
        switch (data.Length == 0 ? -1 : data[0])
        {
            case 0x04:   // sound starts: reason, quality (1 = 8 kHz, 2 = 16 kHz), number
                _decoder.Reset();
                _doubled = data.Length > 2 && data[2] == 1;
                Started?.Invoke();
                break;
            case 0x0A when data.Length >= 7:   // where the decoder must be now, in case a piece was lost
                _decoder.Set((short)(data[4] << 8 | data[5]), data[6]);
                break;
            case 0x00:
                Stopped?.Invoke();
                break;
            case 0x08:   // an older way: the remote asks first
                _ = OpenAsync();
                break;
        }
    }

    private async Task OpenAsync()
    {
        try { await SendAsync(OpenMicrophone); }
        catch (Exception ex) { App.Log("Remote microphone: " + ex.Message); }
    }

    private void OnSound(byte[] data) => Sound?.Invoke(_decoder.Decode(data, _doubled));

    public void Dispose()
    {
        _service?.Dispose();
        _device?.Dispose();
        _service = null;
        _device = null;
    }
}

/// <summary>IMA ADPCM: each half byte says how much the sound goes up or down.</summary>
public sealed class Adpcm
{
    private static readonly int[] Steps =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209,
        230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024,
        3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
    ];
    private static readonly int[] Moves = [-1, -1, -1, -1, 2, 4, 6, 8];
    private int _value, _step;

    public void Reset() => Set(0, 0);
    public void Set(short value, int step) => (_value, _step) = (value, Math.Clamp(step, 0, Steps.Length - 1));

    /// <param name="twice">Gives every value two times.</param>
    public byte[] Decode(byte[] data, bool twice)
    {
        var result = new byte[data.Length * (twice ? 8 : 4)];
        var at = 0;
        foreach (var pair in data)
            foreach (var code in new[] { pair >> 4, pair & 15 })
            {
                var step = Steps[_step];
                var change = step >> 3;
                if ((code & 4) != 0) change += step;
                if ((code & 2) != 0) change += step >> 1;
                if ((code & 1) != 0) change += step >> 2;
                _value = Math.Clamp(_value + ((code & 8) != 0 ? -change : change), short.MinValue, short.MaxValue);
                _step = Math.Clamp(_step + Moves[code & 7], 0, Steps.Length - 1);
                for (var i = twice ? 2 : 1; i > 0; i--)
                {
                    result[at++] = (byte)_value;
                    result[at++] = (byte)(_value >> 8);
                }
            }
        return result;
    }
}
