# Changelog

## 2.0.0 — Initial public source publication

- Added Linux cgroup v2 RAM, swap, memory category, PSI and OOM diagnostics.
- Added the `ram.container` command.
- Retained process and managed-memory sampling, bounded history, growth warnings, entity totals and manual GC commands.
- Added manual GC duration and before/after managed-memory reporting.
- Retained opt-in automatic GC, disabled by default.
- Memory warnings are logged to the server console rather than broadcast to players.

This publication preserves the original, previously server-tested v2.0.0 source without code changes. Documentation and an example configuration are included. Known limitations and safety considerations are listed in the README. No v2.1.0 features have been added.

## 1.0.0 — Earlier development version

- Introduced conservative memory monitoring, entity totals and optional GC.
- Used process-level memory counters before cgroup v2 integration.
