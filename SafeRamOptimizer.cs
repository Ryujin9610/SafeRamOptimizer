using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Oxide.Core;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("SafeRamOptimizer", "OpenAI", "2.0.0")]
    [Description("Conservative Rust RAM monitoring with Linux cgroup v2 diagnostics.")]
    public class SafeRamOptimizer : RustPlugin
    {
        private const string PermUse = "saferamoptimizer.use";
        private const string PermOptimize = "saferamoptimizer.optimize";
        private const string PermAdmin = "saferamoptimizer.admin";

        private PluginConfig config;
        private Timer sampleTimer;
        private Timer maintenanceTimer;
        private readonly Queue<Sample> history = new Queue<Sample>();
        private DateTime lastAlert = DateTime.MinValue;
        private DateTime lastFullGc = DateTime.MinValue;
        private bool unloading;

        private class PluginConfig
        {
            public float MonitoringIntervalSeconds = 300f;
            public int HistorySamples = 72;
            public bool EnableCgroupMonitoring = true;
            public string CgroupPath = "/sys/fs/cgroup";
            public bool EnableMemoryAlerts = true;
            public float MemoryWarningPercent = 85f;
            public float SwapWarningPercent = 80f;
            public int AlertCooldownMinutes = 30;
            public bool EnableLeakDetection = true;
            public int LeakSamples = 6;
            public float LeakGrowthPercent = 20f;
            public bool EnableAutomaticGC = false;
            public float MaintenanceIntervalMinutes = 60f;
            public long AutomaticGCThresholdMB = 1024;
            public bool AllowAutomaticFullGC = false;
            public int FullGCCooldownMinutes = 60;
            public bool EnableEntityMonitoring = true;
            public bool LogSamples = true;
        }

        private class Sample
        {
            public DateTime Time;
            public long WorkingSet;
            public long PrivateMemory;
            public long ManagedMemory;
            public long CgroupMemory;
            public long CgroupLimit;
            public long Swap;
            public long SwapLimit;
            public int Entities;
            public int Players;
        }

        private class ContainerStats
        {
            public bool Available;
            public long Memory = -1;
            public long MemoryLimit = -1;
            public long Swap = -1;
            public long SwapLimit = -1;
            public long Anon;
            public long File;
            public long Kernel;
            public long Oom;
            public long OomKills;
            public float PressureSome = -1f;
            public float PressureFull = -1f;
        }

        protected override void LoadDefaultConfig()
        {
            config = new PluginConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<PluginConfig>();
                if (config == null)
                    throw new Exception("Configuration was empty.");
            }
            catch
            {
                PrintWarning("Invalid configuration. Creating defaults.");
                LoadDefaultConfig();
            }

            SanitizeConfig();
            SaveConfig();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(config, true);
        }

        private void SanitizeConfig()
        {
            config.MonitoringIntervalSeconds = Mathf.Clamp(config.MonitoringIntervalSeconds, 60f, 86400f);
            config.HistorySamples = Mathf.Clamp(config.HistorySamples, 6, 500);
            config.MaintenanceIntervalMinutes = Mathf.Clamp(config.MaintenanceIntervalMinutes, 10f, 10080f);
            config.MemoryWarningPercent = Mathf.Clamp(config.MemoryWarningPercent, 10f, 99f);
            config.SwapWarningPercent = Mathf.Clamp(config.SwapWarningPercent, 10f, 99f);
            config.LeakSamples = Mathf.Clamp(config.LeakSamples, 3, config.HistorySamples);
            config.AlertCooldownMinutes = Mathf.Clamp(config.AlertCooldownMinutes, 5, 1440);
            config.FullGCCooldownMinutes = Mathf.Clamp(config.FullGCCooldownMinutes, 10, 1440);
            config.AutomaticGCThresholdMB = Math.Max(128, config.AutomaticGCThresholdMB);
            config.CgroupPath = string.IsNullOrWhiteSpace(config.CgroupPath)
                ? "/sys/fs/cgroup"
                : config.CgroupPath.TrimEnd('/');
        }

        private void Init()
        {
            permission.RegisterPermission(PermUse, this);
            permission.RegisterPermission(PermOptimize, this);
            permission.RegisterPermission(PermAdmin, this);
        }

        private void OnServerInitialized()
        {
            sampleTimer = timer.Every(config.MonitoringIntervalSeconds, TakeSample);

            if (config.EnableAutomaticGC)
                maintenanceTimer = timer.Every(config.MaintenanceIntervalMinutes * 60f, AutomaticMaintenance);

            TakeSample();
            Puts("SafeRamOptimizer v2.0.0 loaded.");
            Puts("Cgroup v2 monitoring: " + (config.EnableCgroupMonitoring ? "enabled" : "disabled"));
        }

        private void Unload()
        {
            unloading = true;
            sampleTimer?.Destroy();
            maintenanceTimer?.Destroy();
            sampleTimer = null;
            maintenanceTimer = null;
            history.Clear();
        }

        private bool HasPermission(BasePlayer player, string requiredPermission)
        {
            if (player == null)
                return false;

            if (player.IsAdmin ||
                permission.UserHasPermission(player.UserIDString, PermAdmin) ||
                permission.UserHasPermission(player.UserIDString, requiredPermission))
                return true;

            SendReply(player, "You don't have permission to use this command.");
            return false;
        }

        private bool ConsolePermission(ConsoleSystem.Arg arg, string requiredPermission)
        {
            BasePlayer player = arg.Player();
            return player == null || HasPermission(player, requiredPermission);
        }

        [ChatCommand("ram")]
        private void CmdRam(BasePlayer player, string command, string[] args)
        {
            if (HasPermission(player, PermUse)) SendStatus(player);
        }

        [ChatCommand("ram.info")]
        private void CmdInfo(BasePlayer player, string command, string[] args)
        {
            if (HasPermission(player, PermUse)) SendStatus(player);
        }

        [ChatCommand("ram.container")]
        private void CmdContainer(BasePlayer player, string command, string[] args)
        {
            if (HasPermission(player, PermUse)) SendContainer(player);
        }

        [ChatCommand("ram.report")]
        private void CmdReport(BasePlayer player, string command, string[] args)
        {
            if (HasPermission(player, PermUse)) SendEntityReport(player);
        }

        [ChatCommand("ram.optimize")]
        private void CmdOptimize(BasePlayer player, string command, string[] args)
        {
            if (HasPermission(player, PermOptimize)) RunMaintenance(player);
        }

        [ChatCommand("ram.gc")]
        private void CmdGc(BasePlayer player, string command, string[] args)
        {
            if (HasPermission(player, PermOptimize)) RunGC(player);
        }

        [ConsoleCommand("ram.info")]
        private void ConsoleInfo(ConsoleSystem.Arg arg)
        {
            if (ConsolePermission(arg, PermUse)) SendStatus(arg.Player());
        }

        [ConsoleCommand("ram.container")]
        private void ConsoleContainer(ConsoleSystem.Arg arg)
        {
            if (ConsolePermission(arg, PermUse)) SendContainer(arg.Player());
        }

        [ConsoleCommand("ram.report")]
        private void ConsoleReport(ConsoleSystem.Arg arg)
        {
            if (ConsolePermission(arg, PermUse)) SendEntityReport(arg.Player());
        }

        [ConsoleCommand("ram.optimize")]
        private void ConsoleOptimize(ConsoleSystem.Arg arg)
        {
            if (ConsolePermission(arg, PermOptimize)) RunMaintenance(arg.Player());
        }

        [ConsoleCommand("ram.gc")]
        private void ConsoleGc(ConsoleSystem.Arg arg)
        {
            if (ConsolePermission(arg, PermOptimize)) RunGC(arg.Player());
        }

        // Reads files exposed inside the container. A missing/inaccessible file
        // is treated as unavailable rather than causing plugin failure.
        private string ReadCgroup(string filename)
        {
            try
            {
                string path = Path.Combine(config.CgroupPath, filename);
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch
            {
                return null;
            }
        }

        private long ReadCgroupNumber(string filename)
        {
            string value = ReadCgroup(filename);
            long parsed;

            if (string.IsNullOrEmpty(value) || value == "max")
                return -1;

            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                ? parsed : -1;
        }

        private Dictionary<string, long> ReadKeyValues(string filename)
        {
            Dictionary<string, long> values = new Dictionary<string, long>();
            string content = ReadCgroup(filename);
            if (string.IsNullOrEmpty(content))
                return values;

            foreach (string line in content.Split('\n'))
            {
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                long value;
                if (parts.Length >= 2 &&
                    long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                    values[parts[0]] = value;
            }

            return values;
        }

        private float ReadPressureAvg10(string filename, string pressureType)
        {
            string content = ReadCgroup(filename);
            if (string.IsNullOrEmpty(content))
                return -1f;

            foreach (string line in content.Split('\n'))
            {
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || parts[0] != pressureType)
                    continue;

                foreach (string part in parts)
                {
                    if (!part.StartsWith("avg10=", StringComparison.Ordinal))
                        continue;

                    float value;
                    if (float.TryParse(part.Substring(6), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out value))
                        return value;
                }
            }

            return -1f;
        }

        private ContainerStats GetContainerStats()
        {
            ContainerStats stats = new ContainerStats();
            if (!config.EnableCgroupMonitoring)
                return stats;

            stats.Memory = ReadCgroupNumber("memory.current");
            stats.MemoryLimit = ReadCgroupNumber("memory.max");
            stats.Swap = ReadCgroupNumber("memory.swap.current");
            stats.SwapLimit = ReadCgroupNumber("memory.swap.max");

            Dictionary<string, long> memory = ReadKeyValues("memory.stat");
            Dictionary<string, long> events = ReadKeyValues("memory.events");

            memory.TryGetValue("anon", out stats.Anon);
            memory.TryGetValue("file", out stats.File);
            memory.TryGetValue("kernel", out stats.Kernel);
            events.TryGetValue("oom", out stats.Oom);
            events.TryGetValue("oom_kill", out stats.OomKills);

            stats.PressureSome = ReadPressureAvg10("memory.pressure", "some");
            stats.PressureFull = ReadPressureAvg10("memory.pressure", "full");
            stats.Available = stats.Memory >= 0;
            return stats;
        }

        private int GetEntityCount()
        {
            if (!config.EnableEntityMonitoring)
                return -1;

            try
            {
                return BaseNetworkable.serverEntities == null
                    ? -1
                    : BaseNetworkable.serverEntities.Count;
            }
            catch
            {
                return -1;
            }
        }

        private void TakeSample()
        {
            if (unloading)
                return;

            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    ContainerStats container = GetContainerStats();
                    Sample sample = new Sample
                    {
                        Time = DateTime.UtcNow,
                        WorkingSet = process.WorkingSet64,
                        PrivateMemory = process.PrivateMemorySize64,
                        ManagedMemory = GC.GetTotalMemory(false),
                        CgroupMemory = container.Memory,
                        CgroupLimit = container.MemoryLimit,
                        Swap = container.Swap,
                        SwapLimit = container.SwapLimit,
                        Entities = GetEntityCount(),
                        Players = BasePlayer.activePlayerList == null ? 0 : BasePlayer.activePlayerList.Count
                    };

                    history.Enqueue(sample);
                    while (history.Count > config.HistorySamples)
                        history.Dequeue();

                    if (config.LogSamples)
                        Puts(FormatSample(sample));

                    CheckAlerts(container);
                }
            }
            catch (Exception ex)
            {
                PrintWarning("Memory sampling failed: " + ex.Message);
            }
        }

        private static long ToMB(long bytes)
        {
            return bytes < 0 ? -1 : bytes / 1048576L;
        }

        private static string FormatBytes(long bytes)
        {
            return bytes < 0
                ? "Unavailable"
                : (bytes / 1073741824.0).ToString("F2", CultureInfo.InvariantCulture) + " GiB";
        }

        private string FormatSample(Sample sample)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "RAM | Working set: {0} MB | Private: {1} MB | Managed: {2} MB | Entities: {3} | Players: {4}",
                ToMB(sample.WorkingSet), ToMB(sample.PrivateMemory), ToMB(sample.ManagedMemory),
                sample.Entities < 0 ? "n/a" : sample.Entities.ToString(), sample.Players);
        }

        private void SendStatus(BasePlayer player)
        {
            if (history.Count == 0)
                TakeSample();

            if (history.Count == 0)
            {
                Reply(player, "No memory samples available.");
                return;
            }

            Sample sample = history.Last();
            Reply(player, FormatSample(sample));
            Reply(player, "GC collections Gen0/1/2: " +
                GC.CollectionCount(0) + "/" + GC.CollectionCount(1) + "/" + GC.CollectionCount(2));
            Reply(player, "Samples retained: " + history.Count);
            Reply(player, "Managed-memory trend: " + GetLeakTrend());
        }

        private void SendContainer(BasePlayer player)
        {
            ContainerStats stats = GetContainerStats();
            if (!stats.Available)
            {
                Reply(player, "Cgroup v2 unavailable or inaccessible. Process statistics remain available.");
                return;
            }

            Reply(player, "========== CONTAINER MEMORY ==========");
            Reply(player, "RAM usage: " + FormatBytes(stats.Memory));
            Reply(player, "RAM limit: " + FormatBytes(stats.MemoryLimit));

            if (stats.MemoryLimit > 0)
            {
                long available = Math.Max(0, stats.MemoryLimit - stats.Memory);
                double percent = (double)stats.Memory / stats.MemoryLimit * 100.0;
                Reply(player, "RAM available to limit: " + FormatBytes(available));
                Reply(player, "RAM usage: " + percent.ToString("F2", CultureInfo.InvariantCulture) + "%");
            }

            Reply(player, "Swap usage: " + FormatBytes(stats.Swap));
            Reply(player, "Swap limit: " + FormatBytes(stats.SwapLimit));
            Reply(player, "Anonymous memory: " + FormatBytes(stats.Anon));
            Reply(player, "File cache: " + FormatBytes(stats.File));
            Reply(player, "Kernel memory: " + FormatBytes(stats.Kernel));
            Reply(player, "Memory pressure some avg10: " + FormatPressure(stats.PressureSome));
            Reply(player, "Memory pressure full avg10: " + FormatPressure(stats.PressureFull));
            Reply(player, "OOM events: " + stats.Oom);
            Reply(player, "OOM kills: " + stats.OomKills);
        }

        private static string FormatPressure(float value)
        {
            return value < 0
                ? "Unavailable"
                : value.ToString("F2", CultureInfo.InvariantCulture) + "%";
        }

        private void SendEntityReport(BasePlayer player)
        {
            int count = GetEntityCount();
            Reply(player, "Current network entities: " +
                (count < 0 ? "Unavailable" : count.ToString()));
            Reply(player, "This version monitors entity totals only. It never deletes Rust entities.");
        }

        private string GetLeakTrend()
        {
            if (history.Count < config.LeakSamples)
                return "Insufficient samples";

            Sample[] samples = history.ToArray();
            Sample first = samples[samples.Length - config.LeakSamples];
            Sample last = samples[samples.Length - 1];

            if (first.ManagedMemory <= 0)
                return "Unavailable";

            double growth = ((double)(last.ManagedMemory - first.ManagedMemory) /
                first.ManagedMemory) * 100.0;

            return growth.ToString("F2", CultureInfo.InvariantCulture) +
                "% managed-memory change over recent samples (not proof of a leak)";
        }

        private bool HasLeakTrend()
        {
            if (!config.EnableLeakDetection || history.Count < config.LeakSamples)
                return false;

            Sample[] samples = history.ToArray();
            Sample first = samples[samples.Length - config.LeakSamples];
            Sample last = samples[samples.Length - 1];

            if (first.ManagedMemory <= 0)
                return false;

            double growth = ((double)(last.ManagedMemory - first.ManagedMemory) /
                first.ManagedMemory) * 100.0;

            return growth >= config.LeakGrowthPercent;
        }

        private void CheckAlerts(ContainerStats stats)
        {
            if (!config.EnableMemoryAlerts)
                return;

            bool warning = false;

            if (stats.Available && stats.MemoryLimit > 0)
            {
                double usage = (double)stats.Memory / stats.MemoryLimit * 100.0;
                if (usage >= config.MemoryWarningPercent)
                    warning = true;
            }

            if (stats.Swap >= 0 && stats.SwapLimit > 0)
            {
                double usage = (double)stats.Swap / stats.SwapLimit * 100.0;
                if (usage >= config.SwapWarningPercent)
                    warning = true;
            }

            if (HasLeakTrend())
                warning = true;

            if (!warning ||
                (DateTime.UtcNow - lastAlert).TotalMinutes < config.AlertCooldownMinutes)
                return;

            lastAlert = DateTime.UtcNow;
            PrintWarning("Memory warning condition detected. Run ram.container for details.");
        }

        private void RunGC(BasePlayer player)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            long before = GC.GetTotalMemory(false);

            try
            {
                GC.Collect(0, GCCollectionMode.Optimized, false, false);
            }
            catch (Exception ex)
            {
                Reply(player, "Generation 0 GC failed: " + ex.Message);
                return;
            }

            stopwatch.Stop();
            long after = GC.GetTotalMemory(false);

            Reply(player, "Generation 0 GC requested.");
            Reply(player, "Duration: " + stopwatch.ElapsedMilliseconds + " ms");
            Reply(player, "Managed memory before: " + ToMB(before) + " MB");
            Reply(player, "Managed memory after: " + ToMB(after) + " MB");
            Reply(player, "Managed-memory difference: " + (ToMB(before) - ToMB(after)) + " MB");
            Reply(player, "This does not guarantee that process or container RAM decreases.");
        }

        private void RunMaintenance(BasePlayer player)
        {
            TakeSample();
            RunGC(player);
        }

        private void AutomaticMaintenance()
        {
            if (unloading || !config.EnableAutomaticGC)
                return;

            if (GC.GetTotalMemory(false) < config.AutomaticGCThresholdMB * 1048576L)
                return;

            if (config.AllowAutomaticFullGC)
            {
                if ((DateTime.UtcNow - lastFullGc).TotalMinutes < config.FullGCCooldownMinutes)
                    return;

                Stopwatch stopwatch = Stopwatch.StartNew();
                try
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, true, true);
                    lastFullGc = DateTime.UtcNow;
                    stopwatch.Stop();
                    Puts("Opt-in full GC completed in " + stopwatch.ElapsedMilliseconds + " ms.");
                }
                catch (Exception ex)
                {
                    PrintWarning("Full GC failed: " + ex.Message);
                }
            }
            else
            {
                try
                {
                    GC.Collect(0, GCCollectionMode.Optimized, false, false);
                    Puts("Automatic Generation 0 GC requested.");
                }
                catch (Exception ex)
                {
                    PrintWarning("Automatic Generation 0 GC failed: " + ex.Message);
                }
            }
        }

        private void Reply(BasePlayer player, string message)
        {
            if (player != null && player.IsConnected)
                SendReply(player, message);
            else
                Puts(message);
        }
    }
}
