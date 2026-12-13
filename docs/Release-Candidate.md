# 0.1.0-rc.1 controlled pilot

The RC is a prerelease, not Stable. Use non-critical physical Lenovo systems with physical access, verified backups/recovery and authorized domain accounts. Record the exact release ZIP SHA-256, application version, BIOS, model and Windows build. Start from a clean reboot; coordinate all BIOS tools and administrators. Do not test pending writes or authentication failure by automatically retrying. Record actual results only.

## Additional acceptance coverage

| Case | Required observation |
|---|---|
| ThinkPad / explicit selection API | Selecting a computer or setting does not trigger an inventory; explicit Read and review return device-reported values. |
| ThinkCentre and ThinkStation / embedded Optional | On identified devices without the selection API, exact metadata permits eligible local/remote review; incomplete or ambiguous metadata blocks it. If the API exists but fails, no metadata downgrade is allowed. |
| Local and remote batch | Select independent eligible rows, leave one unchanged, verify displayed current/desired values, save once and read back after an independently managed reboot. |
| Alias overlap and read-only controls | Overlapping aliases and non-allowed boot/security parameters cannot be included. |
| Existing SVP | Global, local-specific and remote-specific passwords remain separate; an authorization refusal requires a new explicit operation after inspection, not retry. Do not intentionally risk lockout. |
| Write failure and interruption | Use simulator evidence for injected failure cases. On real devices, stop and inspect any uncertain state before further operations. Verify intent and outcome journals contain no passwords. |
| Directory and reporting | Verify authorized live AD/Kerberos, device identity, per-device machine-account SMB access, no cross-device writes, reporting-only SYSTEM task, offline queue recovery and profile readback. |
| Application updates | Obtain independently approved digest, verify archive reuse, full-tree verification, old-version retention, responsive new window and recovery from an unsuccessful launch. |
| Hardware/DPI | Verify layouts at actual Windows display scaling, resizing, keyboard navigation and accessibility. |

Use the original [pilot guide](Preview-Pilot.md) and version/ZIP-bound acceptance checklist for the other cases. The additional cases above supplement rather than replace it. No CI fixture proves a real firmware write, vendor flash, live domain isolation, authenticity of a report, or production readiness. Stable requires a reviewed complete evidence set for the exact release, including all new paths. Do not transfer approval from earlier versions.
