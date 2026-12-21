using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Networking.Connectivity;
using Windows.Storage.Pickers;

namespace MusicSync;

sealed partial class MainWindow
{
    static bool IsMetered()
    {
        try
        {
            var cost = NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
            return cost?.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable || cost?.Roaming == true;
        }
        catch (Exception) { return false; }
    }

    static string? EncodingName(int index) => index switch { 1 => "aac", 2 => "mp3", _ => null };

    Uri? ConvertedStream(Song song)
    {
        bool limited = prefs.Metered != 0 && IsMetered();
        string? format = EncodingName(limited ? prefs.Metered : prefs.StreamFormat);
        return format == null ? null : server!.Stream(song,format,limited ? prefs.Bitrate : prefs.StreamBitrate);
    }

    Uri PlaybackStream(Song song) => song is DeviceSong device ? new Uri(device.AudioFile ?? throw new IOException("Reconnect the iPod.")) :
        ConvertedStream(song) ?? server!.Stream(song,null,0);
}
