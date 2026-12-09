# DPF Monitor

.NET MAUI app for iOS and Android. It connects to an ELM327-compatible Bluetooth OBD-II adapter and:

- reads **diesel particulate filter (DPF) data**: differential pressure, inlet/outlet temperature, soot indicator, average km and minutes between regenerations
- gives a **DPF health estimate** (0–100 plus findings) from soot load, back-pressure per unit of exhaust flow, and how often regenerations happen
- **detects regeneration**: from the manufacturer status DID, else from OBD-II PID 8B, else from a DPF temperature heuristic
- **starts a forced (stationary) regeneration** on request, through a manufacturer profile, after safety checks and two confirmations

## Projects

| Project | What it is |
|---|---|
| `DpfMonitor.Core` | Platform-independent: ELM327 client/parser, PID decoders, health analyzer, regen detector, forced-regen service, simulator |
| `DpfMonitor` | MAUI app (net10.0-android, net10.0-ios): BLE + Android Classic SPP transports, UI |
| `DpfMonitor.Tests` | xUnit tests, including end-to-end runs against the simulator |

```bash
dotnet test DpfMonitor.Tests
dotnet build DpfMonitor/DpfMonitor.csproj -f net10.0-android -t:Run
dotnet build DpfMonitor/DpfMonitor.csproj -f net10.0-ios
```

## Adapters

| Adapter type | Android | iOS |
|---|---|---|
| Bluetooth LE ELM327 (Vgate iCar Pro BLE, Veepeak BLE, OBDLink CX, …) | ✅ | ✅ |
| Bluetooth Classic ELM327 (cheap "OBD II" dongles); pair it in system settings first | ✅ | ❌ iOS does not allow third-party SPP |

Use **DPF Simulator** in the Connect tab to try the whole app without a car.

## OBD-II protocols

All OBD-II protocols are supported:

| Protocol | Typical vehicles |
|---|---|
| ISO 15765-4 CAN, 11-bit or 29-bit, 500k or 250k | Most cars from about 2008 (EU/US) |
| ISO 14230-4 KWP2000, fast or 5-baud init (K-line) | Many 2001–2008 European/Asian cars, including early DPF diesels |
| ISO 9141-2 (K-line) | Older European/Asian cars |
| SAE J1850 PWM / VPW | Older Ford / GM |

- **Automatic** (the default) uses the adapter's own search first. If that fails, which happens with some clone adapters, especially on K-line, it tries each protocol in turn. You can also force a protocol in **Profile → Vehicle protocol**.
- Standard requests (the DPF PIDs) use the protocol's broadcast address: `7DF` on 11-bit CAN, `18DB33F1` on 29-bit CAN, `C133F1` on KWP2000, `686AF1`/`616AF1` on ISO 9141 and J1850.
- Manufacturer functions (soot load, forced regen) go to the engine ECU's own address, which a profile can set per protocol:
  - `ecuHeader`: 11-bit CAN, e.g. `7E0`
  - `ecuHeaderCan29`: 29-bit CAN, e.g. `18DA10F1`; defaults to this when `ecuHeader` is `7E0`
  - `ecuHeaderKline`: KWP2000, e.g. `8110F1`; defaults to this when `ecuHeader` is `7E0`
- **K-line (KWP2000) profiles:** reads can use `21xx` (ReadDataByLocalIdentifier) as well as UDS `22xxxx`. Routines can be `31xx`. Set `"exitSessionCommand": "1081"` to return to the default session.
- ISO 9141 and J1850 cars generally predate DPFs. On them, manufacturer functions are disabled and the app explains why.

## What standard OBD-II can and can't do

Standard SAE J1979 gives you PIDs **7A/7B** (DPF pressure), **7C** (DPF temperature) and **8B** (regen in progress, regen trigger %, average time and distance between regens). Not every diesel reports them; many older cars report none.

**Soot load in grams or percent, and forced regeneration, are manufacturer-specific.** They use UDS: service 22 DIDs to read values, and service 31 RoutineControl to start a regen, sometimes behind 27 SecurityAccess. The app does not ship identifiers for real vehicles. You supply them in **Profile → Custom profile (JSON)**:

