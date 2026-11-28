using IWshRuntimeLibrary;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

using File = System.IO.File;

namespace WindowerLauncher
{
    internal class App
    {
        private const string WindowerExecutable = "Windower.exe";
        private const int DefaultInstanceLimit = 20;

        private readonly CommandLine commands;
        private readonly Logger logger = Logger.Instance;
        private readonly FileInfo appFile;
        private readonly DirectoryInfo appDirectory;

        private int instanceLimit = DefaultInstanceLimit;

        public static readonly int ProcessorLogicalCores;
        public static readonly int ProcessorPhysicalCores;
        public static readonly IntPtr AllAffinities;

        static App()
        {
            App.ProcessorLogicalCores = Environment.ProcessorCount;

            try
            {
                var numCores = 0;
                var searcher = new ManagementObjectSearcher("SELECT NumberOfCores FROM Win32_Processor");
                foreach (var item in searcher.Get())
                {
                    numCores += Convert.ToInt32(item["NumberOfCores"]);
                }

                App.ProcessorPhysicalCores = numCores;
            }
            catch
            {
                App.ProcessorPhysicalCores = App.ProcessorLogicalCores;
            }

            // Note: There's an issue with how .Net handles affinities in the Process class, in that
            // it uses a 32-bit affinity mask. This means that any system with more than 32 virtual
            // cores will not have the ability to detect and set all possible affinity modes.
            //
            // For now, we'll just have to accept that WindowerLauncher can only work with cores
            // from 0-31 (32 core systems) and anything above that is out of range.
            if (App.ProcessorLogicalCores >= 31)
            {
                App.AllAffinities = (IntPtr)((int)-1);
            }
            else
            {
                App.AllAffinities = (IntPtr)((1 << App.ProcessorLogicalCores) - 1);
            }
        }

        public App(CommandLine commands)
        {
            this.commands = commands;
            this.appFile = new FileInfo(Assembly.GetEntryAssembly().Location)
                ?? throw new Exception("Unable to determine the application path.");
            this.appDirectory = this.appFile.Directory;
        }

        /// <summary>
        /// Cleans up files and folders from older versions, which are no longer relevant. If necessary, upgrades
        /// will occur (converting from old schema to new, etc).
        /// </summary>
        private void VersionCleanup()
        {
            try
            {
                var prompCmd = new FileInfo(Path.Combine(this.appDirectory.FullName, "Command Prompt.cmd"));
                if (prompCmd.Exists)
                {
                    prompCmd.Delete();
                }
            }
            catch (Exception ex)
            {
                this.logger.Log("Warning: Version cleanup failed: {0}", ex.ToString());
            }
        }

        public void Run()
        {
            this.VersionCleanup();

            try
            {
                var version = Assembly.GetEntryAssembly().GetName().Version;

                this.logger.Log("");
                this.logger.Log(" ===========================================================");
                this.logger.Log("  Welcome to WindowerLauncher v{0}!", Assembly.GetEntryAssembly().GetName().Version);
                this.logger.Log(" ===========================================================");
                this.logger.Log("");

                switch (this.commands.Type)
                {
                    case CommandType.None:
                        this.DoNone();
                        break;
                    case CommandType.New:
                        this.DoNew();
                        break;
                    case CommandType.Save:
                        this.DoSave();
                        break;
                    case CommandType.SaveBin:
                    case CommandType.Sb:
                        this.DoSaveBin();
                        break;
                    case CommandType.Run:
                    case CommandType.Activate:
                        this.DoRun();
                        break;
                    case CommandType.Minify:
                        this.DoMinify();
                        break;
                    case CommandType.Id:
                    case CommandType.Ident:
                    case CommandType.Identify:
                        this.DoIdentify();
                        break;
                    case CommandType.Si:
                    case CommandType.SysInfo:
                    case CommandType.SystemInfo:
                        this.DoSysInfo();
                        break;
                    case CommandType.Affinitize:
                        this.DoAffinitize();
                        break;
                    case CommandType.LargeAddressAware:
                    case CommandType.Laa:
                        this.DoLargeAddressAware();
                        break;
                    case CommandType.CoreMap:
                    case CommandType.Cm:
                        this.DoCoreMap();
                        break;
                    case CommandType.Uptime:
                    case CommandType.Ut:
                        this.DoUptime();
                        break;
                    case CommandType.Kill:
                        this.DoKill();
                        break;
                    case CommandType.Version:
                        break;
                }
            }
            catch (Exception ex)
            {
                logger.Error("An unexpected error occurred: {0}", ex.ToString());
            }

            //logger.Log("");
        }

