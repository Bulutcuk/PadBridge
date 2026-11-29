# PadBridge

## Build from source (How to download and install)
Requires Windows 10/11 x64 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
```
git clone https://github.com/Bulutcuk/PadBridge.git
cd PadBridge
build.bat        # output: publish\PadBridge.exe
```

Windows app that turns your **mouse and keyboard into a virtual Xbox 360 controller** (via
[ViGEmBus](https://github.com/nefarius/ViGEmBus)) so games that only support gamepads can be played with
mouse + keyboard. It is game-agnostic and never reads or modifies any game or its files.

## Features
- Mouse → right stick (smoothed, adjustable sensitivity / deadzones)
- Fully rebindable keyboard + mouse buttons via a clickable controller picture
- **Hidden cursor** while the mouse is captured in the game window
- **Driving Mode (F8):** classic PC vehicle controls, aim/fire stay on the mouse

## Install
1. Install the [ViGEmBus driver](https://github.com/nefarius/ViGEmBus/releases) and reboot if asked.
2. Download `PadBridge-win-x64.zip` from the [Releases](../../releases) page, extract, run `PadBridge.exe`.

## Usage
1. Start PadBridge, then switch to your game. Input is captured only while another window is in front.
2. Tap the **toggle hotkey** (default **Left Alt**) to start/stop. Alt+Tab etc. do not trigger it.
3. If the game runs as administrator, run PadBridge as administrator too.

### Two binding pages
The tabs at the top (**ON FOOT** / **DRIVING**) hold two completely separate sets of bindings. Click a
controller button, then *Change* / *Add* to assign keys. Press the **driving hotkey** (default **F8**) in
game when you get into or out of a vehicle to switch pages live (the UI follows). Mouse buttons are bound
per page, so aim/fire stay on the mouse in the car.

### Hotkeys
Click **Hotkeys...** in the settings card to change them. Defaults: **Left Alt** = start/stop, **F8** =
driving mode, **F9** = exit.

### Default controls (based on GTA V PC)
| Xbox | On foot | Driving |
|---|---|---|
| Left stick / steer | W A S D | A / D steer |
| RT / LT | Left click (fire) / Right click (aim) | W accelerate / S brake-reverse |
| RB / LB | Q cover / Tab weapon wheel | Left click (drive-by fire) / Right click (drive-by aim) |
| A | Shift (sprint) | Space (handbrake) |
| X | Space (jump) | Shift |
| B | R (reload) | Ctrl |
| Y | **F** (enter vehicle) | **F** (exit vehicle) |
| L3 | Ctrl (stealth) | E (horn) |
| R3 | C / Middle click (look behind) | C / Middle click |
| Back / Start | V (camera) / Esc | V / Esc |
| D-Pad | Arrow keys | Arrow keys |

PadBridge can't detect that you entered a vehicle by itself, so use the driving hotkey. Every default is
rebindable; the in-game action each Xbox button performs depends on the game.

## Configuration (`%APPDATA%\PadBridge`)
- `bindings.json` – on-foot bindings
- `bindings_driving.json` – driving bindings (both editable from the UI)
- `settings.json` – `ToggleKey`, `DrivingKey`, `ExitKey`, `Sensitivity`, `CaptureMouse`, `InvertY`, `Deadzone`, `InnerDeadzone`, `FullScalePxPerSec`

## Troubleshooting
- **Cursor stays invisible after a crash:** restart PadBridge and press Left Alt twice, or sign out/in.
- **Camera ignores slow movement:** raise `InnerDeadzone` (0.15 → 0.25).
- **"Could not start virtual controller":** ViGEmBus is not installed.

## License
MIT — see [LICENSE](LICENSE). Fonts: Titan One & Lilita One (SIL OFL, see `Assets/Fonts/OFL.txt`).
<img width="1533" height="1037" alt="image" src="https://github.com/user-attachments/assets/6a3c01b9-c1dd-4881-b62b-48c9b5c5bb29" />