```jsonc
{
  "name": "My engine",
  "ecuHeader": "7E0",
  "sootLoadPercent": { "request": "22XXXX", "byteCount": 2, "scale": 0.01 },
  "regenActive":     { "request": "22XXXX", "byteCount": 1, "bitMask": 1 },
  "forcedRegen": {
    "preCommands": ["1003"],          // extended diagnostic session
    "startCommand": "3101XXXX",       // RoutineControl start
    "stopCommand":  "3102XXXX",
    "testerPresentCommand": "3E00",
    "requiresSecurityAccess": false
  },
  "preconditions": { "minRpm": 500, "maxSpeedKmh": 0, "minCoolantC": 70, "minFuelPercent": 25 }
}
```

If a profile needs security access, implement `ISecurityKeyAlgorithm` (in Core) for your ECU and pass it to `ForcedRegenService`.

## Emissions (smog) tab

Uses standard SAE J1979 emission PIDs, so it works on every supported protocol. Dials the vehicle does not report stay greyed out with no needle.

| Reading | PID | Notes |
|---|---|---|
| Smog-check readiness | 01 | Check-engine lamp, stored-code count, and each readiness monitor (diesel: NMHC, NOx/SCR, boost, exhaust gas sensor, particulate filter, EGR). |
| OBD standard | 1C | e.g. EOBD, OBD-II (CARB). |
| NOx in / out | 83 | Upstream and downstream NOx sensors, in ppm. |
| SCR efficiency | derived | 1 − downstream/upstream. Only shown when upstream is at least 30 ppm. |
| AdBlue / DEF | 85 | Tank level and dosing rate. |
| Particulates | 86 | PM sensor, mg/m³. |
| EGR commanded / actual | 69 (or 2C/2D) | |
| Exhaust gas temp | 78 | Bank 1, first sensor fitted. |
| Catalyst temp | 3C | Bank 1, sensor 1. |
| Lambda | 24 | Wide-band O2. The sensor can only report up to λ 2, so lean diesel readings saturate there. |

How the smog verdict is decided:

- **Would fail** — the check-engine lamp is on.
- **Ready for inspection** — every supported monitor is complete.
- **Likely to pass** — one monitor is incomplete.
- **Not ready yet** — two or more monitors are incomplete. This usually happens after codes are cleared or the battery is disconnected.

These rules follow the US OBD-based smog check. Other countries' rules differ, so treat the verdict as a guide.

## Forced regeneration safety

Before the button is enabled, the app checks that the engine is running, the car is stationary, coolant is warm, fuel is at least 25 %, battery voltage is OK and no regen is already running. It then asks for confirmation with safety instructions. While the regen runs it keeps the diagnostic session alive with tester-present messages, and it returns the ECU to the default session when the regen ends, is stopped or fails.

Exhaust temperatures go above 600 °C. Run it outdoors, away from anything flammable, and stay with the vehicle. Use only identifiers verified for your exact ECU.

## Health estimate

The health estimate is a heuristic. Thresholds are in `HealthThresholds` and can be overridden per profile (`"thresholds": {...}`). The main signal is **flow restriction** = ΔP (kPa) ÷ MAF (g/s), the median over recent samples, ignored during regen:

| Signal | Warning | High | Critical |
|---|---|---|---|
| Soot indicator | 70 % | 90 % | 110 % |
| Flow restriction | 0.12 | 0.22 | 0.35 |
| Avg km between regens | < 150 | < 80 | — |

Very low ΔP at high flow is flagged too, as a possible cracked or removed filter or a sensor fault.

## CarPlay and Android Auto

Both show the same read-only status screen on the car display: regen status, DPF health, soot, Δ pressure, DPF temperatures, average km per regen and the top warning. When a regeneration starts or ends, an alert (CarPlay) or toast (Android Auto) appears. If no adapter is connected, a **Connect** button reconnects to the last adapter used on the phone.

**Forced regeneration is deliberately not available on the car screen.** It needs the phone's safety checklist and two confirmations.

