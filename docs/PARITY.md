# Feature parity: vorssaint-utils → Notchly (Windows)

Generated from `src/Notchly.Core/Features/FeatureCatalog.cs`; regenerate whenever a feature's status changes.

**68 ported**, 1 planned, 5 built into Windows, 6 not applicable — 80 upstream features.

## Windows & Taskbar

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `switcher` | App switcher | ✅ Ported | M7 | Replaces Alt+Tab with live window previews; off until you turn it on. |
| `dockPreview` | Dock preview | 🪟 Built into Windows | - | Windows taskbar already previews windows on hover. |
| `dockClick` | Dock clicks | 🪟 Built into Windows | - | Clicking the active taskbar button already minimizes; Ctrl+click cycles windows. |
| `windowMaximizer` | Maximize windows | ➖ Not on Windows | - | Windows' maximize button already does this. |
| `windowLayout` | Window layout | ✅ Ported | M7 | Shortcuts, dragging with a modifier and edge snap on top of Windows Snap; off until you turn it on. |
| `autoQuit` | Quit on close | ➖ Not on Windows | - | Windows apps already exit with their last window. |
| `spacesOrder` | Fixed Space order | ➖ Not on Windows | - | Windows virtual desktops never reorder themselves. |

## Mouse & Keyboard

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `scrollInverter` | Scroll direction | ✅ Ported | M7 |  |
| `scrollHorizontal` | Scroll sideways | ✅ Ported | M7 |  |
| `scrollZoom` | Scroll zoom | ✅ Ported | M7 | Check upstream behaviour when porting; Ctrl+wheel already zooms in most apps. |
| `focusFollowsMouse` | Focus follows mouse | ✅ Ported | M6 | Turns on Windows' own 'activate window on hover' setting, and puts yours back when you turn it off. |
| `smoothScroll` | Smooth scrolling | ✅ Ported | M7 |  |
| `linearScroll` | Linear scrolling | ✅ Ported | M7 |  |
| `scrollSpeed` | Scroll speed | ✅ Ported | M7 |  |
| `mouseAcceleration` | Pointer acceleration | ✅ Ported | M6 | Turns off 'Enhance pointer precision', and puts yours back when you turn it off. |
| `mouseNavigation` | Side buttons | 🪟 Built into Windows | - | Windows apps handle side buttons natively. |
| `mouseButtonShortcuts` | Mouse button shortcuts | ✅ Ported | M7 |  |
| `middleClick` | Middle click | 🪟 Built into Windows | - | Built into Precision Touchpad settings (three-finger tap). |
| `mouseClickDebounce` | Extra click filter | ✅ Ported | M7 |  |
| `keyboardDebounce` | Key debounce | ✅ Ported | M7 |  |
| `textSnippets` | Text snippets | ✅ Ported | M7 |  |
| `superKey` | Super key | ✅ Ported | M7 |  |
| `quitWindowProtection` | Quit and close protection | ✅ Ported | M7 |  |

## Clipboard & Files

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `clipboardHistory` | Clipboard history | ✅ Ported | M8 |  |
| `pastePlain` | Paste as plain text | ✅ Ported | M8 |  |
| `finderCutPaste` | Explorer image paste | ✅ Ported | M8 | Cut and paste of files is built into Explorer; this adds pasting a copied image as a PNG file. |
| `finderRename` | Rename with F2 | 🪟 Built into Windows | - | Explorer already renames with F2. |
| `shelf` | Shelf | ✅ Ported | M3 | Files page on the island, and a floating card with a shortcut, shake, drop zone and edge peek (M8). |
| `urlCleaner` | Clean URL | ✅ Ported | M8 |  |
| `diskImageInstaller` | Disk image installer | ➖ Not on Windows | - | macOS disk images have no Windows equivalent. |

## Sound

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `mixer` | Volume mixer | ✅ Ported | M4 | Per-app volume, meters, pinning and per-app output through Windows' own session API; no boost above 100% yet. |
| `soundOutputSwitcher` | Output switcher | ✅ Ported | M4 |  |
| `audioPriority` | Device priority | ✅ Ported | M4 |  |
| `micMute` | Microphone mute | ✅ Ported | M4 |  |
| `musicBlock` | Music app blocker | ➖ Not on Windows | - | Windows has no 'play key launches Music' behaviour. |

## Energy & Display

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `keepAwake` | Keep awake | ✅ Ported | M6 |  |
| `brightness` | Displays | ✅ Ported | M6 |  |
| `extraBrightness` | Extra brightness | ➖ Not on Windows | - | Needs an XDR/HDR panel. |
| `bluetoothSleep` | Bluetooth on sleep | ✅ Ported | M6 |  |