        private void DoNone()
        {
            Console.WriteLine("No command specified.");
            Console.WriteLine("Usage: WindowerLauncher <command> [options]");
            Console.WriteLine("Commands:");
            Console.WriteLine("  activate   Sets up a profile but does not run it (same as run, but Windower is not launched).");
            Console.WriteLine("  affinitize Sets the processor affinity for all active pol.exe instances.");
            Console.WriteLine("  laa        View or configure Large Address Awareness (LAA) for pol.exe.");
            Console.WriteLine("  kill       Kills the pol.exe process associated with a specific toon. Should only be used when things are misbehaving!");
            Console.WriteLine("  new        Creates a new, blank profile.");
            Console.WriteLine("  run        Run Windower using the specified profile.");
            Console.WriteLine("  save       Save your current login configuration. Be sure the profile you want to save is active first!");
            Console.WriteLine("  savebin    Save just the POL bin file for your profile, without creating/updating shortcuts.");
            Console.WriteLine("  si         View some helpful system information.");
            Console.WriteLine("  uptime     Find all running pol.exe instances and identify their associated toon and total process uptime.");
        }

        private void DoSaveBin()
        {
            var hasName = this.commands.GetArgumentString("name", out var name);
            var force = this.commands.GetArgumentBool("force");

            if (!hasName || string.IsNullOrWhiteSpace(name))
            {
                logger.Error("You must specify a name for the login profile using -name:<name>.");
                return;
            }

            this.commands.GetArgumentString("locale", out var locale);
            var polPath = GetPolPath(ref locale);
            if (polPath == null)
            {
                logger.Error("Could not find PlayOnline installation.");
                return;
            }

            var loginDir = new DirectoryInfo(Path.Combine(polPath.FullName, "usr", "all"));
            var loginFile = new FileInfo(Path.Combine(loginDir.FullName, "login_w.bin"));
            if (!loginFile.Exists)
            {
                logger.Error("Could not find PlayOnline login file: {0}", loginFile.FullName);
                return;
            }

            var targetFile = new FileInfo(Path.Combine(appDirectory.FullName, "profiles", locale, $"login_w_{name}.bin"));
            if (targetFile.Exists && !force)
            {
                logger.Error($"A login profile with the name '{name}' already exists. Use -force to overwrite.");
                return;
            }

            if (!targetFile.Directory.Exists)
            {
                targetFile.Directory.Create();
            }

            logger.Log($"Saving your current profile as '{name}'...");
            var fi = loginFile.CopyTo(targetFile.FullName, true);
            if (!fi.Exists)
            {
                logger.Error($"Failed to save login profile for '{name}'.");
                return;
            }

            logger.Log($"The bin file for profile '{name}' has been saved!");
        }

        private void DoSave()
        {
            var hasName = this.commands.GetArgumentString("name", out var name);
            var force = this.commands.GetArgumentBool("force");

            if (!hasName || string.IsNullOrWhiteSpace(name))
            {
                logger.Error("You must specify a name for the login profile using -name:<name>.");
                return;
            }

            var hasCore = this.commands.GetArgumentInt("core", out var core, 0);
            if (hasCore && (core < 0 || core > 30))
            {
                logger.Error("Core values must be between 0-30, inclusive.");
                return;
            }

            this.commands.GetArgumentString("locale", out var locale);
            var polPath = GetPolPath(ref locale);
            if (polPath == null)
            {
                logger.Error("Could not find PlayOnline installation.");
                return;
            }

            var loginDir = new DirectoryInfo(Path.Combine(polPath.FullName, "usr", "all"));
            var loginFile = new FileInfo(Path.Combine(loginDir.FullName, "login_w.bin"));
            if (!loginFile.Exists)
            {
                logger.Error("Could not find PlayOnline login file: {0}", loginFile.FullName);
                return;
            }

            var targetFile = new FileInfo(Path.Combine(appDirectory.FullName, "profiles", locale, $"login_w_{name}.bin"));
            if (targetFile.Exists && !force)
            {
                logger.Error($"A login profile with the name '{name}' already exists. Use -force to overwrite.");
                return;
            }

            if (!targetFile.Directory.Exists)
            {
                targetFile.Directory.Create();
            }

            logger.Log($"Saving your current profile as '{name}'...");
            var fi = loginFile.CopyTo(targetFile.FullName, true);
            if (!fi.Exists)
            {
                logger.Error($"Failed to save login profile for '{name}'.");
                return;
            }

            logger.Log("Saving desktop shortcut...");
            this.commands.GetArgumentInt("leave", out var leave, 10);

            var count = this.GetCountConfig();
            var hasCoreConfig = this.GetCoreConfig(out var coreConfigs, out var coresPerInstance, out var overlap);

            CreateProfileShortcut(name, locale, Math.Max(leave, 1), count, overlap, coreConfigs);
        }

