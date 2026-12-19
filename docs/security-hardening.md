# Security hardening — implementation and evidence status

This document records the controls implemented in the `security/store-hardening` branch and separates source-level controls from behaviours that still require a real Windows test machine. It is not a claim that Microsoft Store certification requirements are already satisfied.

## Implemented in source

### Supported runtime baseline
- Application, service, libraries, smoke project and test projects target .NET 10 / .NET 10 for Windows.
- Microsoft.Extensions and ProtectedData package references are pinned to 10.0.16.
- The CI and publish script require the .NET 10 SDK.
- This replaces the .NET 8 baseline, whose support period ended in November 2026.

### GUI-to-service trust boundary
- Packaged service mode accepts only the exact `VpnClient.App\\VpnClient.App.exe` image path.
- Packaged mode also checks the connecting process Package Family Name against the package identity read from the running service itself; no publisher-derived PFN constant is hard-coded.
- Both GUI and service fail closed if their executable is under `WindowsApps` but Windows does not provide a Package Family Name.
- A development service can pin the expected GUI image using `KIMKIM_IPC_ALLOWED_DIR`; this variable is ignored for a packaged service.
- The DNS validator requires a fully qualified name and rejects local/reserved suffixes such as `.localhost`, `.local`, `.internal`, `.lan`, `.home`, `.test`, `.invalid` and `.example`.
- The GUI authenticates the pipe server before sending any command or credentials: it checks the server PID, exact service executable path, and (in packaged mode) matching Package Family Name. A local process that squats on the well-known pipe name is rejected.
- Development clients can pin the expected service executable with `KIMKIM_IPC_EXPECTED_SERVER_IMAGE`; this override is ignored by packaged clients.
- Development mode can use `KIMKIM_IPC_ALLOWED_DIR`; this explicitly disables the package-family check and is not the Store trust path.
- The pipe ACL is narrower than `Authenticated Users`: SYSTEM and interactive users are granted access, then the process/package checks are applied.
- Only known IPC commands are accepted. Request IDs and command tokens are length/control-character checked; active duplicate request IDs are rejected.
- At most four IPC requests are executed concurrently in one session.
- IPC frames are limited to 256 KiB; malformed JSON, null envelopes, unknown commands, duplicate active request IDs, and over-sized frames reject only that client session. The service recreates the pipe and remains running for the next legitimate client.

### Untrusted catalog input and source identity
- The user-facing privacy notice identifies `v2nodes.com` as the server-list provider and distinguishes it from the independent operators of individual VPN nodes.
- The HTML key-discovery response is limited to 1 MiB. The subscription HTTP body is streamed with an 8 MiB hard ceiling even when Content-Length is absent.
- Subscription decoding rejects invalid UTF-8, raw/decoded text above 8 MiB, more than 10,000 links, or any single link above 16 KiB. No partial catalogue is committed when these limits are exceeded.
- The catalogue source is retrieved over HTTPS from the fixed `www.v2nodes.com` endpoints. The server-provided subscription is not cryptographically signed by the source; client-side hash references detect local configuration/reference mismatch, not a forged upstream catalogue.

### Privileged connection request validation
- Before a pushed configuration is retained or passed to the VPN connection manager, the service validates the protocol, transport, security enum values, required credential fields, field lengths, control characters, ports, country, and server metadata.
- The configuration reference is recomputed from the normalized configuration using SHA-256 and must match both the server reference and identifier.
- The server host and port must match the configuration host and port.
- Literal loopback/private/link-local/multicast/documentation/reserved IP endpoints and obvious local DNS names are rejected. IPv6 endpoints must be in the IANA 2000::/3 global-unicast range; special-purpose blocks are rejected conservatively (including the entire IETF protocol-assignment range 2001::/23, deprecated 6to4 and the 3fff::/20 documentation range). The well-known 64:ff9b::/96 NAT64 prefix is accepted only when its embedded IPv4 endpoint is itself public.
- Before a privileged connection, the service resolves every DNS name and rejects the whole answer set if any A/AAAA address is private, local, link-local, multicast, documentation, or reserved. It pins the selected public IP into the sing-box configuration, preferring IPv4 where available and using IPv6 for IPv6-only nodes. When a catalog link omits TLS SNI or a WebSocket Host header, the original DNS host is supplied as the default before pinning; explicit SNI/Reality/Host values are retained. sing-box therefore does not perform a second DNS lookup for the endpoint after validation.
- The privileged service no longer honours `KIMKIM_ENGINE_BIN`; it launches the sing-box executable shipped beside the service in the MSIX package.
- The service-side pushed configuration cache is bounded to eight entries, retained across IPC disconnects for autonomous recovery, and cleared after an explicit user Disconnect or orderly service shutdown.
- The sing-box engine and its validation subprocess are assigned to Windows Job Objects configured with `KILL_ON_JOB_CLOSE`, so Windows terminates them when the controlling service exits or crashes.
- At service startup, stale `config.json` and atomic-write temporary configuration files are removed from the SYSTEM/Administrators-only runtime directory; startup fails closed if they cannot be removed.

