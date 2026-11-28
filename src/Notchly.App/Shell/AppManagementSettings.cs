// SPDX-License-Identifier: GPL-3.0-or-later
// Settings → Tools → Cleaner, WhatsApp downloads, Uninstaller, Package manager and App updates: the counterparts of upstream's settings for the
// four app management features. Schedules and sources are chosen here; everything that removes or installs something has its own window and
// starts only from a button there.
using System.Windows.Controls;
using Notchly.App.AppUpdates;
using Notchly.App.Cleaner;
using Notchly.App.Packages;
using Notchly.App.Uninstall;
using Notchly.Core.Features;
using Notchly.Core.Settings;

namespace Notchly.App.Shell;

internal sealed partial class SettingsPages
{
    private void AddAppManagementSections(StackPanel page)
    {
        AddCleanerSection(page);
        AddWhatsAppSection(page);
        AddUninstallerSection(page);
        AddPackagesSection(page);
        AddAppUpdatesSection(page);
    }

    private static (int, string)[] Hours() => Enumerable.Range(0, 24).Select(h => (h, $"{h:00}:00")).ToArray();

    private void AddCleanerSection(StackPanel page)
    {
        var settings = app.Settings;
        page.Children.Add(Section("Cleaner"));
        page.Children.Add(Caption("Finds caches, logs, leftovers of removed apps and other things your PC can do without, shows them for review, and cleans what stays ticked. Nothing that needs administrator rights is touched."));
        if (!settings.IsAvailable(AppFeature.Cleaner)) page.Children.Add(Caption("Install Cleaner in Features to use it."));
        page.Children.Add(Choice("Clean automatically", "Only what is ticked for you by default, never anything that needs a second look.", DefaultsKey.CleanerScheduleFrequency,
            [("off", "Never"), ("daily", "Every day"), ("weekly", "Every week")]));
        page.Children.Add(NumberChoice("At", "The time of day an automatic cleaning starts; one missed while the PC was off runs shortly after it wakes.", DefaultsKey.CleanerScheduleHour, Hours()));
        page.Children.Add(NumberChoice("On", "The day of the week, for a weekly cleaning.", DefaultsKey.CleanerScheduleWeekday,
            [(1, "Sunday"), (2, "Monday"), (3, "Tuesday"), (4, "Wednesday"), (5, "Thursday"), (6, "Friday"), (7, "Saturday")]));
        page.Children.Add(Toggle("Tell me what was cleaned", "A notification after each automatic cleaning.", DefaultsKey.CleanerScheduleNotify, ""));
        page.Children.Add(NumberChoice("Old screenshots", "How long a screenshot that kept its default name must go untouched before the Cleaner lists it (never ticked for you).", DefaultsKey.CleanerScreenshotAgeDays,
            [(0, "Do not look"), (7, "A week"), (14, "Two weeks"), (30, "A month"), (60, "Two months"), (90, "Three months")]));
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Open the Cleaner", () => app.Features.Get<CleanerService>(AppFeature.Cleaner)?.Open()));
        page.Children.Add(buttons);
    }

