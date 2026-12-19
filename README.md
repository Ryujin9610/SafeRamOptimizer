# SafeRamOptimizer

Conservative RAM monitoring and optional garbage collection for Rust dedicated servers running Oxide/uMod, with Linux cgroup v2 diagnostics for Docker and Pterodactyl.

Current version: **2.0.0**

**Warning:** This project was made with AI assistance. Review and verify the code before use.

## Features

- Periodic process working-set, private-memory and managed-memory measurements.
- Container RAM usage, limit, headroom, swap, anonymous memory, file cache and kernel memory.
- Linux memory pressure (PSI avg10), OOM and OOM-kill counters.
- Bounded in-memory sample history and managed-memory growth warnings.
- Current network entity and active player counts.
- Manual GC with duration and managed-memory measurements; optional scheduled GC.
- Permission-protected player commands and console-only memory warnings.

The plugin does not destroy entities, clear another plugin's caches or change host memory settings. Its primary purpose is measurement and diagnosis; it does not guarantee a reduction in RAM usage.

## Installation

1. Download [SafeRamOptimizer.cs](SafeRamOptimizer.cs) from this repository (use the **Raw** file).
2. Back up any existing plugin and configuration before upgrading.
3. Upload the source to `oxide/plugins/SafeRamOptimizer.cs`. Oxide compiles the source when loading it; there is no separate DLL to install.
4. Check the server console for compilation and initialization messages. If necessary, run `oxide.reload SafeRamOptimizer`.
5. Run `ram.info`, `ram.container` and `ram.report` individually in the server console.

The configuration is generated at `oxide/config/SafeRamOptimizer.json`. See [the configuration guide](docs/CONFIGURATION.md) and [example JSON](SafeRamOptimizer.example.json). Back up the configuration before editing, then reload the plugin.

## Commands

| In-game | Console/RCON | Purpose |
| --- | --- | --- |
| `/ram` | — | Alias for in-game memory status |
| `/ram.info` | `ram.info` | Last recorded process sample, GC counts and managed-memory trend |
| `/ram.container` | `ram.container` | Fresh cgroup v2 RAM and swap diagnostics |
| `/ram.report` | `ram.report` | Current network entity count |
| `/ram.optimize` | `ram.optimize` | Record a sample, then request GC |
| `/ram.gc` | `ram.gc` | Request generation-0 GC and report duration and managed-memory difference |

## Permissions

| Permission | Access |
| --- | --- |
| `saferamoptimizer.use` | Information, container and entity reports |
| `saferamoptimizer.optimize` | Manual GC and optimization |
| `saferamoptimizer.admin` | All plugin commands |

Rust administrators bypass these permission checks. Server console and RCON commands without a player context are allowed.

Example (run individually):

```text
oxide.grant group admin saferamoptimizer.use
oxide.grant group admin saferamoptimizer.optimize
```

## Safety and compatibility

- Automatic GC and automatic full GC are disabled by default. Manual GC can still stall the game server: the runtime may collect more than the requested generation. Test during a quiet period.
- A managed-memory change after GC is not a measurement of RAM returned to the operating system. Process statistics, managed allocations and cgroup statistics overlap and must not be added together.
- Cgroup readings require readable cgroup v2 files for the intended container. Ordinary process monitoring remains available when cgroup data is unavailable.
- The original v2.0.0 source was loaded and its monitoring commands tested on two Rust/Oxide servers running in Pterodactyl. Compatibility with every Rust/Oxide build or Docker configuration has not been established.
- The source is intentionally unchanged from the tested v2.0.0 build.

## Known limitations

- An unlimited cgroup memory or swap limit (`max`) is displayed as **Unavailable**, indistinguishable from an unreadable limit.
- Missing keys in `memory.stat` or `memory.events` are displayed as zero; verify results directly if those files are inaccessible.
- `ram.info` displays the latest stored sample, not necessarily a live observation. `ram.container` reads current values.
- The growth check compares the endpoints of a sample window; a positive result is not proof of a leak. It cannot attribute memory usage to an individual plugin or distinguish all native and managed allocations.
- Entity reporting counts entities only; there is no prefab breakdown or deletion.
- Samples are retained only in memory and reset on unload/restart. The optimization command does not clean other plugins' caches.
- Alert logic covers configured RAM/swap percentages and managed growth; it does not independently alert on PSI or increments in cgroup event counters.

See [CHANGELOG.md](CHANGELOG.md) for version history.

## License

This project is licensed under the [MIT License](LICENSE).