Shared code: `Services/CarDisplay.cs`. Platform code: `Platforms/iOS/CarPlay/` and `Platforms/Android/AndroidAuto/`.

### CarPlay
- Uses the **Driving Task** category with a `CPInformationTemplate`. The scene is routed in `AppDelegate.GetConfiguration` and declared in the `UIApplicationSceneManifest` in `Info.plist`.
- **Simulator:** the entitlement is added automatically. Run the app, then in Simulator choose *I/O → External Displays → CarPlay*.
- **Real device:** CarPlay needs the `com.apple.developer.carplay-driving-task` entitlement. Apple grants it on request (developer.apple.com/carplay), only to **paid** Apple Developer Program members. Once granted, build with `-p:EnableCarPlay=true`. Device builds with a free Personal Team leave it off, so the phone app still installs.

### Android Auto
- Built with the Car App Library (`Xamarin.AndroidX.Car.App.App` 1.7.0.1; newer bindings conflict with the AndroidX versions MAUI pins). Shows a `ListTemplate` of up to 6 rows.
- Android Auto only lists apps from approved categories, and no category covers vehicle diagnostics. The manifest declares `IOT` as the closest fit. Google Play may not accept that, so for personal use, sideload the app:
  1. Android Auto settings → tap *Version* 10× to enable developer mode
  2. ⋮ → Developer settings → enable **Unknown sources**
- **Test without a car:** use the Desktop Head Unit. Install it from the SDK Manager → SDK Tools → *Android Auto Desktop Head Unit Emulator*. Then:
  ```bash
  adb forward tcp:5277 tcp:5277
  ~/Library/Android/sdk/extras/google/auto/desktop-head-unit
  ```
  On the phone, start the head unit server first (Android Auto developer settings → ⋮ → *Start head unit server*).

## Branding and startup sound

- **App icon:** a check-engine lamp (`Resources/AppIcon`).
- **Splash screen:** the lamp plus a "kosmilab" signature, generated by `tools/make_splash.py`. The lettering is original artwork: a cursive stroke drawn with a simulated broad-nib pen. No font file is used.
- **Animated intro:** after the native splash, `Views/IntroPage.cs` plays an ignition sequence in time with the sound. The same script generates the artwork layers (`Resources/Images/intro_*.svg`), so they line up exactly with the splash.
  - The lamp flickers with each starter chug.
  - When the engine catches, it flares and the screen shakes, with a haptic buzz.
  - The lamp then goes out, as a real check-engine light does once the engine runs, and a glint sweeps across the signature.
  - Tap to skip.
- **Startup sound:** `Resources/Raw/engine_start.wav`, a 5-second stereo file synthesised by `tools/make_engine_sound.py`, so no recordings are involved.
  - **Sequence:** starter solenoid click, V8 cranking, a couple of sputters, catch and rev flare, then a lumpy cross-plane idle. At key-off there are afterfire pops, the engine spins down and rocks to a stop, and the garage reverb rings out.
  - **How the exhaust is modelled:** each bank feeds its own resonant pipe and muffler, followed by a bass boost and a 90 Hz body resonance.
  - It plays once when the app opens.
  - It can be switched off under Profile > Startup sound.
  - On iPhone it follows the silent switch.

Re-run either script after editing it, then rebuild.

## Animations

- **Gauges:** the needle sweeps to full scale and back the first time each dial appears, like a car's instrument cluster self-test. The needle springs and overshoots slightly, and the digits roll as it moves.
- **LED bars:** they light fully and drop back on first show.
- **Buttons:** they squash and spring back on press, with a haptic tick (`Fx.PressBounce`, applied to every button by the global style).
- **Cards:** they slide in one after another the first time a tab opens (`Fx.StaggerIn`).
- **Readiness chips and adapter list items:** they spring in (`Fx.PopIn`).
- **Smog lamp:** it breathes, and pops when the verdict changes.
- **Regen banner:** it pops, with a buzz, when a regeneration starts.
- **Adapter scan:** a radar sweep shows while scanning.