        private void DoNew()
        {
            this.commands.GetArgumentString("locale", out var locale);
            var polPath = GetPolPath(ref locale);
            if (polPath == null)
            {
                logger.Error("Could not find PlayOnline installation.");
                return;
            }

            var loginDir = new DirectoryInfo(Path.Combine(polPath.FullName, "usr", "all"));
            var loginFile = new FileInfo(Path.Combine(loginDir.FullName, "login_w.bin"));

            if (loginFile.Exists)
            {
                var backupFile = new FileInfo(Path.Combine(loginDir.FullName, ".wlbackups", $"login_w_backup_{DateTime.Now.ToString("yyyyMMdd_HHmmss")}.bin"));
                logger.Log($"Backing up current login profile to: {backupFile.FullName}");
                if (!backupFile.Directory.Exists)
                {
                    backupFile.Directory.Create();
                }
                var fi = loginFile.CopyTo(backupFile.FullName, true);
                if (!fi.Exists)
                {
                    logger.Error("Failed to create backup of existing login profile. Aborting.");
                    return;
                }
            }
            else
            {
                logger.Log("No existing login profile was found, so no backup was made. Proceeding.");
            }

            File.WriteAllBytes(loginFile.FullName, Resources.login_w);

            if (this.commands.GetArgumentBool("launch"))
            {
                logger.Log("Your current login profile has been reset. Launching Windower now...");
                this.RunWindower(windowerArguments: this.commands.GetArgumentString("wargs", out var windowerArgs) ? windowerArgs : null);
            }
            else
            {
                logger.Log("Your current login profile has been reset. You can run POL and set up new credentials now.");
            }
        }

        private void DoRun()
        {
            var hasName = this.commands.GetArgumentString("name", out var name);
            if (!hasName || string.IsNullOrWhiteSpace(name))
            {
                hasName = false;
                logger.Log("No name was specified, will proceed with the currently active profile.");
                //logger.Error("You must specify a name for the login profile using -name:<name>.");
                //return;
            }

            this.commands.GetArgumentString("locale", out var locale);
            var polPath = GetPolPath(ref locale);
            if (polPath == null)
            {
                logger.Error("Could not find PlayOnline installation.");
                return;
            }

            var windowerFile = new FileInfo(Path.Combine(appDirectory.FullName, "..", App.WindowerExecutable));
            if (!windowerFile.Exists)
            {
                logger.Error("Could not find Windower executable: {0}", windowerFile.FullName);
                return;
            }

            if (hasName)
            {
                var loginDir = new DirectoryInfo(Path.Combine(polPath.FullName, "usr", "all"));
                var loginFile = new FileInfo(Path.Combine(loginDir.FullName, "login_w.bin"));
                if (!loginFile.Exists)
                {
                    logger.Error("Could not find PlayOnline login file: {0}", loginFile.FullName);
                    return;
                }

                var sourceFile = new FileInfo(Path.Combine(appDirectory.FullName, "profiles", locale, $"login_w_{name}.bin"));
                if (!sourceFile.Exists)
                {
                    logger.Error($"A login profile with the name '{name}' could not be found for the {locale} locale!");
                    return;
                }

                if (!this.AreFilesIdentical(loginFile, sourceFile))
                {
                    var backupFile = new FileInfo(Path.Combine(loginDir.FullName, ".wlbackups", $"login_w_backup_{DateTime.Now.ToString("yyyyMMdd_HHmmss")}.bin"));
                    logger.Log($"Backing up current login profile to: {backupFile.FullName}");
                    if (!backupFile.Directory.Exists)
                    {
                        backupFile.Directory.Create();
                    }
                    loginFile.CopyTo(backupFile.FullName, true);

                    // Perform a minification step after saving the current backup
                    this.DoMinify();

                    logger.Log($"Activating profile: {name}");
                    sourceFile.CopyTo(loginFile.FullName, true);
                }
                else
                {
                    logger.Log($"Profile '{name}' is already active, no changes were made. Proceeding...");
                }
            }

            // Launch windower, unless we're running in "Activate" mode (set up but don't launch)
            if (this.commands.Type != CommandType.Activate)
            {
                var count = this.GetCountConfig();
                var hasCoreConfig = this.GetCoreConfig(out var coreConfigs);

                var polExe = new FileInfo(Path.Combine(polPath.FullName, "pol.exe"));
                if (this.TryGetIsLargeAddressAware(polExe, out var isLaa))
                {
                    logger.Log("Large address awareness is {0} for: ", isLaa ? "ON" : "OFF");
                    logger.Log("  {0}{1}", polExe.FullName, Environment.NewLine);
                }

                for (var i = 0; i < count; i++)
                {
                    this.RunWindower(i,
                        hasCoreConfig ? coreConfigs[i] : null,
                        this.commands.GetArgumentString("wargs", out var windowerArgs) ? windowerArgs : null
                    );
                }
            }
        }