### Child-process lifecycle
- The sing-box validation subprocess drains stdout and stderr concurrently.
- On timeout or cancellation the validation process tree is terminated and awaited before returning.
- Tunnel verification logs only whether direct/exit IP values were available and whether they differed; it never writes the user's public IP address values to the service log.

### User privacy disclosure
- The Home page shows a concise English/Spanish third-party server warning before Connect/Quick Connect. Settings → About contains the longer disclosure about independent server operators, connection metadata they may observe, and independent connectivity/public-IP checks. It states that KimKim does not operate or audit those servers or guarantee their retention/privacy practices.

### External network requests and user privacy

The current source code initiates the following outbound requests:

- Catalog discovery and server subscriptions: `https://www.v2nodes.com/` and `https://www.v2nodes.com/subscriptions/country/{cc}/?key=...`. The catalogue provider can observe the public IP used to retrieve the catalogue and request timestamps.
- Baseline public exit-IP capture before connecting: `https://api.ipify.org`.
- Connectivity probes during tunnel verification/monitoring: `https://www.gstatic.com/generate_204`, `https://cp.cloudflare.com/generate_204`, `http://www.msftconnecttest.com/connecttest.txt`, and `http://204.79.197.200/`.
- Exit-IP verification after connection: `https://api.ipify.org`, `https://icanhazip.com`, and `https://ipinfo.io/ip`.

These services are operated independently from KimKim. They can observe the source IP of each request and its timing; the connectivity probes additionally reveal that the client is checking reachability. Some probes are plain HTTP by design (connectivity-only endpoints); they do not carry VPN credentials, but their request metadata is observable. The in-app warning communicates these categories without exposing internal provider names in the UI. Re-check this list whenever the probing or catalog code changes.



### Repository hygiene

Generated .NET `bin/` and `obj/` directories were removed from the PR branch (including old .NET 8 binaries, PDBs, and NuGet-generated metadata). The root `.gitignore` now excludes generated build/test/package outputs while explicitly preserving the source-controlled Wintun runtime binaries under `spike/wintun/wintun/bin/`. This reduces stale build material in code review and makes CI build from clean source only.

## GitHub Actions controls

The `.github/workflows/security-hardening.yml` workflow adds:
- Windows .NET 10 Release build and all four existing test suites, including regressions for DNS pinning/SNI fallback, malformed IPC session recovery, and redaction of public IP values from logs;
- download and verify the official sing-box 1.14.10 Windows x64 release archive by its pinned upstream SHA-256, extract and compare the bundled executable byte-for-byte, and perform the same archive-to-bundle check for Wintun 0.14.1; the workflow also verifies Wintun's Authenticode signature and WireGuard LLC signer, then uploads a provenance report artifact;
- NuGet vulnerability audit including transitive dependencies;
- CodeQL analysis for C# and GitHub Actions.

Dependabot is configured for weekly NuGet and GitHub Actions updates. GitHub's Dependency Review action is not enabled because the repository's Dependency Graph is currently disabled; the NuGet audit is retained as the active dependency vulnerability gate.

These checks are code and dependency checks. They do not prove driver installation, TUN routing, firewall behaviour, Windows service account privileges, or MSIX uninstall cleanup.



### Engine maintenance note

