# Stegosaur

Stegosaur is a Windows WPF network diagnostics app built on .NET 10.

It is aimed at short, repeatable diagnostic sessions where you want a quick view of reachability, latency, hop behavior, DNS timing, HTTP responsiveness, and supporting machine context in one place.

## What it does

Stegosaur combines several lightweight probes into a single desktop workflow:

- ICMP ping metrics for the detected default gateway and/or a custom target
- MTR-style path analysis using repeated ICMP TTL probes
- Traceroute-style hop discovery for selected targets
- System DNS lookup timing
- Fresh HTTP time-to-headers timing
- Environment, Wi-Fi, and ISP context capture
- Evidence export for later review or sharing

## Why it exists

Most quick network checks answer only one question at a time: can I ping it, can I resolve it, can I load it, what does the route look like. Stegosaur puts those checks in one repeatable session and exports the results in a form that can be reviewed later or attached to an incident report.

## Current workflow

The desktop app currently supports:

- Default gateway probing
- A custom IPv4 target, with MTR-style path interpretation enabled for that target
- Optional DNS timing against a host such as `example.com`
- Optional HTTP timing against a URL such as `https://example.com/`
- Export of raw samples plus a human-readable summary

Each run currently uses a short fixed-duration sampling window of 10 pings per target with a 1 second interval and 1 second timeout.

## Measurement notes

- MTR output is based on repeated ICMP TTL probes rather than direct pings to intermediate router IPs.
- Intermediate hop loss does not automatically mean user-visible packet loss. The analyzer tries to distinguish likely control-plane ICMP rate limiting from end-to-end loss.
- DNS timing reflects the system resolver path and can include local cache effects.
- HTTP timing measures a fresh request to response headers for each sample.
- Traceroute data is supplementary and may complete slightly after the main sampling loop stops.

## Privacy and network behavior

Stegosaur performs active network probes from the local machine. Depending on which options are enabled, it may:

- Send ICMP echo requests toward the default gateway and/or custom target
- Perform system DNS resolution for the configured host
- Send a fresh HTTP request to the configured URL
- Query a public HTTPS metadata service to enrich ISP and public IP context for the exported session

The exported evidence can include machine, network, Wi-Fi, and public network metadata. Review exported artifacts before sharing them outside your environment.

## Getting started

### Requirements

- Windows
- .NET 10 SDK

### Build

```powershell
dotnet build .\Stegosaur.sln
```

### Run

```powershell
dotnet run --project .\Stegosaur.Desktop\Stegosaur.Desktop.csproj
```

### Test

```powershell
dotnet test .\Stegosaur.sln
```

## Typical usage

1. Start the desktop app.
2. Choose whether to probe the detected default gateway.
3. Optionally enable a custom IPv4 target. By default the UI starts with `8.8.8.8`.
4. Optionally enable DNS and HTTP probes.
5. Run the session.
6. Review the live cards and MTR interpretation.
7. Export the session when you want a durable record.

## Evidence export

Exports are written into a timestamped session folder, selected via the folder picker and typically rooted under `Documents\Stegosaur\Evidence`.

Artifacts currently include:

- `ping_samples.csv` and `ping_samples.json`
- `dns_samples.csv` and `dns_samples.json`
- `tcp_connect_samples.csv` and `tcp_connect_samples.json` when TCP connect probes are present
- `http_samples.csv` and `http_samples.json`
- `mtr_path_analysis.csv` when MTR results are present
- `environment.json` and `environment.txt`
- `status_breakdowns.json` and `status_breakdowns.txt`
- `summary.json` and `summary.txt`

The summary output includes high-level MTR interpretation, probe success rates, timing metrics, and captured environment context.

## Solution layout

- `Stegosaur.Core`: probe runners, metrics, analysis, reporting, and diagnostics logic
- `Stegosaur.Desktop`: WPF desktop UI and session orchestration
- `Stegosaur.Core.Tests`: focused regression tests for metrics and MTR interpretation

## Status

The solution currently targets:

- `net10.0` for `Stegosaur.Core`
- `net10.0-windows` for `Stegosaur.Desktop`

The project is licensed under the MIT License. See `LICENSE` for details.