        private void DoMinify()
        {
            this.commands.GetArgumentString("locale", out var locale);
            var polPath = GetPolPath(ref locale);
            if (polPath == null)
            {
                logger.Error("Could not find PlayOnline installation.");
                return;
            }

            this.commands.GetArgumentInt("leave", out var leaveCount, 10);
            if (leaveCount < 0) leaveCount = 0;

            var loginDir = new DirectoryInfo(Path.Combine(polPath.FullName, "usr", "all"));

            var backupDir = new DirectoryInfo(Path.Combine(loginDir.FullName, ".wlbackups"));
            if (!backupDir.Exists)
            {
                logger.Log("The backup folder does not exist, there is nothing to clean up.");
            }

            var backups = backupDir.GetFiles("login_w_backup_*.bin")
                .OrderBy(f => f.Name)
                .ToArray();

            if (backups.Length <= leaveCount)
            {
                logger.Log("No old backups were found to delete.");
                return;
            }

            var numDeleted = 0;
            for (var i = 0; i < backups.Length - leaveCount; i++)
            {
                var file = backups[i];
                logger.Log($"Deleting old backup: {file.Name}");
                try
                {
                    file.Delete();
                    numDeleted++;
                }
                catch (Exception ex)
                {
                    logger.Error("Failed to delete backup: {0}", ex.Message);
                }
            }

            logger.Log("Deleted {0} old backup(s).", numDeleted);
        }

        private void DoIdentify()
        {
            this.commands.GetArgumentString("locale", out var locale);
            var polPath = GetPolPath(ref locale);
            if (polPath == null)
            {
                logger.Error("Could not find PlayOnline installation.");
                return;
            }

            var loginDir = new DirectoryInfo(Path.Combine(polPath.FullName, "usr", "all"));
            var loginFile = new FileInfo(Path.Combine(loginDir.FullName, "login_w.bin"));

            if (!loginFile.Exists)
            {
                logger.Error("Could not find a valid login_w.bin to compare against.");
                return;
            }

            var profilesDir = new DirectoryInfo(Path.Combine(appDirectory.FullName, "profiles", locale));
            var profileFiles = profilesDir.EnumerateFiles("login_w_*.bin");
            //Console.WriteLine("Examining folder: {0}", profilesDir.FullName);
            foreach (var profileFile in profileFiles)
            {
                //Console.WriteLine("Examining file: {0}", profileFile.FullName);
                if (this.AreFilesIdentical(loginFile, profileFile))
                {
                    this.logger.Log("Found! The active PlayOnline{0} profile was sourced from: ", locale);
                    this.logger.Log("  [{0}]", profileFile.FullName);
                    return;
                }
            }

            this.logger.Log(" **The active PlayOnline{0} profile does not match any of your saved profiles!", locale);
        }

        private void DoSysInfo()
        {
            this.logger.Log("System Information:");
            this.logger.Log("   Logical cores:  {0}", App.ProcessorLogicalCores);
            this.logger.Log("   Physical cores: {0}", App.ProcessorPhysicalCores);
        }

