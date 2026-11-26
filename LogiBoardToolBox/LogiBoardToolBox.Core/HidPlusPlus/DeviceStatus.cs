using System.Buffers.Binary;

namespace LogiBoardToolBox.Core.HidPlusPlus;

public sealed record DeviceStatus(int? Battery, byte Charging, string Firmware, string FirmwareRaw, int? Millivolts = null);

public static class DeviceStatusReader
{
    public static async Task<DeviceStatus> ReadAsync(HidPlusPlusClient client, CancellationToken cancellationToken = default)
    {
        int? battery = null; byte charging = 255; string firmware = "", raw = "";
        var power = await client.GetFeatureAsync(0x1004, cancellationToken);
        if (power != 0) { var report = await client.CallAsync(power, 1, [], cancellationToken); if (report[0] <= 100) battery = report[0]; charging = report[2]; }
        else
        {
            power = await client.GetFeatureAsync(0x1000, cancellationToken);
            if (power != 0) { var report = await client.CallAsync(power, 0, [], cancellationToken); if (report[0] <= 100) battery = report[0]; charging = report[2]; }
        }
        int? millivolts = null;
        if (battery is null && charging == 255)
        {
            // 0x1001 battery voltage (G502/G703/G903 LIGHTSPEED and other gaming mice): mV + flags, no percentage.
            power = await client.GetFeatureAsync(0x1001, cancellationToken);
            if (power != 0)
            {
                var report = await client.CallAsync(power, 0, [], cancellationToken);
                (millivolts, battery, charging) = DecodeVoltage(report);
            }
        }
        var version = await client.GetFeatureAsync(0x0003, cancellationToken);
        if (version != 0)
        {
            var count = (await client.CallAsync(version, 0, [], cancellationToken))[0];
            for (byte i = 0; i < Math.Min(16, (int)count); i++)
            {
                var entity = await client.CallAsync(version, 1, [i], cancellationToken);
                if ((entity[0] & 15) != 0) continue;
                raw = Convert.ToHexString(entity); firmware = $"{entity[4]:X}.{entity[5]:X}.{BinaryPrimitives.ReadUInt16BigEndian(entity.AsSpan(6, 2)):X}"; break;
            }
        }
        return new(battery, charging, firmware, raw, millivolts);
    }

    // Li-ion discharge curve (same points Solaar uses for 0x1001), interpolated linearly.
    private static readonly (int Mv, int Percent)[] Curve =
        [(4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60), (3811, 50), (3778, 40), (3751, 30), (3717, 20), (3671, 10), (3646, 5), (3579, 2), (3500, 0)];

    public static int EstimatePercent(int millivolts)
    {
        if (millivolts >= Curve[0].Mv) return 100;
        for (var i = 1; i < Curve.Length; i++)
        {
            if (millivolts < Curve[i].Mv) continue;
            var (hiMv, hiP) = Curve[i - 1]; var (loMv, loP) = Curve[i];
            return (int)Math.Round(loP + (double)(millivolts - loMv) * (hiP - loP) / (hiMv - loMv));
        }
        return 0;
    }

    /// <summary>Decodes a 0x1001 getBatteryVoltage reply into (mV, estimated %, charging code matching 0x1000/0x1004).</summary>
    public static (int Millivolts, int? Percent, byte Charging) DecodeVoltage(byte[] report)
    {
        var mv = BinaryPrimitives.ReadUInt16BigEndian(report.AsSpan(0, 2));
        var flags = report[2];
        byte charging = (flags & 0x80) == 0 ? (byte)0 : (byte)((flags & 0x07) switch { 0 => 1, 1 => 3, 2 => 2, _ => 4 });
        return (mv, mv == 0 ? null : EstimatePercent(mv), charging);
    }
}
