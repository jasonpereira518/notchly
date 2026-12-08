// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Core/Defaults.swift (enum DefaultsKey).
// Keys keep their upstream spelling verbatim; keys that only exist on Windows are marked.
// Keys are added here as features are ported.
namespace Notchly.Core.Settings;

public static class DefaultsKey
{
    // MARK: App
    public const string HasOnboarded = "hasOnboarded";
    public const string OnboardingStep = "onboardingStep";
    public const string PanelSectionOrder = "panelSectionOrder";
    public const string PanelCollapsedSections = "panelCollapsedSections";
    public const string LaunchAtLogin = "launchAtLogin";                 // Windows-only (HKCU Run value)
    public const string AppTheme = "appTheme";                           // Windows-only: system|light|dark
    public const string IslandSwitchesHandled = "islandSwitchesHandled";  // Windows-only: island switches whose earlier "on" has been checked against their extension
    public const string IslandSwitchesInstalled = "islandSwitchesInstalled";  // Windows-only: island switches turned on before they installed their extension were honoured
    public const string PortedFeaturesSeen = "portedFeaturesSeen";       // Windows-only: features known to be installable

    public static string FeatureAvailable(string featureId) => "featureAvailable." + featureId;

    // MARK: Feature enable switches (FeatureCatalog.enabledKeys)
    public const string SwitcherEnabled = "switcherEnabled";
    public const string DockPreviewEnabled = "dockPreviewEnabled";
    public const string DockClickMinimize = "dockClickMinimize";
    public const string DockClickHide = "dockClickHide";
    public const string DockClickCycleWindows = "dockClickCycleWindows";
    public const string WindowMaximizeEnabled = "windowMaximizeEnabled";
    public const string AutoQuitEnabled = "autoQuitEnabled";
    public const string SpacesOrderEnabled = "spacesOrderEnabled";
    public const string ScrollInverterEnabled = "scrollInverterEnabled";
    public const string ScrollInverterHorizontalEnabled = "scrollInverterHorizontalEnabled";
    public const string ScrollHorizontalEnabled = "scrollHorizontalEnabled";
    public const string PinchZoomEnabled = "pinchZoomEnabled";
    public const string FocusFollowsMouseEnabled = "focusFollowsMouseEnabled";
    public const string SmoothScrollEnabled = "smoothScrollEnabled";
    public const string LinearScrollEnabled = "linearScrollEnabled";
    public const string ScrollSpeedEnabled = "scrollSpeedEnabled";
    public const string MouseAccelerationDisabled = "mouseAccelerationDisabled";
    public const string MouseNavigationEnabled = "mouseNavigationEnabled";
    public const string MouseButtonShortcutsEnabled = "mouseButtonShortcutsEnabled";
    public const string MouseSpacesGestureEnabled = "mouseSpacesGestureEnabled";
    public const string MiddleClickEnabled = "middleClickEnabled";
    public const string KeyboardDebounceEnabled = "keyboardDebounceEnabled";
    public const string QuitProtectionQuitEnabled = "quitProtectionQuitEnabled";
    public const string QuitProtectionCloseEnabled = "quitProtectionCloseEnabled";
    public const string TextSnippetsEnabled = "textSnippetsEnabled";
    public const string SnippetLibraryEnabled = "snippetLibraryEnabled";
    public const string SuperKeyEnabled = "superKeyEnabled";
    public const string MouseClickDebounceEnabled = "mouseClickDebounceEnabled";
    public const string RadialMenuEnabled = "radialMenuEnabled";
    public const string ClipboardHistoryEnabled = "clipboardHistoryEnabled";
    public const string PastePlainEnabled = "pastePlainEnabled";
    public const string FinderCutPasteEnabled = "finderCutPasteEnabled";
    public const string FinderPasteImageAsFile = "finderPasteImageAsFile";
    public const string FinderRenameEnabled = "finderRenameEnabled";
    public const string ShelfEnabled = "shelfEnabled";
    public const string ShelfRemoveAfterDrop = "shelfRemoveAfterDrop";
    public const string ShelfCloseAfterDrop = "shelfCloseAfterDrop";
    public const string NotchShelf = "notchShelf";
    public const string NotchDragReveal = "notchDragReveal";
    public const string UrlCleanerEnabled = "urlCleanerEnabled";
    public const string SoundOutputSwitcherEnabled = "soundOutputSwitcherEnabled";
    public const string AudioPriorityOutputEnabled = "audioPriorityOutputEnabled";
    public const string AudioPriorityInputEnabled = "audioPriorityInputEnabled";
    public const string MusicBlockEnabled = "musicBlockEnabled";
    public const string BrightnessControlEnabled = "brightnessControlEnabled";
    public const string ExtraBrightnessEnabled = "extraBrightnessEnabled";
    public const string BluetoothSleepEnabled = "bluetoothSleepEnabled";
    public const string WindowLayoutShortcutsEnabled = "windowLayoutShortcutsEnabled";
    public const string WindowDirectionalEnabled = "windowDirectionalEnabled";
    public const string PointerDisplayEnabled = "pointerDisplayEnabled";
    public const string WindowEdgeSnapEnabled = "windowEdgeSnapEnabled";
    public const string WindowGestureEnabled = "windowGestureEnabled";