        private void DoKill()
        {
            if (!this.commands.GetArgumentString("name", out var name))
            {
                logger.Warn("No toon name was specified to kill.");
                return;
            }

            var processes = Process.GetProcessesByName("pol")
                .Where(p => !string.IsNullOrWhiteSpace(p.MainWindowTitle) && string.Equals(p.MainWindowTitle, name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (!processes.Any())
            {
                logger.Warn("No matching processes were found.");
                return;
            }

            if (processes.Length == 1)
            {
                logger.Log($"Found 1 matching process to kill!");
            }
            else
            {
                logger.Log($"Found {processes.Length} matching processes to kill!");
            }
            logger.Log("");

            foreach (var process in processes)
            {
                try
                {
                    logger.Log($"Attempting to kill proces {process.Id}...");
                    process.Kill();
                    logger.Log("   The process was successfully killed!");
                }
                catch (Exception e)
                {
                    logger.Error($"Failed to kill process {process.Id}: {e.Message}");
                }
            }
        }

        private void DoUptime()
        {
            var processes = Process.GetProcessesByName("pol")
                .OrderBy(p => p.StartTime)
                .ThenBy(p => p.Id)
                .ToArray();

            if (processes.Length == 0)
            {
                logger.Warn("No running pol.exe processes were found.");
                return;
            }

            var reftime = DateTime.Now;
            int i = 1;
            foreach (var process in processes)
            {
                var runtime = reftime.Subtract(process.StartTime);
                var title = string.IsNullOrWhiteSpace(process.MainWindowTitle) ? "<<Unknown>>" : process.MainWindowTitle.Trim();
                logger.Log($"{i}. Process Id {process.Id}: {title}");
                logger.Log($"      Started:  {process.StartTime:yyyy-MM-dd HH:mm:ss.fff}");
                logger.Log($"      Uptime:   {(int)runtime.Days:N0} days, {(int)runtime.Hours:D2}h{(int)runtime.Minutes:D2}m{(int)runtime.Seconds:D2}s");

                i++;
            }
        }

        private void DoAffinitize()
        {
            int originalInstanceLimit = this.instanceLimit;

            try
            {
                this.instanceLimit = int.MaxValue;

                var processes = Process.GetProcessesByName("pol")
                    .OrderBy(p => p.StartTime)
                    .ThenBy(p => p.Id)
                    .ToArray();
                if (processes.Length == 0)
                {
                    logger.Error("No running pol.exe processes were found.");
                    return;
                }

                bool readOnly = this.commands.GetArgumentBool("readonly") || this.commands.GetArgumentBool("ro");

                if (!this.GetCoreConfig(out var coreConfigs, processes.Length, getLabel: (i) =>
                {
                    return $"PlayOnline #{i + 1} / PID={processes[i].Id} ({processes[i].MainWindowTitle ?? "n/a"})";
                }))
                {
                    logger.Error("No valid core configuration settings were specified.");
                    return;
                }



                if (!readOnly)
                {
                    bool force = this.commands.GetArgumentBool("force");
                    for (int i = 0; i < processes.Length; i++)
                    {
                        var process = processes[i];
                        var config = coreConfigs[i];
                        if (force || process.ProcessorAffinity == IntPtr.Zero || process.ProcessorAffinity == App.AllAffinities)
                        {
                            process.ProcessorAffinity = (IntPtr)config.AffinityMask;
                            logger.Log("**Process PID={0} ({1}) has been updated.", process.Id, process.MainWindowTitle ?? "n/a");
                        }
                        else
                        {
                            logger.Log("**WARNING: Process PID={0} already has an affinity. Use -force to override prior affinity settings.", process.Id);
                        }
                    }
                }
                else
                {
                    logger.Log("**Running in READONLY mode. No affinities will be modified.");
                }
            }
            finally
            {
                this.instanceLimit = originalInstanceLimit;
            }
        }

        private void DoLargeAddressAware()
        {
            this.commands.GetArgumentString("locale", out var locale);
            var polPath = GetPolPath(ref locale);
            if (polPath == null)
            {
                logger.Error("Could not find PlayOnline installation.");
                return;
            }

            var polExe = new FileInfo(Path.Combine(polPath.FullName, "pol.exe"));
            if (!polExe.Exists)
            {
                logger.Error("The pol.exe file could not be found.");
                return;
            }

            if (commands.GetArgumentString("set", out var value))
            {
                var toggleOn = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
                var toggleOff = string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase);

                if (toggleOn)
                {
                    this.UpdateLargeAddressAware(polExe, true);
                }
                else if (toggleOff)
                {
                    this.UpdateLargeAddressAware(polExe, false);
                }
            }

            if (this.TryGetIsLargeAddressAware(polExe, out var isLaa))
            {
                logger.Log("Large address awareness is {0} for: ", isLaa ? "ON" : "OFF");
                logger.Log("  {0}", polExe.FullName);
            }
        }

        private void DoCoreMap()
        {
            var originalInstanceLimit = this.instanceLimit;

            try
            {
                this.instanceLimit = int.MaxValue;

                if (!this.GetCoreConfig(out var configs, null, "Sample Core Map #{0}"))
                {
                    logger.Warn("No core configuration was specified to map.");
                }
            }
            finally
            {
                this.instanceLimit = originalInstanceLimit;
            }
        }

        private const ushort PE_LAA_FLAG = 0x20;

        private bool TryGetIsLargeAddressAware(FileInfo polExe, out bool isLaa)
        {
            isLaa = false;

            try
            {
                if (polExe?.Exists != true)
                {
                    logger.Error("The pol.exe file could not be found.");
                    return false;
                }

                isLaa = this.IsLargeAddressAware(polExe);
                return true;
            }
            catch (Exception e)
            {
                logger.Error("Failed to read large address aware information: {0}", e.Message);
                return false;
            }
        }

        private bool IsLargeAddressAware(FileInfo polExe)
        {
            using (var stream = new FileStream(polExe.FullName, FileMode.Open, FileAccess.Read))
            {
                using (var reader = new BinaryReader(stream))
                {
                    // Read the MZ signature to verify this is a valid executable
                    if (reader.ReadUInt16() != 0x5A4D)
                    {
                        throw new Exception("An invalid MZ signature was detected.");
                    }

                    // The location of the portable executable header is stored as a
                    // 32-bit integer value at file offset 0x3C.
                    reader.BaseStream.Position = 0x3C;
                    int portableExecutableHeaderOffset = reader.ReadInt32();

                    // Read the portable executable header signature, a 32-bit unsigned
                    // integer value in the first four bytes of our PE header offset.
                    reader.BaseStream.Position = portableExecutableHeaderOffset;
                    if (reader.ReadUInt32() != 0x00004550)
                    {
                        throw new Exception("An invalid portable executable header signature was detected.");
                    }

                    // File characteristics are stored 18 bytes past the PE header signature
                    reader.BaseStream.Position += 18;

                    ushort flags = reader.ReadUInt16();

                    return (flags & PE_LAA_FLAG) == PE_LAA_FLAG;
                }
            }
        }

        private bool UpdateLargeAddressAware(FileInfo polExe, bool enable)
        {
            try
            {
                using (var stream = new FileStream(polExe.FullName, FileMode.Open, FileAccess.ReadWrite))
                {
                    using (var reader = new BinaryReader(stream))
                    {
                        // Read the MZ signature to verify this is a valid executable
                        if (reader.ReadUInt16() != 0x5A4D)
                        {
                            return false;
                        }

                        // The location of the portable executable header is stored as a
                        // 32-bit integer value at file offset 0x3C.
                        reader.BaseStream.Position = 0x3C;
                        int portableExecutableHeaderOffset = reader.ReadInt32();

                        // Read the portable executable header signature, a 32-bit unsigned
                        // integer value in the first four bytes of our PE header offset.
                        reader.BaseStream.Position = portableExecutableHeaderOffset;
                        if (reader.ReadUInt32() != 0x00004550)
                        {
                            return false;
                        }

                        // Flags are stored 18 bytes past the PE header signature
                        var flagsPosition = reader.BaseStream.Position + 18;
                        reader.BaseStream.Position = flagsPosition;

                        var flags = reader.ReadUInt16();

                        if (enable)
                        {
                            flags = (ushort)(flags | PE_LAA_FLAG);
                        }
                        else
                        {
                            flags = (ushort)(flags & ~PE_LAA_FLAG);
                        }

                        reader.BaseStream.Position = flagsPosition;
                        reader.BaseStream.Write(BitConverter.GetBytes(flags), 0, 2);
                    }
                }

                return true;
            }
            catch (Exception e)
            {
                logger.Error("Failed to update LAA header: {0}{1}", e.Message, Environment.NewLine);
                return false;
            }
        }

        /// <summary>
        /// These are all the possible registry paths for PlayOnline installations. It covers
        /// 32-bit and 64-bit Windows, as well as the US, JP, and EU versions.
        /// </summary>
        static readonly string[] PolRegistryPaths = new[]
        {
            @"SOFTWARE\Wow6432Node\PlayOnlineUS\InstallFolder",
            @"SOFTWARE\Wow6432Node\PlayOnlineJP\InstallFolder",
            @"SOFTWARE\Wow6432Node\PlayOnlineEU\InstallFolder",
            @"SOFTWARE\PlayOnlineUS\InstallFolder",
            @"SOFTWARE\PlayOnlineJP\InstallFolder",
            @"SOFTWARE\PlayOnlineEU\InstallFolder",
        };

        private void CreateProfileShortcut(string profileName, string profileLocale, int leave, int count, int overlap, CoreConfig[] coreConfigs = null)
        {
            WshShell wsh = new WshShell();

            var shortcutName = $"{profileName} ({profileLocale}) - WindowerLauncher";
            var shortcutFiles = new FileInfo[]
            {
                new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), shortcutName + ".lnk")),
            };

