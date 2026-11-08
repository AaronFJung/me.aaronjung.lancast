using UnityEngine;

namespace AaronJung.LanCast
{
    // Resolution, FPS and bitrate in one asset, so every scene's streamer can share them. Create one with
    // Assets, Create, LAN Cast, Stream Quality, or with Save as quality asset on a streamer, and drop it in each streamer's Quality Asset.
    [CreateAssetMenu(fileName = "StreamQuality", menuName = "LAN Cast/Stream Quality")]
    public class LanCastQuality : ScriptableObject
    {
        public StreamQuality Quality = new();
    }
}
