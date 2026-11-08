# Changelog

All notable changes to this package are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the package uses [Semantic Versioning](https://semver.org/).

## [1.0.0-pre.1]

First preview, tested on a Quest 2.

### Added
- Streams a Quest's view to Chrome or Edge on the same local network over WebRTC. The headset serves the page and does the handshake itself, no outside servers.
- `LanCastStreamer`, one per scene that casts. Up to Max Cameras, each either the VR headset view or a camera in the scene, laid out in the browser like a video call (two per row, an odd last one centered).
- App wide settings in Edit, Project Settings, LAN Cast (`LanCastSettings`): Cast On App Start, Max Cameras, Built In UI, pairing, port and a custom page.
- Optional intro on the browser page: an image with a name under it, set in the LAN Cast settings, growing in from the center each time the page opens.
- The page is served at `/` (and `/lancast/`), so the address is just the headset's IP and port. The other routes live under `/lancast/` (`/lancast/settings`, `/lancast/offer`). The browser tab's title is a setting (Page Title).
- A white browser page in Figtree with nothing on it but the videos: a white cover with fading "Connecting" text while connecting (it fades away when the video is ready), the pairing code while approving, D for the video numbers and F for fullscreen.
- Controls, in **LAN Cast Menu** components. Every enabled menu adds its controls to a drawer on the browser page (bottom edge or the C key, a handle on touch screens), all on one line that scrolls sideways when it doesn't fit. Enabling or disabling a menu's GameObject shows or hides its controls, without touching the cameras. Each control has a Kind:
  - **Button**: Reload Scene, Load Scene, or any UnityEvent, run on the headset when pressed. It can have an icon.
  - **Select**: a label with a value that holds one of several options. The first option is the default, and On Selected gets the option's number. **Cycle** slides in the next option with each tap, **List** opens a panel with every option, and **Auto** picks Cycle for up to 3 options.
  - **Toggle**: a label with a switch, set to On to start. On Toggled gets true or false.
  - **Submenu**: opens another menu, with a "Back to ..." pill named after the menu you came from. Browsing is per viewer, nothing is sent to the headset. Escape also goes back.
- Every viewer sees a pick or a flip right away, whoever made it. From code, `LanCast.SetSelected()` and `LanCast.SetToggled()`, and the menu's `Refresh()` after its Controls change.
- Changing scenes keeps viewers connected. The camera grid fades out, the layout swaps, and it fades back in once the new picture arrives, even for a scene with the same number of cameras. They see "Switching scenes" until the next scene's streamer takes over, and the drawer starts on the top menu again.
- Headset Smoothing in the settings: the stream follows the headset a little behind it, so viewers don't see every small shake.
- Quality per scene (1280x720 at 24 fps, 3500 kbps by default, with anti aliasing and shadows as settings and Light, Balanced, Smooth and High presets), applied without disconnecting anyone, or shared from one Stream Quality asset. From code, `LanCast.SetQuality()`.
- Pairing: a new browser is approved in the headset by comparing a 6 digit code the page picks. The last 10 approved browsers aren't asked again, even after the app restarts.
- Built in UI that adds itself when needed: an approval popup and a Casting panel (hold the left Menu button for 4 seconds, F2 in the editor).
- `LanCast` API with C# events for viewers, state, pairing and the panel, and `LanCastStreamer.RequestPanel` for UnityEvents.
- Android build check for the player settings LAN Cast needs (OpenGLES3, Internet Access), and a manifest fragment for INTERNET and WAKE_LOCK.
- VR Setup sample: a floor, the XR Interaction Toolkit rig, and a LanCast object streaming the headset, with a Reload scene button and menus that show every kind of control (a submenu inside a submenu, a Cycle select, a List select and toggles). Only Reload scene does anything, the others show what each kind looks like.

### Known limits
- Chrome and Edge only.
- Android has to use OpenGLES3. Vulkan gives no video with com.unity.webrtc 3.0.0-pre.8, so the build check stops the build.
- A viewer whose browser just disappears stays counted until the connection times out.
