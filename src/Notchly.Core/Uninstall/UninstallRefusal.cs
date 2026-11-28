// SPDX-License-Identifier: GPL-3.0-or-later
// Port of UninstallerSupport.Refusal and UninstallerSupport.RefusedApp from upstream Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift.
// Windows mapping of the rules: notAnApp -> NoUninstallCommand, systemApp -> WindowsComponent, sharedIdentifier -> SharedRuntime,
// insideAnotherApp -> UpdateEntry, thisApp -> ThisApp, link -> Link, unidentified -> Unidentified, unverifiedTrashMove ->
// UnverifiedRecycleBinMove. The messages are English format strings (the app's localisation layer is not in this assembly).
namespace Notchly.Core.Uninstall;

/// <summary>
/// Why the uninstaller turned a program down. A refused drop springs back, so the empty state names the rule instead of staying silent
/// (upstream issue 1582).
/// </summary>
public enum Refusal
{
    /// <summary>An entry with nothing to run: no uninstall command (upstream: a link, a document or a folder rather than an app).</summary>
    NoUninstallCommand,
    /// <summary>Part of Windows: system component, framework, non-removable, or installed under the Windows folder.</summary>
    WindowsComponent,
    /// <summary>A runtime or driver other programs rely on (Visual C++ redistributables, .NET, WebView2, GPU and chipset drivers).</summary>
    SharedRuntime,
    /// <summary>An update (KB) or an add-on that belongs to another entry, which needs it.</summary>
    UpdateEntry,
    /// <summary>Notchly itself, which removes itself from its own settings.</summary>
    ThisApp,
    /// <summary>An install location that is a link (reparse point) to somewhere else; never its destination.</summary>
    Link,
    /// <summary>No name, or no key or package name, that says which program it is.</summary>
    Unidentified,
    /// <summary>A removal seen in the program list that could not be verified as this program's own last copy.</summary>
    UnverifiedRecycleBinMove,
}

/// <summary>A program the uninstaller turned down, named the way the drop zone says it.</summary>
public sealed record RefusedProgram(string Name, Refusal Refusal)
{
    public const string NoUninstallCommandText = "That entry has no uninstall command, so Notchly cannot remove it.";
    public const string WindowsComponentFormat = "{0} is part of Windows, so it is not removed here.";
    public const string SharedRuntimeFormat = "{0} is a runtime or driver that other programs rely on, so it is not removed here.";
    public const string UpdateEntryFormat = "{0} is an update or add-on for another program, which needs it.";
    public const string ThisAppFormat = "Notchly removes itself from Settings > {0}.";
    public const string LinkFormat = "{0} is installed through a link to somewhere else, so it is not removed.";
    public const string UnidentifiedFormat = "{0} does not say which program it is, so it cannot be removed safely.";
    public const string RecycleBinUnavailableText = "Notchly could not confirm that program was removed, so its data is left alone.";

    /// <summary>The sentence the empty state shows. The self-uninstall refusal names where Notchly removes itself.</summary>
    public string Message(string selfUninstallPlace = "Advanced") => Refusal switch
    {
        Refusal.NoUninstallCommand => NoUninstallCommandText,
        Refusal.WindowsComponent => string.Format(WindowsComponentFormat, Name),
        Refusal.SharedRuntime => string.Format(SharedRuntimeFormat, Name),
        Refusal.UpdateEntry => string.Format(UpdateEntryFormat, Name),
        Refusal.ThisApp => string.Format(ThisAppFormat, selfUninstallPlace),
        Refusal.Link => string.Format(LinkFormat, Name),
        Refusal.Unidentified => string.Format(UnidentifiedFormat, Name),
        Refusal.UnverifiedRecycleBinMove => RecycleBinUnavailableText,
        _ => "",
    };
}