The bundled engine is pinned to stable 1.14.10. The updater verifies the official release asset digest, the downloaded archive, the executable runtime version and the extracted binary hash before proposing a change. The Windows security workflow runs the real sing-box integration tests against the bundled engine. Rerun the configuration, TUN and Windows VM regression suite before adopting a newer stable release.

## Outstanding items — require Windows VM evidence

1. **Least privilege / service account:** test the same end-to-end TUN scenario under LocalService and NetworkService, recording the effective token privileges and exact failure/success points. Keep LocalSystem only if the tests demonstrate why a lower-privileged service account cannot perform the required operations.
2. **sing-box privilege containment:** the current packaged service still launches sing-box as the service account. Moving only the service to a lower-privileged account does not automatically make the engine less privileged. A separate narrow privileged operation boundary may be needed if the engine requires elevated route/adapter operations.
3. **Driver provenance and tamper evidence:** the Actions workflow verifies both bundled native files against their official upstream archives (sing-box 1.14.10 Windows x64 release archive SHA-256 `D7511909646E200C4E37CA518755D9C111D890EB41DB7314E88C92C5F8005A77`; Wintun 0.14.1 archive SHA-256 `07C256185D6EE3652E09FA55C0B673E2624B565E02C4B9091C79CA7D2F24EF51`). It then checks the bundled sing-box executable, its `libcronet.dll` runtime dependency and the Wintun DLL against their extracted upstream files. The current runner report confirmed Wintun DLL SHA-256 `E5DA8447DC2C320EDC0FC52FA01885C103DE8C118481F683643CACC3220DAFCE`, version 0.14.1, Authenticode status `Valid`, signer WireGuard LLC; sing-box SHA-256 is `60B7336156E510111D69EBE58A82D3CEF4F96450EE1C4AA65927BD2C4BF4F663`, version 1.14.10, and unsigned; `libcronet.dll` SHA-256 is `605AF9EFEB8DAEAB3926F6C3F34E0F075EDF31645E2952BE2E2A5DCA13A97FC2` from the same verified sing-box archive. The sing-box check is a pinned archive/binary digest, not a publisher signature. Keep the provenance artifact with each release. The publish SHA256SUMS file remains a build-output inventory and is not, on its own, source authenticity proof.
4. **TUN and route cleanup:** Job Object containment prevents the engine from outliving its service, but it does not prove that sing-box/Wintun restores every interface, driver, DNS setting, or route after abrupt termination. Collect before/after evidence for adapter inventory, driver package inventory, IPv4/IPv6 routes, DNS, interface metrics, and firewall rules after normal disconnect, forced sing-box termination, service crash, reboot, MSIX update, and MSIX uninstall. The application currently relies on sing-box/Wintun cleanup and does not provide an independent audit proving every OS state was restored.
5. **DNS-resolved endpoints:** service-side DNS validation and address pinning are now implemented. The service rejects a DNS answer set containing any non-public address and passes a literal public IP to sing-box, preventing a second lookup by the engine after validation. DNS answers are not cryptographically authenticated with DNSSEC or a separately trusted resolver, so an attacker able to influence the resolver could still substitute a different globally routable address. Preserve tests for public A/AAAA, mixed/public-private, all-private, empty and IPv6-only answers, and prove that the configured server IP equals the validated address.
6. **Packaged identity:** install the actual Store-signed package and confirm Windows returns the same Package Family Name for both GUI and service; both sides now read identity from the running process and fail closed if an executable under WindowsApps has no package identity.
7. **Service failure recovery and lifecycle:** record SCM recovery configuration and prove automatic startup, upgrade, stop, and uninstall behaviour on clean Windows 10 and Windows 11 machines.
8. **Catalog authenticity:** the upstream HTTPS catalogue does not provide a signature that this client verifies. HTTPS protects the transport to the source; it is not an end-to-end cryptographic signature over each catalogue response or each node. A signed catalogue would require support from the catalogue publisher or a separately trusted signing process.

## Required test report for Microsoft

