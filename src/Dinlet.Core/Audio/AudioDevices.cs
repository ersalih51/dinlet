using NAudio.CoreAudioApi;

namespace Dinlet.Core.Audio;

/// <summary>Takılı ses çıkışları: hoparlör, kulaklık, ekran ve benzerleri.</summary>
public static class AudioDevices
{
    public sealed record Device(string Id, string Name);

    public static List<Device> List()
    {
        var result = new List<Device>();
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (MMDevice device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (device) result.Add(new Device(device.ID, device.FriendlyName));
        }
        catch (Exception) { /* Windows ses hizmeti kapalıysa liste boş kalır */ }
        return result;
    }

    /// <summary>Seçilen aygıt takılı değilse null döner; o zaman Windows'un varsayılan aygıtı kullanılır.</summary>
    internal static MMDevice? Find(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        try
        {
            using var devices = new MMDeviceEnumerator();
            MMDevice device = devices.GetDevice(id);
            if (device.State == DeviceState.Active) return device;
            device.Dispose();
        }
        catch (Exception) { /* aygıt artık yok */ }
        return null;
    }
}