    // MARK: Dynamic Island: extensions' switches
    public const string NotchEnabled = "notchEnabled";
    public const string NotchGesturesEnabled = "notchGesturesEnabled";
    public const string NotchTimerEnabled = "notchTimerEnabled";
    public const string NotchAccessoriesEnabled = "notchAccessoriesEnabled";
    public const string NotchLyricsEnabled = "notchLyricsEnabled";
    public const string NotchLyricsOnline = "notchLyricsOnline";
    public const string NotchQueueEnabled = "notchQueueEnabled";
    /// <summary>Windows-only: songs starred inside Notchly (JSON), for players with no library of their own.</summary>
    public const string NotchMusicLocalStars = "notchMusicLocalStars";
    /// <summary>Windows-only: the Client ID of the user's own Spotify developer app (not a secret).</summary>
    public const string NotchSpotifyClientId = "notchSpotifyClientId";
    /// <summary>Windows-only: the Spotify playlist (or Liked Songs) started last from the idle Music page.</summary>
    public const string NotchMusicLastPlaylist = "notchMusicLastPlaylist";
    public const string NotchLiveEqualizer = "notchLiveEqualizer";
    public const string NotchDownloadsEnabled = "notchDownloadsEnabled";
    /// <summary>Windows-only: the top strip shows the app in front and its menus, as a Mac menu bar.</summary>
    public const string NotchStripMenus = "notchStripMenus";
    /// <summary>Windows-only: the top strip shows the clock and date at its right end.</summary>
    public const string NotchStripClock = "notchStripClock";
    /// <summary>Windows-only: the top strip takes the colour along the top of the app in front.</summary>
    public const string NotchStripMatchesApp = "notchStripMatchesApp";
    /// <summary>The folder Downloads watches; empty for Windows' Downloads folder (upstream keeps a bookmark).</summary>
    public const string NotchDownloadsFolderPath = "notchDownloadsFolderPath";
    public const string NotchNotificationsEnabled = "notchNotificationsEnabled";
    /// <summary>Removes the original from Windows once the island shows it (upstream hides the macOS banner).</summary>
    public const string NotchDismissNativeNotifications = "notchDismissNativeNotifications";
    public const string NotchCameraEnabled = "notchCameraEnabled";
    /// <summary>The camera the island's mirror opens, by Windows device id; machine state (upstream lets macOS remember it).</summary>
    public const string NotchCameraDevice = "notchCameraDevice";
    public const string NotchCalendarEnabled = "notchCalendarEnabled";
    public const string NotchCalendarCountdown = "notchCalendarCountdown";
    /// <summary>Minutes before a start the countdown appears, chosen events included.</summary>
    public const string NotchCalendarCountdownLead = "notchCalendarCountdownLead";
    /// <summary>The event under way counts down to its end.</summary>
    public const string NotchCalendarTimeLeft = "notchCalendarTimeLeft";
    public const string NotchCalendarWeekNumbers = "notchCalendarWeekNumbers";
    /// <summary>Calendars (feed ids) left out of the island; stored as exclusions so new ones start shown.</summary>
    public const string NotchCalendarExcluded = "notchCalendarExcluded";
    /// <summary>Countdown keys of events chosen from their menu, each with its end (JSON; upstream keeps a dictionary).</summary>
    public const string NotchCalendarChosenCountdowns = "notchCalendarChosenCountdowns";
    public const string NotchAgentsEnabled = "notchAgentsEnabled";
    // AI agents: the agents read, the page's cards and period, the closed island's reading and the alerts
    // (upstream Defaults.swift's notchAgents* keys; Cursor is a Windows addition).
    public const string NotchAgentsClaude = "notchAgentsClaude";
    public const string NotchAgentsCodex = "notchAgentsCodex";
    public const string NotchAgentsOpenCode = "notchAgentsOpenCode";
    public const string NotchAgentsCopilot = "notchAgentsCopilot";
    public const string NotchAgentsCursor = "notchAgentsCursor";
    /// <summary>The cards in the person's order, comma-separated raw values.</summary>
    public const string NotchAgentsCardOrder = "notchAgentsCardOrder";
    /// <summary>The cards left out, comma-separated raw values.</summary>
    public const string NotchAgentsHiddenCards = "notchAgentsHiddenCards";
    /// <summary>"today", "week" (7 days) or "month" (30 days).</summary>
    public const string NotchAgentsPeriod = "notchAgentsPeriod";
    /// <summary>"remaining" or "used".</summary>
    public const string NotchAgentsLimitDisplay = "notchAgentsLimitDisplay";
    /// <summary>"mostUsed", "session" or "weekly".</summary>
    public const string NotchAgentsLimitFocus = "notchAgentsLimitFocus";
    public const string NotchAgentsLiveActivity = "notchAgentsLiveActivity";
    /// <summary>"elapsed", "tokens", "cost" or "limit".</summary>
    public const string NotchAgentsReadout = "notchAgentsReadout";
    public const string NotchAgentsFinishAlert = "notchAgentsFinishAlert";
    /// <summary>Seconds a turn lasts before its end earns a notice.</summary>
    public const string NotchAgentsFinishMinimum = "notchAgentsFinishMinimum";
    public const string NotchAgentsLimitAlert = "notchAgentsLimitAlert";
    /// <summary>Percent used that earns a warning.</summary>
    public const string NotchAgentsLimitThreshold = "notchAgentsLimitThreshold";
    /// <summary>US dollars of API value a day; 0 is off.</summary>
    public const string NotchAgentsDailyBudget = "notchAgentsDailyBudget";
    public const string NotchAgentsPriceUpdates = "notchAgentsPriceUpdates";
    public const string NotchWatchEnabled = "notchWatchEnabled";
    public const string NotchWatchSound = "notchWatchSound";
    /// <summary>The last rule chosen: changes, settles, contains or reaches.</summary>
    public const string NotchWatchCondition = "notchWatchCondition";
    public const string NotchMascotEnabled = "notchMascotEnabled";
    /// <summary>Passes through the island now and then.</summary>
    public const string NotchMascotVisits = "notchMascotVisits";
    /// <summary>Comes out to react to what the island sees.</summary>
    public const string NotchMascotReactions = "notchMascotReactions";
    /// <summary>"minimal" or "robot".</summary>
    public const string NotchMascotStyle = "notchMascotStyle";
    /// <summary>"ball", "egg", "squircle" or "pill".</summary>
    public const string NotchMascotShape = "notchMascotShape";
    /// <summary>"pearl", "lemon", "peach", "rose", "lilac", "sky" or "mint".</summary>
    public const string NotchMascotPalette = "notchMascotPalette";
    /// <summary>"left" or "right" of the camera.</summary>
    public const string NotchMascotSide = "notchMascotSide";
    /// <summary>"rare", "normal" or "frequent".</summary>
    public const string NotchMascotVisitFrequency = "notchMascotVisitFrequency";
    /// <summary>Hops into the island after a quiet while.</summary>
    public const string NotchMascotHidesWhenIdle = "notchMascotHidesWhenIdle";

    // MARK: Dynamic Island: shape and placement
    public const string NotchDisplay = "notchDisplay";
    public const string NotchSilhouette = "notchSilhouette";
    public const string NotchSize = "notchSize";
    public const string NotchCustomWidth = "notchCustomWidth";
    public const string NotchCustomHeight = "notchCustomHeight";
    public const string NotchCapsuleFitWidth = "notchCapsuleFitWidth";
    public const string NotchCapsuleFitHeight = "notchCapsuleFitHeight";
    public const string NotchCapsuleFitDrop = "notchCapsuleFitDrop";
    public const string NotchHeight = "notchHeight";                     // Windows-only: stands in for the menu bar height
    public const string NotchOffsetX = "notchOffsetX";                   // Windows-only: centre on an off-centre webcam
    public const string NotchReserveStrip = "notchReserveStrip";         // Windows-only: AppBar strip along the top edge
    public const string NotchShowInCaptures = "notchShowInCaptures";

    // MARK: Dynamic Island: behaviour
    public const string NotchOpenOnHover = "notchOpenOnHover";
    public const string NotchHoverExpands = "notchHoverExpands";
    public const string NotchHoverDelay = "notchHoverDelay";
    public const string NotchCloseDelay = "notchCloseDelay";
    public const string NotchHideInFullscreen = "notchHideInFullscreen";
    public const string NotchHideUntilHover = "notchHideUntilHover";
    public const string NotchHiddenModules = "notchHiddenModules";
    public const string NotchModuleOrder = "notchModuleOrder";
    public const string NotchHomeModule = "notchHomeModule";
    public const string NotchIdleContent = "notchIdleContent";

    // MARK: Dynamic Island: music and notices
    public const string NotchShowPlayingMusic = "notchShowPlayingMusic";
    public const string NotchIncludeOtherPlayers = "notchIncludeOtherPlayers";
    public const string NotchPreferredPlayer = "notchPreferredPlayer";
    public const string NotchMusicShowVolume = "notchMusicShowVolume";
    public const string NotchTrackChange = "notchTrackChange";
    public const string NotchVolume = "notchVolume";
    public const string NotchBrightness = "notchBrightness";
    public const string NotchMicrophone = "notchMicrophone";
    public const string NotchBattery = "notchBattery";
    public const string NotchLowBatteryTint = "notchLowBatteryTint";
    public const string NotchLowBatteryThreshold = "notchLowBatteryThreshold";
    public const string NotchLowBatteryEarly = "notchLowBatteryEarly";
    public const string NotchLowBatteryEarlyThreshold = "notchLowBatteryEarlyThreshold";
    public const string NotchSwallowVolumeKeys = "notchSwallowVolumeKeys"; // Windows-only: own the volume keys (no Windows flyout)
    public const string NotchKeepAwakeActivity = "notchKeepAwakeActivity";

