# Notice

Notchly is a Windows 11 port of **vorssaint-utils**,
<https://github.com/vorssaint/vorssaint-utils>, Copyright (C) 2026 Vorssaint,
licensed under the GNU General Public License v3.0 or later.

Large parts of the pure logic in `src/Notchly.Core` are translations of the
upstream Swift sources. The file headers name the upstream file each one came
from. This port is therefore a derivative work and is distributed under the
same license, GPL-3.0-or-later (see `LICENSE`).

The Vorssaint name, logo, icon and visual identity are **not** covered by the
GPL (see upstream `TRADEMARKS.md`). This port uses its own name, icon and the
Windows 11 Fluent look, does not claim to be official, and never uses the
upstream update feed.

## Agent logos

The AI agents page draws the Claude, OpenAI, Cursor, GitHub Copilot and OpenCode marks as vector paths from the Simple Icons set (CC0). The marks are trademarks of their owners and appear only to identify each agent.

## Elevated helper

The optional helper service (`src/Notchly.Helper`) links **LibreHardwareMonitor** (`LibreHardwareMonitorLib`),
<https://github.com/LibreHardwareMonitor/LibreHardwareMonitor>, licensed under the Mozilla Public License 2.0, unmodified, to read
temperatures, fan speeds and power. It talks to the CPU through the **PawnIO** driver, <https://pawnio.eu>, which the user installs
separately; Notchly neither bundles nor removes it. Per-process network use is read through Microsoft's **TraceEvent** library
(`Microsoft.Diagnostics.Tracing.TraceEvent`, MIT license).

Fan control on HP OMEN laptops uses the BIOS WMI commands documented by the behaviour of the Linux kernel's `hp-wmi` driver
(GPL-2.0-or-later) and of **OmenMon** (<https://github.com/OmenMon/OmenMon>, GPL-3.0). Notchly implements them itself and
copies no code from either.
