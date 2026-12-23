using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using IWshRuntimeLibrary;
using NLog;
using Shell32;
using File = System.IO.File;

namespace EverythingToolbar.Launcher
{
    /// <summary>
    /// Store apps such as Settings and Calculator have no shortcut file that Everything could find,
    /// so this keeps a folder with one for each of them.
    /// </summary>
    internal static class StoreAppShortcuts
    {
        private static readonly ILogger Logger = ToolbarLogger.GetLogger("EverythingToolbar.Launcher.StoreAppShortcuts");

        // shortcut: runs once per launch, so a newly installed app shows up after the next sign-in.
        // Watch the package catalog if that turns out to be too late.
        public static void UpdateInBackground()
        {
            var thread = new Thread(Update) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private static void Update()
        {
            try
            {
                var directory = ConfigPaths.GetStoreAppsDirectory();
                Directory.CreateDirectory(directory);
                var stalePaths = new HashSet<string>(
                    Directory.GetFiles(directory, "*.lnk"),
                    StringComparer.OrdinalIgnoreCase
                );

                var shell = new WshShell();
                foreach (FolderItem app in new Shell().NameSpace("shell:AppsFolder").Items())
                {
                    // Only the IDs of packaged apps contain this character. The others come from the Start menu.
                    if (!app.Path.Contains('!'))
                        continue;

                    var name = string.Join("_", app.Name.Split(Path.GetInvalidFileNameChars()));
                    var path = Path.Combine(directory, name + ".lnk");
                    stalePaths.Remove(path);

                    try
                    {
                        var shortcut = (IWshShortcut)shell.CreateShortcut(path);
                        shortcut.TargetPath = @"shell:AppsFolder\" + app.Path;
                        shortcut.Save();
                    }
                    catch (Exception e)
                    {
                        Logger.Error(e, "Failed to create a shortcut for the app {name}.", name);
                    }
                }

                foreach (var path in stalePaths)
                    File.Delete(path);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to update the Store app shortcuts.");
            }
        }
    }
}
