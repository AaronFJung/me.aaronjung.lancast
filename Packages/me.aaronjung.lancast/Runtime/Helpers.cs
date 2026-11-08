using System;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Unity.WebRTC;
using UnityEngine;

namespace AaronJung.LanCast
{
    // Unity.WebRTC has to be used on Unity's main thread, so the HTTP thread hands its work over through here.
    public class MainThreadBridge
    {
        private readonly SynchronizationContext unityThread;

        // Must be created on Unity's main thread, that's the context it captures.
        public MainThreadBridge()
        {
            this.unityThread = SynchronizationContext.Current;
        }

        public Task<T> Run<T>(Func<Task<T>> work)
        {
            // RunContinuationsAsynchronously so the HTTP thread's continuation never runs inline on Unity's thread.
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            this.unityThread.Post(async _ =>
            {
                try
                {
                    tcs.TrySetResult(await work());
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
            }, null);

            return tcs.Task;
        }
    }

    internal static class NetworkAddress
    {
        // The address a laptop on the same network would type.
        public static string Best()
        {
            return FromRoute() ?? FromInterfaces() ?? "localhost";
        }

        // Asks the system which of its addresses it would send from. A UDP "connect" sends nothing, it only picks the route,
        // so this works on any network with a default route (a router, a phone hotspot), internet or not.
        private static string FromRoute()
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect("10.255.255.255", 9);
                var ip = (socket.LocalEndPoint as System.Net.IPEndPoint)?.Address.ToString();
                return Usable(ip) ? ip : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // The interface list, Wi-Fi first. Android often reports interfaces as Unknown instead of Up, so both count.
        private static string FromInterfaces()
        {
            string fallback = null;

            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus == OperationalStatus.Down || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (address.Address.AddressFamily != AddressFamily.InterNetwork)
                        {
                            continue;
                        }

                        var ip = address.Address.ToString();
                        if (!Usable(ip))
                        {
                            continue;
                        }

                        if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        {
                            return ip;
                        }

                        fallback ??= ip;
                    }
                }
            }
            catch (Exception)
            {
                // Some Android versions won't list interfaces.
            }

            return fallback;
        }

        // Not loopback, and not 169.254.x.x (DHCP failed, nobody can reach that).
        private static bool Usable(string ip)
        {
            return !string.IsNullOrEmpty(ip) && ip != "0.0.0.0" && !ip.StartsWith("127.") && !ip.StartsWith("169.254.");
        }
    }

    // Removes 100+ ms latency spikes from WiFi power save. Does nothing outside an Android player.
    // Android only applies it when the network has internet access, while the app is in the foreground and the screen is on.
    public sealed class AndroidWifiLock : IDisposable
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        // https://source.android.com/docs/core/connect/wifi-low-latency
        private const int WifiModeFullLowLatency = 4;

        // AndroidJavaObject/Class are Unity's handles for calling into Java on Android.
        private AndroidJavaObject wifiLock;

        public void Acquire()
        {
            // Already holding it, a second one would lose the first.
            if (this.wifiLock != null)
            {
                return;
            }

            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var wifi = activity.Call<AndroidJavaObject>("getSystemService", "wifi");

            this.wifiLock = wifi.Call<AndroidJavaObject>("createWifiLock", WifiModeFullLowLatency, "LanCast");

            // Not reference counted, so acquire/release twice can't leave it stuck on.
            this.wifiLock.Call("setReferenceCounted", false);
            this.wifiLock.Call("acquire");
        }

        public void Release()
        {
            this.wifiLock?.Call("release");
            this.wifiLock?.Dispose();
            this.wifiLock = null;
        }
#else
        public void Acquire() { }

        public void Release() { }
#endif

        public void Dispose()
        {
            this.Release();
        }
    }

    internal static class WebRtcAsyncExtensions
    {
        /// <summary>
        /// Waits on Unity's main thread until the operation finishes.
        /// Returns the operation itself so the caller can read results like .Desc.
        /// </summary>
        /// <exception cref="WebRtcOperationException">Throws if the operation reports an error.</exception>
        public static async Task<T> Asyncify<T>(this T op) where T : AsyncOperationBase
        {
            Debug.Assert(SynchronizationContext.Current != null, "Asyncify must be awaited on Unity's main thread");

            while (op.MoveNext())
            {
                await Task.Yield(); // resumes on Unity's context next frame
            }

            if (op.IsError)
            {
                throw new WebRtcOperationException(op.Error);
            }
            return op;
        }
    }

    // RTCErrorException's constructor is internal, so we can't throw it ourselves.
    public sealed class WebRtcOperationException : Exception
    {
        public RTCError RTCError { get; }

        public WebRtcOperationException(RTCError err) : base(string.IsNullOrEmpty(err.message) ? err.errorType.ToString() : err.message)
        {
            this.RTCError = err;
        }
    }
}