For every clean-VM run, save:
- OS edition/build and package version/hash;
- service account and `whoami /all` output;
- service startup/stop and recovery event logs;
- Wintun adapter/driver inventory before install, while connected, after disconnect, after forced termination, and after uninstall;
- IPv4/IPv6 route and DNS snapshots at the same points;
- IPC negative-test results (wrong image path, wrong package family, service pipe squatting, unknown command, duplicate request ID, malformed frame, oversized frame, forged configuration reference, altered endpoint, private literal endpoint);
- DNS-pinning test results for public A/AAAA answers, mixed public/private answers, all-private answers, empty answers, IPv6-only nodes, and preserved TLS SNI;
- sing-box/Wintun versions, official release URLs, signature verification output, and expected/actual SHA-256 values; attach the Actions `third-party-binary-provenance` artifact.

Do not state that LocalSystem is technically indispensable, that all routes are always restored, or that upstream server configurations are cryptographically signed until the relevant test/evidence exists.


## Automated Windows VM validation

`.github/workflows/windows-vm-validation.yml` builds a signed development MSIX on a clean
GitHub-hosted Windows runner and attempts a real AppX deployment. The validation
script records package identity, service registration/account, start/stop lifecycle, and
before/after snapshots of adapters, Wintun-related PnP drivers, IPv4/IPv6 routes, and DNS.
It removes the package and the temporary development certificate from both LocalMachine Root and Trusted People stores in its cleanup path; the root trust is limited to the disposable hosted runner.
The workflow uploads a diagnostic artifact on success or failure, including AppX deployment
events, service details, driver-store inventory, network state, transcript, and a JSON report.

A deployment rejection caused by restricted packaged-service capabilities is a meaningful
test failure, not a reason to bypass the platform policy. Inspect the AppX deployment activity
and event log from the artifact. Do not remove `packagedServices` or `localSystemServices`,
or weaken the service account, merely to make this runner test pass.

This hosted runner can validate package deployment and SCM lifecycle when Windows permits
the operation. It does not establish an end-to-end VPN tunnel, Wintun data-plane operation,
DNS leak resistance, route cleanup after forced termination/reboot, LocalService/NetworkService
equivalence, or Windows 10 behaviour. Those remain separate tests on a dedicated Windows 10/11
VM with a supported interactive network environment. The development-signed package test
also does not substitute for installing the Store-signed package or obtaining Store approval
for restricted capabilities.


### Recorded Windows VM result — 2026-12-19

The main-branch run [`50438428850`](https://github.com/zajacluka1/KimKim-VPN/actions/runs/50438428850) completed successfully on a clean GitHub-hosted Windows Server 2025 runner (build 26100). Its uploaded `kimkim-windows-vm-validation-28` artifact contains the signed development MSIX, transcript, diagnostics, and `report.json`.

The report records:
- MSIX signature verification and package installation: **passed**.
- Package identity: `KimKimVPN_ba57q03m374ce`, status `Ok`.
- Packaged service registration: `KimKimVpnService`, automatic startup, running after install, service account `LocalSystem`.
- Explicit service start/stop lifecycle: **passed**.
- Package removal and temporary development-certificate cleanup: **passed**.
- No validation errors. Adapter inventory (8), IPv4 routes (18), IPv6 routes (8), and DNS entries (6) were identical in the before/after snapshots; no Wintun PnP driver was present before or after this install-only test.
- Installed package SHA-256: `6ECDBD7BD0B680B660B69987D44A6D60F9285CE6FB0546C60DE45D9179CB2756`.

The same run's package contains the exact pinned sing-box 1.14.10 executable, `libcronet.dll`, and Wintun DLL hashes recorded above in both the service and app payloads. The separate `security-hardening` run [`50438428872`](https://github.com/zajacluka1/KimKim-VPN/actions/runs/50438428872) completed successfully, including CodeQL, build, all test projects, NuGet audit, and the third-party binary provenance report.

**Scope limitation:** this is a development-certificate package install/service lifecycle test on Windows Server 2025. It does not create a VPN connection or exercise the Wintun data plane, DNS leak protection, crash/reboot route cleanup, LocalService/NetworkService comparison, Windows 10, or the Store-signed package. It does not reverse or satisfy Microsoft's restricted-capability certification decision. Keep those items open until their dedicated tests and Store review are completed.
