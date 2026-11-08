# LAN Cast

Drop in Unity package that casts a Quest headset’s view to any browser on the local network. WebRTC video served straight from the headset, no Meta account, no casting app, no internet.

This is a preview version.

## Install

In Unity 2022.3, open Window, Package Manager, the plus button, Add package from git URL, and paste:

```
https://github.com/AaronFJung/me.aaronjung.lancast.git?path=/Packages/me.aaronjung.lancast
```

See the package's [README](Packages/me.aaronjung.lancast/README.md) for the setup.

## This repository

This repository is also the Unity 2022.3 project used to build and test the package, which lives in `Packages/me.aaronjung.lancast`. The browser page's source is in its `Web~` folder: run `npm ci` and `npm run build` there to rebuild `Runtime/Resources/LanCastClient.html`.
