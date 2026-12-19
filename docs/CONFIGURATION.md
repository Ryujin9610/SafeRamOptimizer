# Configuration reference — v2.0.0

Oxide generates `oxide/config/SafeRamOptimizer.json` on load. The [example configuration](../SafeRamOptimizer.example.json) contains the defaults from the original source.

## Monitoring

| Key | Default | Description |
| --- | --- | --- |
| `MonitoringIntervalSeconds` | 300 | Sample interval (60–86400 seconds) |
| `HistorySamples` | 72 | Maximum retained samples (6–500); history is not persisted |
| `EnableCgroupMonitoring` | true | Read Linux cgroup v2 files |
| `CgroupPath` | `/sys/fs/cgroup` | Directory containing the intended cgroup's memory files |
| `EnableEntityMonitoring` | true | Include network entity counts |
| `LogSamples` | true | Log periodic sample summaries |

## Warnings and trends

| Key | Default | Description |
| --- | --- | --- |
| `EnableMemoryAlerts` | true | Enable console warnings |
| `MemoryWarningPercent` | 85 | RAM warning against a readable finite cgroup limit (10–99%) |
| `SwapWarningPercent` | 80 | Swap warning against a readable finite swap limit (10–99%) |
| `AlertCooldownMinutes` | 30 | Minimum interval between warnings (5–1440 minutes) |
| `EnableLeakDetection` | true | Enable growth-based warnings |
| `LeakSamples` | 6 | Endpoint comparison window (3–HistorySamples) |
| `LeakGrowthPercent` | 20 | Managed-memory growth percentage that triggers a warning |

Default periodic sampling gives a roughly 25-minute span across six consecutive samples. The window can change if manual maintenance adds samples. This is a growth heuristic, not proof of a memory leak.

## Optional maintenance

| Key | Default | Description |
| --- | --- | --- |
| `EnableAutomaticGC` | false | Enable periodic GC requests |
| `MaintenanceIntervalMinutes` | 60 | Automatic maintenance interval (10–10080 minutes) |
| `AutomaticGCThresholdMB` | 1024 | Minimum managed memory in MiB for automatic GC (at least 128) |
| `AllowAutomaticFullGC` | false | Opt in to blocking full GC during automatic maintenance |
| `FullGCCooldownMinutes` | 60 | Minimum interval between automatic full collections (10–1440 minutes) |

Keep both automatic GC settings false for baseline monitoring. Manual GC is independent of these settings and can cause a hitch. Even a generation-0 request may trigger more collection work depending on the runtime. No file or entity cleanup is performed.

## Reading the reports

- The process report uses MiB (although v2.0.0 prints MB); container byte values are shown in GiB.
- Container percentage uses memory.current / memory.max when the limit is finite. Docker's CLI may exclude inactive file cache from its memory display, so numbers can differ.
- Headroom is the difference to the cgroup limit, not a guarantee of available host RAM.
- Allocated swap does not prove active swapping. PSI averages reflect recent memory stalls.
- OOM counters are cumulative; zero reported counters are meaningful only when the relevant files and keys are available.
- On Linux, `max` means no explicit cgroup limit for that resource. The v2.0.0 display says **Unavailable** in that case.