## Tools

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `quickLauncher` | Quick panel | ✅ Ported | M9 | Ctrl+Win+V opens a grid of tools, or the island's Tools page. Tiles for features not built yet (Cleaner, Package manager, Media, Uninstaller) stay hidden. |
| `quickToggles` | Quick toggles | ✅ Ported | M6 |  |
| `quitApps` | Quit apps | ✅ Ported | M6 |  |
| `colorPicker` | Color picker | ✅ Ported | M9 | A frozen screen with a magnifier; HEX, RGB, HSL or SwiftUI. Upstream's system sampler fallback and loupe zoom options are not built. |
| `screenOCR` | Copy text from screen | ✅ Ported | M9 | Text is read by Windows' own engine and codes by ZXing.Net, all on this PC. No second recognition pass and no micro QR. |
| `cleaningMode` | Cleaning mode | ✅ Ported | M9 | Ctrl+Alt+Delete cannot be blocked from a program, so it still works while the keyboard is locked. |
| `mediaTools` | Media tools | ✅ Ported | M10 | Compress a video to a size or a quality, turn a clip into a GIF, convert and resize pictures in batches (JPEG, PNG, PDF, and HEIC where Windows has it) with watermarks and saved settings, and read the text out of a picture. Uses Windows' own encoders; HEVC and HEIC appear when this PC has the codec extensions. |
| `cleaner` | Cleaner | ✅ Ported | M11 | Finds caches, logs, forgotten leftovers of packaged apps, start-up entries that go nowhere, developer caches, the Recycle Bin, old device backups and old screenshots, shows them for review and cleans what stays ticked, now or on a schedule. Also holds the WhatsApp downloads manager. Places that need administrator rights are left alone. |
| `uninstaller` | Uninstaller | ✅ Ported | M11 | Lists installed programs and Store apps, runs the program's own uninstaller (or winget's), then shows what it left in AppData, ProgramData, the Start menu, the registry and scheduled tasks, ticking only exact matches. Can offer a leftover check after a program is removed elsewhere. |
| `homebrew` | Package manager | ✅ Ported | M11 | Homebrew becomes winget on Windows: installed packages and updates, search across winget and the Store, install, update and remove with a live card and log. |
| `appUpdates` | App updates | ✅ Ported | M11 | One list of programs with a newer version in winget or the Store, with skip-this-version and stop-checking rules, a daily or weekly background check and a notice for new findings. |
| `screenshot` | Screenshot | ✅ Ported | M10 | Area, window, full screen and scrolling capture with an editor, pin, history and backdrop. Off until you turn its shortcuts on (Ctrl+Alt+Win+4 area, 3 full screen). No upload links and no HEIC. |
| `cameraPreview` | Camera preview | ✅ Ported | M3 | The floating mirror opens from a shortcut or Settings; the island page is the same camera. |
| `radialMenu` | Radial menu | ✅ Ported | M9 | Hold the Forward mouse button (or Ctrl+Alt+Win+Space), move toward a slice and let go. Off until turned on. No Now Playing slice, no trackpad tap. |
| `scratchpad` | Scratchpad | ✅ Ported | M9 | The floating pad. The island's Scratchpad page comes with the launcher. |
| `commandBar` | Command bar | ✅ Ported | M9 | Alt+Space by default, off until turned on. Apps, windows, files, emoji, menu items, selected text, settings pages and your links; sums, units, dates and colors. No scripts, no droplet animation. |
| `screenRecorder` | Screen recording | ✅ Ported | M10 | Records an area, a window or a display with system sound and the microphone, then opens an editor for trimming, zoom, captions and export to MP4 or GIF. The shortcut is off until you turn it on. |
| `wallpaper` | Wallpaper | ✅ Ported | M9 | Windows' own pictures and your own images and folders, set through the wallpaper object. No Apple catalog. |
| `killProcess` | Kill process | ✅ Ported | M6 |  |
| `portManager` | Port manager | ✅ Ported | M6 |  |

## Dynamic Island

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `notch` | Dynamic Island | ✅ Ported | M2 |  |
| `notchCalendar` | Calendar | ✅ Ported | M3 | Google, Outlook, Canvas and iCloud calendars by their private iCal link; links are encrypted on this PC and events stay in memory. |
| `notchNotifications` | Notifications | ✅ Ported | M3 | Through Windows' notification listener; needs a one-time setup (Developer Mode) and your permission. |
| `notchGestures` | Island gestures | ✅ Ported | M2 |  |
| `notchTimer` | Timer | ✅ Ported | M2 |  |
| `notchAccessories` | Accessories | ✅ Ported | M3 | Battery levels where Windows reports them (DEVPKEY_Bluetooth_Battery). |
| `notchLyrics` | Lyrics | ✅ Ported | M3 | Synced lyrics from an imported .lrc file, or from lrclib.net once you allow online lookup. |
| `notchQueue` | Play queue | ✅ Ported | M3 | Spotify only: Windows media controls expose no queue, so the next songs come from Spotify's web API after a one-time sign-in with your own developer app (Premium). Windows additions on the same page: shuffle and loop for any player, a star (Spotify Liked Songs, or a local list), and a playlist picker when nothing is playing. |
| `notchLiveEqualizer` | Live equalizer | ✅ Ported | M3 | Follows the system output (WASAPI loopback) instead of tapping the player's process; on by default, as Windows asks no permission. |
| `notchDownloads` | Downloads | ✅ Ported | M3 | Watches your Downloads folder (or one you choose); shows size and speed because Windows browsers don't publish progress. |
| `notchAgents` | AI agents | ✅ Ported | M3 | Reads each agent's local logs; Claude limits via its own claude command; Cursor (beyond upstream) via its sign-in. |
| `notchWatch` | Watch | ✅ Ported | M3 | Windows.Graphics.Capture and Windows' own text recognition, on this PC only. |
| `notchMascot` | Companion | ✅ Ported | M3 | Drawn with WPF; Reduce Motion follows Windows' animation effects and Low Power follows Battery Saver. |

## System Monitor

| Upstream id | Feature | Status | Milestone | Windows notes |
|---|---|---|---|---|
| `monitorCPU` | Processor | ✅ Ported | M5 |  |
| `monitorGPU` | Graphics | ✅ Ported | M5 |  |
| `monitorMemory` | Memory | ✅ Ported | M5 |  |
| `monitorNetwork` | Network | ✅ Ported | M5 |  |
| `monitorDisk` | Disk | ✅ Ported | M5 |  |
| `monitorPower` | Power | ✅ Ported | M5 |  |
| `connectedDevices` | Connected devices | ✅ Ported | M5 |  |
| `fanControl` | Fan control | 🛠️ Planned | M12 |  |