    // MARK: Dynamic Island: timer
    public const string NotchTimerMode = "notchTimerMode";
    public const string NotchTimerMinutes = "notchTimerMinutes";
    public const string NotchTimerSoundEnabled = "notchTimerSoundEnabled";
    public const string NotchHideTimerCountdown = "notchHideTimerCountdown";
    public const string NotchPomodoroFocusMinutes = "notchPomodoroFocusMinutes";
    public const string NotchPomodoroShortBreakMinutes = "notchPomodoroShortBreakMinutes";
    public const string NotchPomodoroLongBreakMinutes = "notchPomodoroLongBreakMinutes";
    public const string NotchPomodoroLongBreakInterval = "notchPomodoroLongBreakInterval";
    public const string NotchPomodoroTotalSessions = "notchPomodoroTotalSessions";

    // Sound (M4)
    public const string AppVolumes = "appVolumes";
    public const string AppOutputDevices = "appOutputDevices";
    public const string MixerAppArrangement = "mixerAppArrangement";
    public const string MixerHiddenApps = "mixerHiddenApps";
    public const string MixerShowSystemSounds = "mixerShowFinder";
    public const string MixerHideInactiveApps = "mixerHideInactiveApps";
    public const string MixerCallAppVolumeEnabled = "mixerCallAppVolumeEnabled";
    public const string MonitorShowMixer = "monitorShowMixer";
    public const string MixerLowerVolumeOnHeadphonesDisconnect = "mixerLowerVolumeOnHeadphonesDisconnect";
    public const string MixerHeadphonesDisconnectVolumePercent = "mixerHeadphonesDisconnectVolumePercent";
    public const string SoundOutputSwitcherShortcut = "soundOutputSwitcherShortcut";
    public const string SoundOutputSwitcherDeviceUIDs = "soundOutputSwitcherDeviceUIDs";
    public const string AudioPriorityOutputUIDs = "audioPriorityOutputUIDs";
    public const string AudioPriorityInputUIDs = "audioPriorityInputUIDs";
    public const string AudioPriorityDeviceNames = "audioPriorityDeviceNames";
    public const string MicMuteShortcutEnabled = "micMuteShortcutEnabled";
    public const string MicMuteShortcut = "micMuteShortcut";
    public const string MicMuteMenuBarIndicator = "micMuteMenuBarIndicator";
    public const string MicMuteActive = "micMuteActive";
    public const string MicMuteSavedVolumes = "micMuteSavedVolumes";
    public const string MicMuteMutedDevices = "micMuteMutedDevices";
    public const string MicMuteSavedVolume = "micMuteSavedVolume";

    // Monitor (M5)
    public const string MonitorInterval = "monitorIntervalSeconds";
    public const string NetworkSpeedUnit = "networkSpeedUnit";
    public const string MonitorMemoryMetric = "monitorMemoryMetric";
    public const string MonitorShowSystem = "monitorShowSystem";
    public const string MonitorShowNetwork = "monitorShowNetwork";
    public const string MonitorShowDisk = "monitorShowDisk";
    public const string MonitorShowPower = "monitorShowPower";
    public const string MonitorGraphCPU = "monitorGraphCPU";
    public const string MonitorGraphGPU = "monitorGraphGPU";
    public const string MonitorGraphMemory = "monitorGraphMemory";
    public const string MonitorGraphNetwork = "monitorGraphNetwork";
    public const string MonitorGraphDisk = "monitorGraphDisk";
    public const string MonitorGraphBattery = "monitorGraphBattery";
    public const string MonitorGraphScale = "monitorGraphScale";
    public const string MonitorSysCPU = "monitorSysCPU";
    public const string MonitorSysCPUCores = "monitorSysCPUCores";
    public const string MonitorSysGPU = "monitorSysGPU";
    public const string MonitorSysMemory = "monitorSysMemory";
    public const string MonitorSysUptime = "monitorSysUptime";
    public const string MonitorSysConnectedDevices = "monitorSysConnectedDevices";
    public const string MonitorNetSpeed = "monitorNetSpeed";
    public const string MonitorNetTotals = "monitorNetTotals";
    public const string MonitorNetAddresses = "monitorNetAddresses";
    public const string MonitorNetTest = "monitorNetTest";
    public const string MonitorDiskUsage = "monitorDiskUsage";
    public const string MonitorDiskActivity = "monitorDiskActivity";
    public const string MonitorDiskSMART = "monitorDiskSMART";
    public const string MonitorPwrBattery = "monitorPwrBattery";
    public const string MonitorPwrTimeRemaining = "monitorPwrTimeRemaining";
    public const string MonitorPwrHealth = "monitorPwrHealth";
    public const string MonitorPwrPeripherals = "monitorPwrPeripherals";
    public const string MonitorAlertCPU = "monitorAlertCPU";
    public const string MonitorAlertMemory = "monitorAlertMemory";
    public const string MonitorAlertDisk = "monitorAlertDisk";
    public const string MonitorAlertBattery = "monitorAlertBattery";
    public const string MonitorAlertCPUThreshold = "monitorAlertCPUThreshold";
    public const string MonitorAlertDiskFreePercent = "monitorAlertDiskFreePercent";
    public const string MonitorAlertBatteryPercent = "monitorAlertBatteryPercent";
    public const string MonitorAlertCooldownMinutes = "monitorAlertCooldownMinutes";
    public const string MenuBarCPU = "menuBarCPU";
    public const string MenuBarGPU = "menuBarGPU";
    public const string MenuBarMemory = "menuBarMemory";
    public const string MenuBarNetwork = "menuBarNetwork";
    public const string MenuBarDiskUsage = "menuBarDiskUsage";
    public const string MenuBarDiskActivity = "menuBarDiskActivity";
    public const string MenuBarBattery = "menuBarBattery";
    public const string MenuBarBatteryTime = "menuBarBatteryTime";
    public const string MenuBarPeripheralBattery = "menuBarPeripheralBattery";
    public const string MenuBarConnectedDevices = "menuBarConnectedDevices";
    public const string MenuBarMetricAppearance = "menuBarMetricAppearance";
    public const string MenuBarMemoryStyle = "menuBarMemoryStyle";
    public const string MenuBarDiskStyle = "menuBarDiskStyle";
    public const string MenuBarNetworkUploadFirst = "menuBarNetworkUploadFirst";
    public const string MenuBarUsageBarMediumThreshold = "menuBarUsageBarMediumThreshold";
    public const string MenuBarUsageBarHighThreshold = "menuBarUsageBarHighThreshold";
    public const string MenuBarMetricOrder = "menuBarMetricOrder";

