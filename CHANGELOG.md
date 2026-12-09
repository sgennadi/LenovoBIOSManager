# Changelog

## 0.1.0-preview.4

- Add bounded read-only hardware and domain pilot evidence commands.
- Add Pilot Results Dashboard, including model/BIOS grouping, duplicate detection, filters, import diagnostics, JSON export and explicit manual acceptance checklist.
- Exercise actual published CLI binaries with non-Lenovo inventory, rejected domain plan, duplicate evidence and dashboard import on Windows CI.
- Expand WPF smoke coverage to 28 window types, five safe native window types across three themes.
- No firmware write or reboot policy changes. Real Lenovo hardware, live domain Kerberos and server-side SMB verification still require a controlled pilot.

## 0.1.0-preview.3

- Add disposable native Windows CI coverage for SYSTEM task registration, execution, identity verification and cleanup.
- Exercise production SMB share creation and ACL helpers, encrypted loopback UNC reporting, conflict preservation and pending-report recovery.
- Verify effective local NTFS isolation and SMB access with two unprivileged test accounts; verify server-side client identity and encryption evidence.
- Keep firmware authorization and reboot behavior unchanged.
- Remaining pilot requirements: physical Lenovo firmware, live AD computer-account/Kerberos authentication, real OS DPI changes, and production-equivalent deployment. These tests do not make the preview production-approved.

## 0.1.0-preview.2

- Correct Task Scheduler missing-task HRESULT handling and Unicode XML submission.
- Preserve pending reports, validate device and job identity, and recover idempotently.
- Add stateful Lenovo BIOS, firmware and enterprise delivery simulators, native Windows regression tests and WPF smoke tests.

## 0.1.0-preview.1

- Initial published experimental preview.