            var args = $"run -name:\"{profileName}\" -locale:{profileLocale} -leave:{leave} -count:{count} -overlap:{overlap}";

            if (coreConfigs?.Any() == true)
            {
                args = args + $" -core:{coreConfigs[0].BaseCore} -ncore:{coreConfigs[0].Count}";
            }

            foreach (var shortcutFile in shortcutFiles)
            {
                if (!shortcutFile.Directory.Exists)
                {
                    shortcutFile.Directory.Create();
                }

                IWshShortcut shortcut = wsh.CreateShortcut(shortcutFile.FullName) as IWshShortcut;
                shortcut.Arguments = args;
                shortcut.TargetPath = appFile.FullName;
                shortcut.WindowStyle = 1;
                shortcut.Description = $"Runs WindowerLauncher for profile '{profileName}' ({profileLocale} locale)";
                shortcut.WorkingDirectory = appFile.Directory.FullName;
                shortcut.IconLocation = Path.Combine(appFile.Directory.FullName, "Icon.ico");
                shortcut.Save();

                // This nonsense is required to make the "Run as administrator" option checked by default. One would
                // think there would be a better way to do this, but apparently not.
                using (var stream = new FileStream(shortcutFile.FullName, FileMode.Open, FileAccess.ReadWrite))
                {
                    stream.Seek(21, SeekOrigin.Begin);  // Move to byte offset 21
                    int b = stream.ReadByte();          // Read the current byte
                    stream.Seek(21, SeekOrigin.Begin);  // Go back to the position
                    stream.WriteByte((byte)(b | 0x20)); // Set the sixth bit (0x20) to enable "Run as administrator"
                }
            }