    // Energy (M6)
    public const string DefaultDurationMinutes = "defaultDurationMinutes";
    public const string BatteryLimitPercent = "batteryLimitPercent";
    public const string KeepAwakeAutoStart = "keepAwakeAutoStart";
    public const string KeepAwakeAllowDisplaySleep = "keepAwakeAllowDisplaySleep";
    public const string KeepAwakeExternalDisplay = "keepAwakeExternalDisplay";
    public const string KeepAwakeConnectedToPower = "keepAwakeConnectedToPower";
    public const string KeepAwakeRunningApps = "keepAwakeRunningApps";
    /// <summary>Executable names on Windows (upstream stores bundle ids under the same key).</summary>
    public const string KeepAwakeRunningAppBundleIDs = "keepAwakeRunningAppBundleIDs";
    public const string KeepAwakeAutomationRequireAll = "keepAwakeAutomationRequireAll";
    public const string KeepAwakePauseWhenLocked = "keepAwakePauseWhenLocked";
    public const string KeepAwakeSwitchUsesUntil = "keepAwakeSwitchUsesUntil";
    public const string KeepAwakeUntilTime = "keepAwakeUntilTime";
    public const string KeepAwakeMouseJiggleEnabled = "keepAwakeMouseJiggleEnabled";
    public const string KeepAwakeMouseJiggleIntervalMinutes = "keepAwakeMouseJiggleIntervalMinutes";
    public const string HotkeyEnabled = "hotkeyEnabled";
    public const string KeepAwakeShortcut = "keepAwakeShortcut";
    public const string ClamshellPreferred = "clamshellPreferred";
    public const string DimScreenOnLidClose = "dimScreenOnLidClose";
    public const string PanelShowKeepAwake = "panelShowKeepAwake";
    /// <summary>A manual session saved at quit ("end;minutes"); machine state.</summary>
    public const string KeepAwakeSessionEnd = "keepAwakeSessionEnd";
    /// <summary>The lid actions found before closed-lid mode changed them ("ac;dc"); machine state, a crash guard.</summary>
    public const string LidActionBackup = "lidActionBackup";
    /// <summary>The panel level saved while the lid is closed and dimmed; machine state, a crash guard.</summary>
    public const string LidDimSavedBrightness = "lidDimSavedBrightness";

    public const string BrightnessKeyStep = "brightnessKeyStep";
    public const string DisplayBrightnessShortcutsEnabled = "displayBrightnessShortcutsEnabled";
    public const string DisplayBrightnessDecreaseShortcut = "displayBrightnessDecreaseShortcut";
    public const string DisplayBrightnessIncreaseShortcut = "displayBrightnessIncreaseShortcut";
    public const string PanelShowBrightness = "panelShowBrightness";
    /// <summary>Displays forced onto software dimming, by display path (comma-joined); machine state.</summary>
    public const string BrightnessForcedSoftwarePaths = "brightnessForcedSoftwarePaths";
    /// <summary>Displays whose bottom quarter dims the picture below the panel's minimum (comma-joined); machine state.</summary>
    public const string BrightnessExtendedDimmingPaths = "brightnessExtendedDimmingPaths";

    public const string BluetoothSleepRestoreOnWake = "bluetoothSleepRestoreOnWake";
    /// <summary>A restore owed to the radio after sleep; machine state, never backed up.</summary>
    public const string BluetoothSleepRestorePending = "bluetoothSleepRestorePending";

    // Tools and mouse toggles (M6)
    public const string PanelShowToggles = "panelShowToggles";
    public const string PanelToggleOrder = "panelToggleOrder";
    public const string PanelToggleDarkMode = "panelToggleDarkMode";
    /// <summary>Upstream's legacy storage name for the microphone row.</summary>
    public const string PanelUtilityMicMute = "panelUtilityMicMute";
    public const string PanelToggleEmptyTrash = "panelToggleEmptyTrash";
    public const string PanelToggleQuitAllApps = "panelToggleQuitAllApps";
    public const string PanelToggleEjectDisks = "panelToggleEjectDisks";
    public const string PanelToggleHiddenFiles = "panelToggleHiddenFiles";
    public const string PanelToggleDesktopIcons = "panelToggleDesktopIcons";
    public const string PanelToggleLockScreen = "panelToggleLockScreen";
    public const string PanelToggleDisplayOff = "panelToggleDisplayOff";
    public const string PanelToggleScreenSaver = "panelToggleScreenSaver";
    // Rows added on Windows.
    public const string PanelToggleRefreshRate = "panelToggleRefreshRate";
    public const string PanelToggleWifi = "panelToggleWifi";
    public const string PanelToggleBluetooth = "panelToggleBluetooth";
    public const string DiskEjectExcludedVolumes = "diskEjectExcludedVolumes";

    public const string QuitAppsShortcutEnabled = "quitAppsShortcutEnabled";
    public const string QuitAppsShortcut = "quitAppsShortcut";
    public const string QuitAppsExceptFrontShortcutEnabled = "quitAppsExceptFrontShortcutEnabled";
    public const string QuitAppsExceptFrontShortcut = "quitAppsExceptFrontShortcut";
    /// <summary>Executable names on Windows (upstream stores bundle ids under the same key).</summary>
    public const string QuitAppsKeptApps = "quitAppsKeptApps";

    public const string KillProcessCommandBarEnabled = "killProcessCommandBarEnabled";
    public const string KillProcessGroupRelated = "killProcessGroupRelated";
    public const string KillProcessSortBy = "killProcessSortBy";
    public const string KillProcessSortAscending = "killProcessSortAscending";
    public const string PanelUtilityPortManager = "panelUtilityPortManager";

    public const string FocusFollowsMouseDelayMilliseconds = "focusFollowsMouseDelayMilliseconds";
    public const string FocusFollowsMouseRaise = "focusFollowsMouseRaise";
    public const string PanelControlFocusFollowsMouse = "panelControlFocusFollowsMouse";
    public const string PanelControlMouseAcceleration = "panelControlMouseAcceleration";
    /// <summary>What Windows had before hover activation was turned on ("tracking;raise;ms"); machine state, a crash guard.</summary>
    public const string FocusFollowsMouseOriginal = "focusFollowsMouseOriginal";
    /// <summary>The mouse parameters before acceleration was turned off ("t1;t2;accel"); machine state, a crash guard.</summary>
    public const string MouseAccelerationOriginal = "mouseAccelerationOriginal";

    // Elevated helper (M12a): readings only an administrator service can take
    public const string TemperatureUnit = "temperatureUnit";
    public const string MenuBarCPUTemperature = "menuBarCPUTemperature";
    public const string MenuBarGPUTemperature = "menuBarGPUTemperature";
    /// <summary>Kept for backup compatibility; Windows reports no battery temperature, so nothing reads it.</summary>
    public const string MenuBarBatteryTemperature = "menuBarBatteryTemperature";
    public const string MenuBarPower = "menuBarPower";
    public const string MenuBarFanSpeed = "menuBarFanSpeed";
    public const string MenuBarCombineTemperatures = "menuBarCombineTemperatures";
    public const string MonitorSysTemps = "monitorSysTemps";
    public const string MonitorNetApps = "monitorNetApps";
    public const string MonitorPwrTemperature = "monitorPwrTemperature";
    public const string MonitorPwrSystem = "monitorPwrSystem";
    public const string MonitorPwrAdapter = "monitorPwrAdapter";
    public const string MonitorGraphPower = "monitorGraphPower";
    public const string MonitorAlertCPUTemperature = "monitorAlertCPUTemperature";
    public const string MonitorAlertCPUTemperatureThreshold = "monitorAlertCPUTemperatureThreshold";
    /// <summary>Kept for backup compatibility; see <see cref="MenuBarBatteryTemperature"/>.</summary>
    public const string MonitorAlertBatteryTemperature = "monitorAlertBatteryTemperature";
    public const string MonitorAlertBatteryTemperatureThreshold = "monitorAlertBatteryTemperatureThreshold";
    /// <summary>The protocol version of the helper this PC last talked to; machine state.</summary>
    public const string FanControlHelperVersion = "fanControlHelperVersion";