    private void AddWhatsAppSection(StackPanel page)
    {
        var settings = app.Settings;
        page.Children.Add(Section("WhatsApp downloads"));
        page.Children.Add(Caption("Looks only at files directly in Downloads that Windows marks as coming from WhatsApp (downloaded through WhatsApp Web). Old ones can be sent to the Recycle Bin, and new ones can be filed into a folder of your choice. It never reads what is inside a file, except to tell exact copies apart before it moves one."));
        page.Children.Add(Toggle("Manage these downloads", null, DefaultsKey.WhatsAppDownloadsEnabled, ""));
        page.Children.Add(NumberChoice("Send to the Recycle Bin after", "Files older than this can be sent to the Recycle Bin from the review.", DefaultsKey.WhatsAppDownloadsRetentionDays,
            [(1, "A day"), (2, "Two days"), (7, "A week"), (14, "Two weeks"), (30, "A month")]));
        page.Children.Add(Toggle("Do it automatically", "Once a day, only for files that arrived after you turned this on.", DefaultsKey.WhatsAppDownloadsAutomaticEnabled, ""));
        page.Children.Add(Toggle("Include files already there", "Lets the automatic cleaning take files older than the day you turned it on.", DefaultsKey.WhatsAppDownloadsIncludeExisting, ""));
        page.Children.Add(Toggle("Tell me when it does something", null, DefaultsKey.WhatsAppDownloadsNotify, ""));
        page.Children.Add(Toggle("File them into a folder", "New downloads are moved after a quiet moment, exact copies handled as you choose, and the last pass can be undone for a week.", DefaultsKey.WhatsAppOrganizerEnabled, ""));
        page.Children.Add(Choice("Layout", null, DefaultsKey.WhatsAppOrganizerLayout, [("flat", "One folder"), ("category", "By kind (Images, Videos…)"), ("month", "By month")]));
        page.Children.Add(Choice("An exact copy of a file already filed", null, DefaultsKey.WhatsAppOrganizerDuplicateAction,
            [("trashNew", "Send the new copy to the Recycle Bin"), ("keepBoth", "Keep both"), ("replaceExisting", "Replace the filed one")]));
        page.Children.Add(NumberChoice("Wait before moving", "Quiet time after a download finishes.", DefaultsKey.WhatsAppOrganizerDelayMinutes, [(1, "A minute"), (5, "5 minutes"), (15, "15 minutes"), (60, "An hour")]));
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Review now", () => { if (app.Features.Get<CleanerService>(AppFeature.Cleaner)?.WhatsApp is { } wa) ManagedDownloads.WhatsAppDownloadsWindow.Open(wa); }));
        page.Children.Add(buttons);
    }

    private void AddUninstallerSection(StackPanel page)
    {
        var settings = app.Settings;
        page.Children.Add(Section("Uninstaller"));
        page.Children.Add(Caption("Removes a program with its own uninstaller (or winget's), then shows what it left behind. Only exact matches start ticked."));
        if (!settings.IsAvailable(AppFeature.Uninstaller)) page.Children.Add(Caption("Install Uninstaller in Features to use it."));
        page.Children.Add(Toggle("Offer a leftover check when a program is removed elsewhere", "Notices a program that disappears from Windows' list (removed from Settings or by its own uninstaller) and offers to look for what it left. Checked once a minute.", DefaultsKey.UninstallerWatchesTrash, ""));
        page.Children.Add(Toggle("Uninstall from the command bar", "Typing the name of a program there offers to uninstall it.", DefaultsKey.UninstallerCommandBarEnabled, ""));
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Open the Uninstaller", () => app.Features.Get<UninstallerService>(AppFeature.Uninstaller)?.Open()));
        page.Children.Add(buttons);
    }

    private void AddPackagesSection(StackPanel page)
    {
        var settings = app.Settings;
        page.Children.Add(Section("Package manager"));
        page.Children.Add(Caption("Search, install, update and remove packages with winget, the Windows package manager, including Microsoft Store apps. Needs the App Installer from the Microsoft Store."));
        if (!settings.IsAvailable(AppFeature.Homebrew)) page.Children.Add(Caption("Install Package manager in Features to use it."));
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Open Packages", () => app.Features.Get<PackagesService>(AppFeature.Homebrew)?.Open()));
        page.Children.Add(buttons);
    }

    private void AddAppUpdatesSection(StackPanel page)
    {
        var settings = app.Settings;
        page.Children.Add(Section("App updates"));
        page.Children.Add(Caption("One list of programs with a newer version available through winget or the Microsoft Store. A check only reads; an update runs when you press Update."));
        if (!settings.IsAvailable(AppFeature.AppUpdates)) page.Children.Add(Caption("Install App updates in Features to use it."));
        page.Children.Add(Choice("Check automatically", null, DefaultsKey.AppUpdatesCheckFrequency, [("off", "Never"), ("daily", "Every day"), ("weekly", "Every week")]));
        page.Children.Add(Toggle("Include winget programs", null, DefaultsKey.AppUpdatesIncludeHomebrewApps, ""));
        page.Children.Add(Toggle("Include Microsoft Store apps", null, DefaultsKey.AppUpdatesIncludeAppStore, ""));
        page.Children.Add(Toggle("Tell me about new updates", "A notification when a check finds updates it has not told you about.", DefaultsKey.AppUpdatesNotify, ""));
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Open App updates", () => app.Features.Get<AppUpdatesService>(AppFeature.AppUpdates)?.Open()));
        buttons.Children.Add(ActionButton("Forget hidden updates", () => settings.Set(DefaultsKey.AppUpdatesRules, "[]")));
        page.Children.Add(buttons);
    }
}
