# LAN Cast

Streams a Meta Quest's view to Chrome or Edge on the same local network. The headset serves the page itself: no Meta account, no casting app, no internet.

This is a preview version.

## Install

In Unity 2022.3 or later, open Window, Package Manager, the plus button, Add package from git URL, and paste:

```
https://github.com/AaronFJung/me.aaronjung.lancast.git?path=/Packages/me.aaronjung.lancast
```

LAN Cast needs TextMeshPro 3.0.6, the Input System 1.7.0 and the XR Interaction Toolkit 2.5.4 or newer, and uses whatever versions your project already has. Import TextMeshPro's Essential Resources once per project (Window, TextMeshPro, Import TMP Essential Resources).

## Setup

1. Right click in the Hierarchy, LAN Cast, LAN Cast. That's the one object a scene needs.
2. Build for Android. The build tells you if a player setting has to change.
3. On a computer on the same network, open `http://<headset ip>:8876/` in Chrome or Edge, and approve the code in the headset.

The page is at the address and port itself, so `http://<headset ip>:8876/` is all anyone types. `/lancast/` shows the same page.

## Settings

Edit, Project Settings, LAN Cast holds the settings for the whole app: Cast On App Start, Max Cameras, Built In UI, pairing and the port. They're saved in `Assets/Resources/LanCastSettings.asset`, and the defaults apply if there's none. Page Title changes the browser tab's name to your company's. Intro Image and Intro Name show your own logo and name, growing in on the browser page each time it opens. Leave both empty for no intro.

## Cameras

The streamer lists the cameras, each its own video in the browser, up to Max Cameras. They're laid out like a video call: two per row, and an odd last one centered. Each camera is either:
- **VR headset**: what the wearer sees. Only one camera can be this.
- **Camera**: any other camera in the scene. Use a dedicated one, LAN Cast takes it over.

Resolution, FPS, bitrate, anti aliasing and shadows are under Quality, the same for every camera. The Light, Balanced, Smooth and High buttons set them all at once:

| Preset | Size | FPS | Max bitrate |
|---|---|---|---|
| Light | 960 x 540 | 24 | 1,500 kbps |
| Balanced (the default) | 1280 x 720 | 24 | 3,500 kbps |
| Smooth | 1280 x 720 | 36 | 5,000 kbps |
| High | 1920 x 1080 | 24 | 7,000 kbps |

Pick an FPS that divides the headset's refresh rate (18, 24, 36 or 72 on a 72 Hz Quest). Anti aliasing and shadows start off, since each makes every stream frame cost more. The wearer's own view isn't affected by either. The stream follows the headset a little behind it, so viewers don't see every small shake. Headset Smoothing in the settings sets how much (0 follows exactly). To set them in one place for every scene, click Save as quality asset (or Assets, Create, LAN Cast, Stream Quality) and put that asset in each streamer's Quality Asset. Editing the asset changes all of them. Each scene's streamer is that scene's setup, and switching scenes keeps everyone connected: they see "Switching scenes" until the next scene's streamer takes over.

## Controls

The browser page has a drawer of controls, filled by **LAN Cast Menu** components (Add Component, LAN Cast, LAN Cast Menu). Every enabled menu adds its Controls to the drawer, one menu after another, wherever it is in the scene. Disable a menu's GameObject and its controls go away, enable it and they come back. The cameras aren't touched, so nothing fades or reconnects. From code, call the menu's `Refresh()` after changing its Controls list.

Each control has a Label and a Kind:
- **Button**: runs on the headset right away when pressed. It has an Icon and an Action: **Reload Scene** reloads the menu's scene, **Load Scene** loads the scene named in Scene (or its number in Build Settings), and **Custom** does nothing by itself. A scene has to be in Build Settings, or the button logs a warning and does nothing. On Pressed is a UnityEvent that runs for every action. That's how a button calls your own code: point it at a method on any component or asset in the scene. A UnityEvent can't call a static method, so wrap one in a small component.
- **Select**: a label with a value, for picking one of several Options (a facility, a mode). The first option is the default, so it starts there. On Selected runs with the option's number (0 is the first) whenever a viewer picks a different one. Style decides how it looks: **Cycle** slides in the next option with each tap, **List** opens a panel with every option, and **Auto** uses Cycle for up to 3 options and List for more. The app can pick too with `LanCast.SetSelected(control, index)`.
- **Toggle**: a label with a switch, starting at On. On Toggled runs with true or false when it flips. `LanCast.SetToggled(control, on)` flips one from the app.
- **Submenu**: opens another menu. Set Menu to the LAN Cast Menu it opens. Its page starts with a "Back to ..." control, named after the menu you came from (a menu's Title, or its GameObject's name if the Title is empty). Opening a submenu only changes that viewer's drawer, so people watching can browse on their own.

Every viewer sees a pick or a flip right away, whoever made it. The drawer shows a menu's controls on one line, in the order you set them, and scrolls sideways when they don't fit. Buttons, selects and toggles are dark. Submenus and Back are gray, since they only move between menus.

**Submenus.** A menu that another menu opens as a submenu only shows inside it, not at the top level. Put your top level controls in one menu and the pages behind them in others, and keep those others enabled: a submenu is hidden while the menu it opens is disabled. Menus that open each other can go around in circles (a Home submenu that goes back to the top is fine). Only enabled menus count when working out what's a submenu, so if you disable a menu, a submenu it opens that's still enabled moves up to the top level. Keep submenus as children of the menu that opens them and disabling the parent hides them all.

A scene you load needs its own LAN Cast streamer too, or the page waits on "Switching scenes". The drawer starts on the top level again after a scene change. Anyone watching can use the controls.

Move the mouse to the bottom edge of the page and the drawer slides up, or press C to keep it open. Escape goes back a menu. On a touch screen, tap the handle at the bottom.

## Browser page

The page shows only the videos. Soft fading text ("Connecting") covers them while it connects, and the pairing code shows while you approve it in the headset. Press D to show the video numbers (size, fps, bitrate, latency), F for fullscreen and C for the controls drawer.

## Casting panel

Hold the left Menu button for 4 seconds (F2 in the editor) to open it and turn casting on or off. To open it from your own menu, point a UnityEvent at `LanCastStreamer.RequestPanel`, or call `LanCast.RequestPanel()`. To use your own UI instead, turn off Built In UI in the settings and handle `LanCast.PairingRequested`.

## Performance

LAN Cast renders its cameras only while someone is watching, at the stream's FPS. At 24 fps on a 72 Hz headset that's every third frame, about 1 ms per camera on a Quest 2. The stream textures skip anti aliasing (MSAA), which would roughly double that. Fewer cameras, a lower resolution or a lower FPS make those frames cheaper.

## VR Setup sample

Optional, and only added to your project when you import it. Import the XR Interaction Toolkit 3.x Starter Assets sample, then LAN Cast's VR Setup sample, and open `LanCast VR Setup`. The LanCast object has a LAN Cast Menu, with child objects for the menus it opens, showing one of every kind of control: a submenu inside a submenu, a Cycle select, a List select, toggles and a Reload scene button. Only Reload scene does anything, the rest show what each kind looks like and what to point their events at. Add it to Build Settings if you want its Reload scene button to work. In an existing project, skip it and add a LAN Cast object to your own scene instead.

## To do later

Try com.unity.webrtc 3.0.0 final in place of 3.0.0-pre.8. It fixes video on Vulkan, but declares Unity 6 as its minimum, so it is untested on 2022.3. Check it on a headset before switching.