    // Fan control (M12b)
    public const string PanelShowFanControl = "panelShowFanControl";
    public const string FanControlMode = "fanControlMode";
    public const string FanControlCoolingLevel = "fanControlCoolingLevel";
    public const string FanControlCurves = "fanControlCurves";
    public const string FanControlResume = "fanControlResume";
    /// <summary>The manual speed or curve to bring back after a restart or wake; machine state.</summary>
    public const string FanControlResumeConfiguration = "fanControlResumeConfiguration";
    /// <summary>Set while the app may have left the fans in its own control; machine state, a crash guard.</summary>
    public const string FanControlRecoveryNeeded = "fanControlRecoveryNeeded";
    /// <summary>Upstream's old name for <see cref="PanelShowFanControl"/>; kept so a backup that has it round-trips.</summary>
    public const string MonitorShowFanControlBeta = "monitorShowFanControlBeta";

    // Startup (M6)
    /// <summary>Windows-only: the logon task that starts Notchly with administrator rights; machine state.</summary>
    public const string RunElevatedAtLogin = "runElevatedAtLogin";

    // Input (M7)
    /// <summary>Windows-only: the input features step aside while a full-screen app or game covers a display.</summary>
    public const string InputPauseInGames = "inputPauseInGames";

    // Windows and input (M7)
    public const string SwitcherTakeOverSystemShortcuts = "switcherTakeOverSystemShortcuts";
    public const string SwitcherShortcut = "switcherShortcut";
    public const string SwitcherWindowShortcut = "switcherWindowShortcut";
    public const string SwitcherAllWindowsShortcut = "switcherAllWindowsShortcut";
    public const string SwitcherAllWindowsShortcutEnabled = "switcherAllWindowsShortcutEnabled";
    public const string SwitcherIconRowMode = "switcherIconRowMode";
    public const string SwitcherSimpleMode = "switcherSimpleMode";
    public const string SwitcherMergeTabs = "switcherMergeTabs";
    public const string SwitcherWindowlessApps = "switcherWindowlessApps";
    public const string SwitcherMinimizedPlacement = "switcherMinimizedPlacement";
    public const string SwitcherTreatHiddenAppsLikeMinimized = "switcherTreatHiddenAppsLikeMinimized";
    public const string SwitcherShowFullscreenWindows = "switcherShowFullscreenWindows";
    public const string SwitcherAppRules = "switcherAppRules";
    public const string SwitcherCurrentDisplayOnly = "switcherCurrentDisplayOnly";
    public const string SwitcherCurrentSpaceOnly = "switcherCurrentSpaceOnly";
    public const string SwitcherSearchPinEnabled = "switcherSearchPinEnabled";
    public const string SwitcherShowShortcutHints = "switcherShowShortcutHints";
    public const string SwitcherAppearanceDelay = "switcherAppearanceDelay";
    public const string SwitcherInstantSelection = "switcherInstantSelection";
    public const string SwitcherIgnoreHoverSelection = "switcherIgnoreHoverSelection";
    public const string SwitcherScreenPlacement = "switcherScreenPlacement";
    public const string SwitcherMaxColumns = "switcherMaxColumns";
    public const string SwitcherPreviewSize = "switcherPreviewSize";
    public const string SwitcherPreviewExcludedApps = "switcherPreviewExcludedApps";
    public const string WindowLayoutHiddenActions = "windowLayoutHiddenActions";
    public const string WindowLayoutWindowGap = "windowLayoutWindowGap";
    public const string WindowLayoutScreenGap = "windowLayoutScreenGap";
    public const string WindowLayoutMarginPercent = "windowLayoutMarginPercent";
    public const string WindowLayoutSideRepeatCyclesThirds = "windowLayoutSideRepeatCyclesThirds";
    public const string WindowLayoutIgnoredApps = "windowLayoutIgnoredApps";
    public const string WindowDirectionalShortcut = "windowDirectionalShortcut";
    public const string PointerDisplayShortcut = "pointerDisplayShortcut";
    public const string WindowEdgeSnapDisabledZones = "windowEdgeSnapDisabledZones";
    public const string WindowEdgeSnapZoneActions = "windowEdgeSnapZoneActions";
    public const string WindowEdgeSnapRestoreOnDrag = "windowEdgeSnapRestoreOnDrag";
    public const string WindowGestureModifiers = "windowGestureModifiers";
    public const string WindowGestureRaiseWindow = "windowGestureRaiseWindow";
    public const string ScrollInverterExceptions = "scrollInverterExceptions";
    public const string ScrollHorizontalModifier = "scrollHorizontalModifier";
    public const string PinchZoomModifier = "pinchZoomModifier";
    public const string LinearScrollLines = "linearScrollLines";
    public const string LinearScrollExceptions = "linearScrollExceptions";
    public const string ScrollSpeedModifier = "scrollSpeedModifier";
    public const string ScrollSpeedMultiplier = "scrollSpeedMultiplier";
    public const string ScrollSpeedExceptions = "scrollSpeedExceptions";
    public const string SmoothScrollStep = "smoothScrollStep";
    public const string SmoothScrollResponse = "smoothScrollResponse";
    public const string SmoothScrollCoast = "smoothScrollCoast";
    public const string SmoothScrollExceptions = "smoothScrollExceptions";
    public const string MouseButtonShortcuts = "mouseButtonShortcuts";
    public const string MouseButtonExceptions = "mouseButtonExceptions";
    public const string MouseSpacesGestureButton = "mouseSpacesGestureButton";
    public const string MouseSpacesGestureFollowsDrag = "mouseSpacesGestureFollowsDrag";
    public const string MouseClickDebounceWindowMs = "mouseClickDebounceWindowMs";
    public const string KeyboardDebounceWindowMs = "keyboardDebounceWindowMs";
    public const string KeyboardDebounceKeyWindows = "keyboardDebounceKeyWindows";
    public const string SuperKeySource = "superKeySource";
    public const string SuperKeyModifiers = "superKeyModifiers";
    public const string SuperKeySoloAction = "superKeySoloAction";
    public const string SuperKeyExceptions = "superKeyExceptions";
    public const string SuperKeyOfficeMask = "superKeyOfficeMask";
    public const string TextSnippets = "textSnippets";
    public const string SnippetLibraryShortcut = "snippetLibraryShortcut";
    public const string QuitProtectionQuitMode = "quitProtectionQuitMode";
    public const string QuitProtectionQuitHoldDurationMs = "quitProtectionQuitHoldDurationMs";
    public const string QuitProtectionQuitDoubleIntervalMs = "quitProtectionQuitDoubleIntervalMs";
    public const string QuitProtectionQuitExtraModifier = "quitProtectionQuitExtraModifier";
    public const string QuitProtectionQuitScope = "quitProtectionQuitScope";
    public const string QuitProtectionQuitExceptions = "quitProtectionQuitExceptions";
    public const string QuitProtectionQuitShowFeedback = "quitProtectionQuitShowFeedback";
    public const string QuitProtectionCloseMode = "quitProtectionCloseMode";
    public const string QuitProtectionCloseHoldDurationMs = "quitProtectionCloseHoldDurationMs";
    public const string QuitProtectionCloseDoubleIntervalMs = "quitProtectionCloseDoubleIntervalMs";
    public const string QuitProtectionCloseExtraModifier = "quitProtectionCloseExtraModifier";
    public const string QuitProtectionCloseScope = "quitProtectionCloseScope";
    public const string QuitProtectionCloseExceptions = "quitProtectionCloseExceptions";
    public const string QuitProtectionCloseShowFeedback = "quitProtectionCloseShowFeedback";

