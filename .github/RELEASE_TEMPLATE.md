# Release Template — BS Lab Tool PRO

Copy the block below into a new GitHub Release body and fill in the placeholders.
Keep the section order; users scan for **Install** first and **Known issues** last.

---

## Release notes template

```markdown
# BS Lab Tool PRO vX.Y.Z

**Release date:** YYYY-MM-DD
**Installer:** `BSLab_Tool_PRO_vX.Y.Z_Setup.exe` (Windows 10/11 x64, ~XXX MB)
**SHA256:** `<hash from SHA256SUMS.txt>`

---

## What's new

### <Headline feature>

<2-4 sentences. Say what the user can now do that they could not before.
Prefer concrete numbers over adjectives.>

- <bullet>
- <bullet>

### Improvements

- <bullet>

### Fixes

- <What was broken> → <what happens now>. Reference the defect, not just the patch.

---

## Install

1. Download `BSLab_Tool_PRO_vX.Y.Z_Setup.exe`.
2. Verify the SHA256 (see below).
3. Run the installer as Administrator. Windows SmartScreen may warn on first run —
   click **More info → Run anyway** only if your hash matches.
4. Launch **BS Lab Tool PRO** and confirm the version badge reads `vX.Y.Z`.

**Upgrading from v2.6.x:** run the new installer over the existing install. Your
settings, profiles and workspace data are preserved.

---

## Verify the download

```powershell
Get-FileHash .\BSLab_Tool_PRO_vX.Y.Z_Setup.exe -Algorithm SHA256
```

Compare against the `SHA256SUMS.txt` asset attached to this release. If it differs,
do not run the installer.

---

## Compatibility

| Component | Supported |
|---|---|
| Windows | 10 (1909+) and 11, x64 only |
| .NET | 8.0 Desktop Runtime (bundled check on launch) |
| Chipsets | Unisoc, MediaTek, Qualcomm, Samsung |
| Temp Root | Android devices with USB debugging, ADB only |

---

## Known issues

- <issue> — <workaround, or "fix targeted for vX.Y.Z+1">
- Driver packages ship unsigned; see [docs/DRIVER_SETUP.md](../blob/main/docs/DRIVER_SETUP.md).

---

## Documentation

- [Driver Setup](../blob/main/docs/DRIVER_SETUP.md)
- [Supported Devices](../blob/main/docs/SUPPORTED_DEVICES.md)
- [Temp Root Guide](../blob/main/docs/TEMP_ROOT_GUIDE.md)
- [Troubleshooting](../blob/main/docs/TROUBLESHOOTING.md)
- [Changelog](../blob/main/CHANGELOG.md)

---

**Full changelog:** [CHANGELOG.md](../blob/main/CHANGELOG.md)
```

---

## Release checklist

Work top to bottom. Do not skip a line; each one has caught a bad release before.

### Before building

- [ ] Every version stamp updated and consistent:
      `BSLabTool.UI.csproj`, `version.json`, `installer/BSLab_Setup_v<X.Y.Z>.iss`,
      `MainWindow.xaml` (badge + footer), `README.md`, `CHANGELOG.md`
- [ ] `CHANGELOG.md` has a section for this version
- [ ] `docs/` updated for any changed behaviour
- [ ] `dotnet build` — 0 warnings, 0 errors
- [ ] `dotnet test` — 0 failures
- [ ] `dotnet run --project tools/ModuleStatusGen -- --check` — clean

### Build

- [ ] `.\scripts\build_release.ps1 -Version X.Y.Z` completes with all gates PASS
- [ ] Installer exists in `installer_output\`
- [ ] `SHA256SUMS.txt` written

### Verify the artifact

- [ ] Install on a clean Windows VM
- [ ] Version badge in the app reads `vX.Y.Z`
- [ ] App launches without a missing-DLL or XAML error
- [ ] Temp Root tab opens; **Check Device** reports a real device or the honest
      no-device message
- [ ] Auto-updater reports the *new* version as current, not UP TO DATE against
      an old one
- [ ] Uninstall removes the app cleanly

### Publish

- [ ] Tag: `git tag vX.Y.Z && git push origin vX.Y.Z`
- [ ] Create the GitHub release from the tag
- [ ] Attach: installer, `SHA256SUMS.txt`, portable zip (if built)
- [ ] Paste the release notes from the template above
- [ ] Set `"unpublished": false` in `version.json`, then commit and push
- [ ] Confirm the auto-updater on an old build detects `vX.Y.Z`

### After

- [ ] Announce in the support channel
- [ ] Watch the issue tracker for 48 hours
- [ ] If a regression appears: mark the release `unpublished: true` in
      `version.json` and push — this stops new updater downloads immediately

---

## Versioning policy

`MAJOR.MINOR.PATCH`, compared semantically by the auto-updater.

| Change | Bump |
|---|---|
| New chipset, new module, breaking workflow change | **MAJOR** |
| New feature (Temp Root, new loader catalog, new tab) | **MINOR** |
| Bug fix, documentation, driver refresh | **PATCH** |

The updater treats a local version *higher* than the published one as
`AheadOfPublished` and will not offer a downgrade. That is intentional, but it
means a mistaken over-bump cannot be undone by publishing a lower version — it
must be superseded by a higher one.