            var batchFile = new FileInfo(Path.Combine(appDirectory.FullName, "profiles", shortcutName + ".bat"));
            if (!batchFile.Directory.Exists)
            {
                batchFile.Directory.Create();
            }
            File.WriteAllLines(batchFile.FullName, new string[]
            {
                $"@ECHO OFF",
                $"PUSHD %~dp0",
                $@"..\WindowerLauncher.exe {args}",
            });
        }

        private class CoreConfig
        {
            public CoreConfig(int baseCore, int count)
            {
                this.BaseCore = baseCore;
                this.Count = count;
                this.Cores = new int[count];
                this.AffinityMask = 0;

                for (var i = 0; i < count; i++)
                {
                    this.Cores[i] = (baseCore + i) % App.ProcessorLogicalCores;
                    AffinityMask |= (1 << this.Cores[i]);
                }

                this.BaseCore = this.Cores[0];
            }

            public override string ToString()
            {
                return this.ToString(null);
            }

            public string ToString(string label)
            {
                var sb = new StringBuilder();

                if (string.IsNullOrWhiteSpace(label))
                {
                    label = this.Label;
                }

                sb.AppendLine($"{(string.IsNullOrWhiteSpace(label) ? "Instance" : label)} Core Configuration:");

                sb.AppendLine($"  Assigned cores:  {string.Join(",", this.Cores)} ({this.Cores.Length} of {App.ProcessorLogicalCores})");
                sb.AppendLine($"  Affinity mask:   {this.AffinityMask.ToString("X8")}");

                return sb.ToString();
            }

            public int BaseCore;
            public int Count;
            public int[] Cores;
            public int AffinityMask;
            public string Label;
        }

        private int GetCountConfig(int? countOverride = null)
        {
            int count = 0;
            if (countOverride.HasValue)
            {
                count = countOverride.Value;
            }
            else
            {
                this.commands.GetArgumentInt("count", out count, 1);
            }

            return Math.Min(Math.Max(count, 1), this.instanceLimit);
        }

        private int GetOverlapConfig(int coresPerInstance, int? overlapOverride = null)
        {
            int overlap = 0;
            if (overlapOverride.HasValue)
            {
                overlap = overlapOverride.Value;
            }
            else
            {
                this.commands.GetArgumentInt("overlap", out overlap, 0);
            }

            // Validate the core overlap. It must be between 0 and one less than the core count per instance.
            return Math.Min(Math.Max(overlap, 0), coresPerInstance - 1);
        }

        private bool GetCoreConfig(out CoreConfig[] coreConfigs, int? countOverride = null, string label = null, Func<int, string> getLabel = null)
        {
            return this.GetCoreConfig(out coreConfigs, out var _, out var _, countOverride, label, getLabel);
        }

        private bool GetCoreConfig(out CoreConfig[] coreConfigs, out int coresPerInstance, out int overlap, int? countOverride = null, string label = null, Func<int, string> getLabel = null)
        {
            coreConfigs = null;
            coresPerInstance = 0;
            overlap = 0;

            var instanceCount = countOverride.HasValue ? countOverride.Value : this.GetCountConfig(countOverride);

            var hasConfig = this.commands.GetArgumentInt("core", out var baseCore);
            if (hasConfig)
            {
                baseCore = Math.Min(Math.Max(baseCore, 0), 30);

                this.commands.GetArgumentInt("ncore", out coresPerInstance, 1);
                coresPerInstance = Math.Max(coresPerInstance, 1);

                overlap = this.GetOverlapConfig(coresPerInstance);

                this.logger.Log("");

                var assignedCores = new Dictionary<int, int>();

                coreConfigs = new CoreConfig[instanceCount];
                for (var i = 0; i < instanceCount; i++)
                {
                    var core = baseCore + (i * coresPerInstance) - (i * overlap);

                    for (var j = 0; j < coresPerInstance; j++)
                    {
                        var key = (core + j) % App.ProcessorLogicalCores;
                        if (!assignedCores.ContainsKey(key))
                        {
                            assignedCores[key] = 1;
                        }
                        else
                        {
                            assignedCores[key]++;
                        }
                    }

                    if (getLabel != null)
                    {
                        label = getLabel(i);
                    }

                    coreConfigs[i] = new CoreConfig(core, coresPerInstance);
                    this.logger.Log(coreConfigs[i].ToString(
                        string.Format(string.IsNullOrWhiteSpace(label) ? "Instance #{0}" : label, i + 1)
                    ));
                }

                this.logger.Log("You have allocated a total of {0:N0} core(s)!", assignedCores.Count);

                if (commands.GetArgumentBool("verbose"))
                {
                    this.logger.Log("");
                    this.logger.Log("Core allocations:", assignedCores.Count);
                    this.logger.Log("{0}",
                        string.Join("\n", assignedCores.Keys.OrderBy(k => k).Select(k => $"  -Core #{k} x{assignedCores[k]:N0}"))
                    );
                }

                this.logger.Log("");

                return true;
            }

            return false;
        }

        private void RunWindower(int instance = 0, CoreConfig coreConfig = null, string windowerArguments = null)
        {
            if (instance > 0)
            {
                logger.Log("Launching [Windower.exe {0}] instance #{1}...", windowerArguments ?? "", instance + 1);
            }
            else
            {
                logger.Log("Launching [Windower.exe {0}]...", windowerArguments ?? "");
            }

            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(this.appDirectory.FullName, "..", App.WindowerExecutable),
                WorkingDirectory = this.appDirectory.Parent.FullName,
                UseShellExecute = false,
                RedirectStandardError = false,
                RedirectStandardOutput = false,
                RedirectStandardInput = false,
                CreateNoWindow = false,
                Arguments = windowerArguments ?? "",
            };

            using (var process = System.Diagnostics.Process.Start(startInfo))
            {
                if (coreConfig != null)
                {
                    process.WaitForInputIdle(5000);
                    if (!process.HasExited)
                    {
                        process.ProcessorAffinity = (IntPtr)coreConfig.AffinityMask;
                    }
                }
            }
        }

        private bool AreFilesIdentical(FileInfo f1, FileInfo f2)
        {
            f1.Refresh();
            f2.Refresh();

            if (!f1.Exists || !f2.Exists)
            {
                return false;
            }

            if (f1.Length != f2.Length)
            {
                return false;
            }

            var b1 = File.ReadAllBytes(f1.FullName);
            var b2 = File.ReadAllBytes(f2.FullName);

            if (b1.Length != b2.Length)
            {
                return false;
            }

            return b1.SequenceEqual(b2);
        }

        /// <summary>
        /// Get the PlayOnline installation path from the registry.
        /// </summary>
        /// <returns>Returns a DirectoryInfo object if a valid folder is found, or null otherwise.</returns>
        private DirectoryInfo GetPolPath(ref string locale)
        {
            foreach (var path in PolRegistryPaths)
            {
                if (string.IsNullOrWhiteSpace(locale) || path.EndsWith($@"\PlayOnline{locale}\InstallFolder", StringComparison.OrdinalIgnoreCase))
                {
                    var currentLocale =
                        path.EndsWith(@"\PlayOnlineUS\InstallFolder", StringComparison.OrdinalIgnoreCase) ? "US" :
                        path.EndsWith(@"\PlayOnlineJP\InstallFolder", StringComparison.OrdinalIgnoreCase) ? "JP" :
                        path.EndsWith(@"\PlayOnlineEU\InstallFolder", StringComparison.OrdinalIgnoreCase) ? "EU" : null;

                    if (currentLocale != null)
                    {
                        using (var key = Registry.LocalMachine.OpenSubKey(path))
                        {
                            if (key != null)
                            {
                                var polPath = key.GetValue("1000") as string;
                                if (!string.IsNullOrWhiteSpace(polPath))
                                {
                                    var di = new DirectoryInfo(polPath);
                                    if (di.Exists)
                                    {
                                        logger.Log($"Found PlayOnline{currentLocale} install:\n  [{di.FullName}]\n");
                                        locale = currentLocale;
                                        return di;
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return null;
        }
    }
}