    // MARK: Clipboard and files (M8). Upstream spellings; the shortcuts are Windows chords.
    public const string ClipboardHistoryLimit = "clipboardHistoryLimit";
    public const string ClipboardHistoryRetentionDays = "clipboardHistoryRetentionDays";
    public const string ClipboardHistoryFilterSensitiveText = "clipboardHistoryFilterSensitiveText";
    public const string ClipboardHistoryIncludeImagesFiles = "clipboardHistoryIncludeImagesFiles";
    public const string ClipboardHistoryIgnoredApps = "clipboardHistoryIgnoredApps";
    public const string ClipboardHistoryQuickPreview = "clipboardHistoryQuickPreview";
    public const string ClipboardHistoryShowSourceAppIcons = "clipboardHistoryShowSourceAppIcons";
    public const string ClipboardHistoryLayout = "clipboardHistoryLayout";
    public const string ClipboardHistoryShortcutEnabled = "clipboardHistoryShortcutEnabled";
    public const string ClipboardHistoryShortcut = "clipboardHistoryShortcut";
    public const string ClipboardHistoryWindowWidth = "clipboardHistoryWindowWidth";
    public const string ClipboardHistoryWindowHeight = "clipboardHistoryWindowHeight";
    public const string NotchClipboard = "notchClipboard";
    public const string NotchClipboardWindow = "notchClipboardWindow";
    public const string NotchClipboardCardSize = "notchClipboardCardSize";
    public const string ClipboardAutoClearOnDelay = "clipboardAutoClearOnDelay";
    public const string ClipboardAutoClearDelaySeconds = "clipboardAutoClearDelaySeconds";
    public const string ClipboardAutoClearOnSleep = "clipboardAutoClearOnSleep";
    public const string ClipboardAutoClearOnDisplaySleep = "clipboardAutoClearOnDisplaySleep";
    public const string ClipboardAutoClearOnScreenLock = "clipboardAutoClearOnScreenLock";
    public const string PastePlainShortcut = "pastePlainShortcut";
    public const string UrlCleanerCustomParameters = "urlCleanerCustomParameters";
    public const string UrlCleanerSiteParameters = "urlCleanerSiteParameters";
    public const string UrlCleanerDisabledParameters = "urlCleanerDisabledParameters";
    public const string ShelfShortcutEnabled = "shelfShortcutEnabled";
    public const string ShelfShortcut = "shelfShortcut";
    public const string ShelfShakeToOpen = "shelfShakeToOpen";
    public const string ShelfDropZoneEnabled = "shelfDropZoneEnabled";
    public const string ShelfDockPlacement = "shelfDockPlacement";
    public const string ShelfEdgeDragEnabled = "shelfEdgeDragEnabled";
    public const string ShelfClearOnClose = "shelfClearOnClose";
    public const string ShelfShortcutAddsSelection = "shelfShortcutAddsFinderSelection";
    public const string ShelfAutomaticExclusions = "shelfAutomaticExclusions";
    public const string ColorPickerShortcutEnabled = "colorPickerShortcutEnabled";
    public const string ColorPickerShortcut = "colorPickerShortcut";
    public const string ColorPickerFormat = "colorPickerFormat";
    public const string ColorPickerBareHex = "colorPickerBareHex";
    public const string ScreenOcrShortcutEnabled = "screenOCRShortcutEnabled";
    public const string ScreenOcrShortcut = "screenOCRShortcut";
    public const string ScreenOcrRemoveLineBreaks = "screenOCRRemoveLineBreaks";
    public const string ScreenOcrDetectQrCodes = "screenOCRDetectQRCodes";
    public const string CleaningModeKeepScreenVisible = "cleaningModeKeepScreenVisible";
    public const string CameraPreviewShortcutEnabled = "cameraPreviewShortcutEnabled";
    public const string CameraPreviewShortcut = "cameraPreviewShortcut";
    public const string CameraPreviewDeviceId = "cameraPreviewDeviceId";
    public const string ScratchpadShortcutEnabled = "scratchpadShortcutEnabled";
    public const string ScratchpadShortcut = "scratchpadShortcut";
    public const string ScratchpadRetention = "scratchpadRetention";
    public const string ScratchpadCloseOnClickOutside = "scratchpadCloseOnClickOutside";
    public const string ScratchpadBackgroundOpacity = "scratchpadBackgroundOpacity";
    public const string ScratchpadTextSize = "scratchpadTextSize";
    public const string ScratchpadWindowOrigin = "scratchpadWindowOrigin";
    public const string WallpaperApplyAllDisplays = "wallpaperApplyAllDisplays";
    public const string WallpaperFilter = "wallpaperFilter";
    public const string WallpaperOwnPaths = "wallpaperOwnPaths";
    public const string WallpaperExcludedOwnPaths = "wallpaperExcludedOwnPaths";
    public const string CommandBarShortcutEnabled = "commandBarShortcutEnabled";
    public const string CommandBarShortcut = "commandBarShortcut";
    public const string CommandBarCompactMode = "commandBarCompactMode";
    public const string CommandBarDisabledSources = "commandBarDisabledSources";
    public const string CommandBarAliases = "commandBarAliases";
    public const string CommandBarPins = "commandBarPins";
    public const string CommandBarHidden = "commandBarHidden";
    public const string CommandBarFileScopes = "commandBarFileScopes";
    public const string CommandBarFileIgnores = "commandBarFileIgnores";
    public const string CommandBarPositionOffset = "commandBarPositionOffset";
    public const string CommandBarEmojiSkinTone = "commandBarEmojiSkinTone";
    public const string CommandBarLinks = "commandBarLinks";
    public const string CommandBarRowShortcuts = "commandBarRowShortcuts";
    public const string CommandBarUsage = "commandBarUsage";
    public const string CommandBarQueryHabits = "commandBarQueryHabits";
    public const string CommandBarQueryHabitKey = "commandBarQueryHabitKey";
    public const string QuickLauncherShortcutEnabled = "quickLauncherShortcutEnabled";
    public const string QuickLauncherShortcut = "quickLauncherShortcut";
    public const string QuickLauncherItemOrder = "quickLauncherItemOrder";
    public const string QuickLauncherHiddenItems = "quickLauncherHiddenItems";
    public const string NotchQuickPanel = "notchQuickPanel";
    public const string RadialMenuShortcut = "radialMenuShortcut";
    public const string RadialMenuAtPointer = "radialMenuAtPointer";
    public const string RadialMenuMouseButton = "radialMenuMouseButton";
    public const string RadialMenuActivationMode = "radialMenuActivationMode";
    public const string RadialMenuProfiles = "radialMenuProfiles";
    public const string ScreenshotShowCaptureMenuOnShortcut = "screenshotShowCaptureMenuOnShortcut";
    public const string ScreenOcrShowCaptureMenuOnShortcut = "screenOCRShowCaptureMenuOnShortcut";
    public const string ColorPickerShowCaptureMenuOnShortcut = "colorPickerShowCaptureMenuOnShortcut";
    public const string ScreenshotShortcutEnabled = "screenshotShortcutEnabled";
    public const string ScreenshotShortcut = "screenshotShortcut";
    public const string ScreenshotScrollingAutoScroll = "screenshotScrollingAutoScroll";
    public const string ScreenshotScrollingShortcutEnabled = "screenshotScrollingShortcutEnabled";
    public const string ScreenshotScrollingShortcut = "screenshotScrollingShortcut";
    public const string ScreenshotScrollingShowCaptureMenuOnShortcut = "screenshotScrollingShowCaptureMenuOnShortcut";
    public const string ScreenshotFullScreenShortcutEnabled = "screenshotFullScreenShortcutEnabled";
    public const string ScreenshotFullScreenShortcut = "screenshotFullScreenShortcut";
    public const string ScreenshotLastCaptureShortcutEnabled = "screenshotLastCaptureShortcutEnabled";
    public const string ScreenshotLastCaptureShortcut = "screenshotLastCaptureShortcut";
    public const string RecentCapturesShortcutEnabled = "recentCapturesShortcutEnabled";
    public const string RecentCapturesShortcut = "recentCapturesShortcut";
    public const string ScreenshotClipboardShortcutEnabled = "screenshotClipboardShortcutEnabled";
    public const string ScreenshotClipboardShortcut = "screenshotClipboardShortcut";
    public const string ScreenshotFreeze = "screenshotFreeze";
    public const string ScreenshotHideOwnWindows = "screenshotHideVorssaintWindows";
    public const string ScreenshotSaveFolder = "screenshotSaveFolder";
    public const string ScreenshotSaveSubfolder = "screenshotSaveSubfolder";
    public const string ScreenshotFileNamePattern = "screenshotFileNamePattern";
    public const string ScreenshotFileNumberStart = "screenshotFileNumberStart";
    public const string ScreenshotFileNumberNext = "screenshotFileNumberNext";
    public const string ScreenshotDefaultAction = "screenshotDefaultAction";
    public const string ScreenshotIncludePointer = "screenshotIncludePointer";
    public const string ScreenshotShowLastRegion = "screenshotShowLastRegion";
    public const string ScreenshotHighlightWindows = "screenshotHighlightWindows";
    public const string ScreenshotLoupeStartsOn = "screenshotLoupeStartsOn";
    public const string ScreenshotLoupeRememberZoom = "screenshotLoupeRememberZoom";
    public const string ScreenshotLoupeDefaultZoom = "screenshotLoupeDefaultZoom";
    public const string ScreenshotLoupeLastZoom = "screenshotLoupeLastZoom";
    public const string ScreenshotLoupeSteppedZoomByDefault = "screenshotLoupeSteppedZoomByDefault";
    public const string ScreenshotDownscale = "screenshotDownscale";
    public const string ScreenshotDelay = "screenshotDelay";
    public const string ScreenshotLastTool = "screenshotLastTool";
    public const string ScreenshotLastColor = "screenshotLastColor";
    public const string ScreenshotLastStroke = "screenshotLastStroke";
    public const string ScreenshotLastTextSize = "screenshotLastTextSize";
    public const string ScreenshotLastBlurLevel = "screenshotLastBlurLevel";
    public const string ScreenshotLastBlurStyle = "screenshotLastBlurStyle";
    public const string ScreenshotLastBlurTextOnly = "screenshotLastBlurTextOnly";
    public const string ScreenshotSpotlightDim = "screenshotSpotlightDim";
    public const string ScreenshotLastArrowStyle = "screenshotLastArrowStyle";
    public const string ScreenshotLastSticker = "screenshotLastSticker";
    public const string ScreenshotAnnotationShadows = "screenshotAnnotationShadows";
    public const string ScreenshotToolOrder = "screenshotToolOrder";
    public const string ScreenshotToolShortcutsEnabled = "screenshotToolShortcutsEnabled";
    public const string ScreenshotToolShortcuts = "screenshotToolShortcuts";
    public const string ScreenshotBackdropStyle = "screenshotBackdropStyle";
    public const string ScreenshotBackdropPresets = "screenshotBackdropPresets";
    public const string ScreenshotWatermarkStyle = "screenshotWatermarkStyle";
    public const string ScreenshotWatermarkPresets = "screenshotWatermarkPresets";
    public const string ScreenshotOpenEditorDirectly = "screenshotOpenEditorDirectly";
    public const string ScreenshotCopyToClipboard = "screenshotCopyToClipboard";
    public const string ScreenshotCopyImageOnly = "screenshotCopyImageOnly";
    public const string ScreenshotAddToShelf = "screenshotAddToShelf";
    public const string ScreenshotPreviewPosition = "screenshotPreviewPosition";
    public const string ScreenshotPreviewTakesFocus = "screenshotPreviewTakesFocus";
    public const string ScreenshotPreviewEnabled = "screenshotPreviewEnabled";
    public const string ScreenshotPreviewDuration = "screenshotPreviewDuration";
    public const string PanelUtilityScreenshot = "panelUtilityScreenshot";
    // Screen recorder. Names match upstream so a settings backup round-trips; the machine-only ones are left out of a backup.
    public const string RecorderShortcutEnabled = "recorderShortcutEnabled";
    public const string RecorderShortcut = "recorderShortcut";
    public const string RecorderShowCaptureMenuOnShortcut = "recorderShowCaptureMenuOnShortcut";
    public const string RecorderCountdown = "recorderCountdown";
    public const string RecorderQuality = "recorderQuality";
    public const string RecorderFrameRate = "recorderFrameRate";
    public const string RecorderSystemAudio = "recorderSystemAudio";
    public const string RecorderMicrophone = "recorderMicrophone";
    public const string RecorderMicrophoneDevice = "recorderMicrophoneDevice";
    public const string RecorderSaveFolder = "recorderSaveFolder";
    public const string RecorderOpenEditor = "recorderOpenEditor";
    public const string RecorderAutomaticZoom = "recorderAutomaticZoom";
    public const string RecorderGifSize = "recorderGIFSize";
    public const string RecorderGifFrameRate = "recorderGIFFrameRate";
    public const string RecorderEditorPresets = "recorderEditorPresets";
    public const string RecorderExportFormat = "recorderExportFormat";
    public const string PanelUtilityScreenRecorder = "panelUtilityScreenRecorder";
    // Media tools: local video, GIF, image and text tools (keys keep upstream's names; the accurate and correction switches have no Windows counterpart and only travel in backups).
    public const string MediaLastTool = "mediaLastTool";
    public const string MediaVideoStart = "mediaVideoStart";
    public const string MediaVideoEnd = "mediaVideoEnd";
    public const string MediaVideoQuality = "mediaVideoQuality";
    public const string MediaVideoMaxDimension = "mediaVideoMaxDimension";
    public const string MediaVideoFps = "mediaVideoFPS";
    public const string MediaVideoKeepAudio = "mediaVideoKeepAudio";
    public const string MediaVideoCodec = "mediaVideoCodec";
    public const string MediaVideoSizing = "mediaVideoSizing";
    public const string MediaVideoTargetMegabytes = "mediaVideoTargetMegabytes";
    public const string MediaGifStart = "mediaGIFStart";
    public const string MediaGifEnd = "mediaGIFEnd";
    public const string MediaGifQuality = "mediaGIFQuality";
    public const string MediaGifWidth = "mediaGIFWidth";
    public const string MediaGifFps = "mediaGIFFPS";
    public const string MediaGifLoops = "mediaGIFLoops";
    public const string MediaGifSizing = "mediaGIFSizing";
    public const string MediaGifTargetMegabytes = "mediaGIFTargetMegabytes";
    public const string MediaImageQuality = "mediaImageQuality";
    public const string MediaImageMaxDimension = "mediaImageMaxDimension";
    public const string MediaImageFormat = "mediaImageFormat";
    public const string MediaImageStripMetadata = "mediaImageStripMetadata";
    public const string MediaImageResizeKind = "mediaImageResizeKind";
    public const string MediaImageResizeWidth = "mediaImageResizeWidth";
    public const string MediaImageResizeHeight = "mediaImageResizeHeight";
    public const string MediaImageExactResizeMode = "mediaImageExactResizeMode";
    public const string MediaImageWatermarkKind = "mediaImageWatermarkKind";
    public const string MediaImageWatermarkText = "mediaImageWatermarkText";
    public const string MediaImageWatermarkLogoPath = "mediaImageWatermarkLogoPath";
    public const string MediaImageWatermarkPosition = "mediaImageWatermarkPosition";
    public const string MediaImageWatermarkOpacity = "mediaImageWatermarkOpacity";
    public const string MediaImageWatermarkMargin = "mediaImageWatermarkMargin";
    public const string MediaImageWatermarkScale = "mediaImageWatermarkScale";
    public const string MediaImageRenamePattern = "mediaImageRenamePattern";
    public const string MediaImageBackground = "mediaImageBackground";
    public const string MediaImagePreserveModificationDate = "mediaImagePreserveModificationDate";
    public const string MediaImageSaveInSubfolder = "mediaImageSaveInSubfolder";
    public const string MediaImageProfiles = "mediaImageProfiles";
    public const string MediaImageSelectedProfileId = "mediaImageSelectedProfileID";
    public const string MediaTextAccurate = "mediaTextAccurate";
    public const string MediaTextLanguageCorrection = "mediaTextLanguageCorrection";
    public const string PanelUtilityMedia = "panelUtilityMedia";
    // App management (M11): cleaner, uninstaller, package manager, app updates and the WhatsApp downloads manager. Names match upstream; the machine-only ones are left out of a backup.
    public const string CleanerScheduleFrequency = "cleanerScheduleFrequency";
    public const string CleanerScheduleHour = "cleanerScheduleHour";
    public const string CleanerScheduleMinute = "cleanerScheduleMinute";
    public const string CleanerScheduleWeekday = "cleanerScheduleWeekday";
    public const string CleanerScheduleNotify = "cleanerScheduleNotify";
    public const string CleanerLastAutoRun = "cleanerLastAutoRun";
    public const string CleanerLastAutoFreed = "cleanerLastAutoFreed";
    public const string CleanerLastAutoFailed = "cleanerLastAutoFailed";
    public const string CleanerScreenshotAgeDays = "cleanerScreenshotAgeDays";
    public const string WhatsAppDownloadsEnabled = "whatsAppDownloadsEnabled";
    public const string WhatsAppDownloadsAutomaticEnabled = "whatsAppDownloadsAutomaticEnabled";
    public const string WhatsAppDownloadsCategories = "whatsAppDownloadsCategories";
    public const string WhatsAppDownloadsRetentionDays = "whatsAppDownloadsRetentionDays";
    public const string WhatsAppDownloadsNotify = "whatsAppDownloadsNotify";
    public const string WhatsAppDownloadsIncludeExisting = "whatsAppDownloadsIncludeExisting";
    public const string WhatsAppDownloadsAutomaticStartDate = "whatsAppDownloadsAutomaticStartDate";
    public const string WhatsAppDownloadsLastAutoRun = "whatsAppDownloadsLastAutoRun";
    public const string WhatsAppDownloadsLastCleanup = "whatsAppDownloadsLastCleanup";
    public const string WhatsAppDownloadsLastCleanupCount = "whatsAppDownloadsLastCleanupCount";
    public const string WhatsAppDownloadsLastCleanupBytes = "whatsAppDownloadsLastCleanupBytes";
    public const string WhatsAppDownloadsLastCleanupFailed = "whatsAppDownloadsLastCleanupFailed";
    public const string WhatsAppDownloadsLastCleanupAutomatic = "whatsAppDownloadsLastCleanupAutomatic";
    public const string WhatsAppDownloadsExclusions = "whatsAppDownloadsExclusions";
    public const string WhatsAppDownloadsAccessConfirmed = "whatsAppDownloadsAccessConfirmed";
    public const string WhatsAppOrganizerEnabled = "whatsAppOrganizerEnabled";
    public const string WhatsAppOrganizerDestinationPath = "whatsAppOrganizerDestinationPath";
    public const string WhatsAppOrganizerDelayMinutes = "whatsAppOrganizerDelayMinutes";
    public const string WhatsAppOrganizerCategories = "whatsAppOrganizerCategories";
    public const string WhatsAppOrganizerLayout = "whatsAppOrganizerLayout";
    public const string WhatsAppOrganizerDuplicateAction = "whatsAppOrganizerDuplicateAction";
    public const string WhatsAppOrganizerRecords = "whatsAppOrganizerRecords";
    public const string WhatsAppOrganizerUndoTransaction = "whatsAppOrganizerUndoTransaction";
    public const string WhatsAppOrganizerLastRun = "whatsAppOrganizerLastRun";
    public const string WhatsAppOrganizerLastMoved = "whatsAppOrganizerLastMoved";
    public const string WhatsAppOrganizerLastDuplicates = "whatsAppOrganizerLastDuplicates";
    public const string WhatsAppOrganizerLastFailed = "whatsAppOrganizerLastFailed";
    public const string PanelUtilityUninstaller = "panelUtilityUninstaller";
    public const string UninstallerCommandBarEnabled = "uninstallerCommandBarEnabled";
    public const string UninstallerWatchesTrash = "uninstallerWatchesTrash";
    public const string PanelUtilityCleaner = "panelUtilityCleaner";
    public const string PanelUtilityHomebrew = "panelUtilityHomebrew";
    public const string HomebrewGroupDependencies = "homebrewGroupDependencies";
    public const string PanelUtilityAppUpdates = "panelUtilityAppUpdates";
    public const string AppUpdatesCheckFrequency = "appUpdatesCheckFrequency";
    public const string AppUpdatesIncludeHomebrewApps = "appUpdatesIncludeHomebrewApps";
    public const string AppUpdatesIncludeAppStore = "appUpdatesIncludeAppStore";
    public const string AppUpdatesIncludeOnlineCatalog = "appUpdatesIncludeOnlineCatalog";
    public const string AppUpdatesNotify = "appUpdatesNotify";
    public const string AppUpdatesRules = "appUpdatesRules";
    public const string AppUpdatesLastCheck = "appUpdatesLastCheck";
    public const string AppUpdatesLastCount = "appUpdatesLastCount";
    public const string AppUpdatesNotifiedIds = "appUpdatesNotifiedIDs";
    public const string ScreenshotLastRegion = "screenshotLastRegion";
}
