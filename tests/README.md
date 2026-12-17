# Tests

```
dotnet test PHPatcher.slnx
```

| Folder | What is tested |
|---|---|
| `Unit/VersioningTests` | Version parsing and order, classification of each change, ranges per level, the level policy for every level and kind of change (Patch never changes the second number, Minor never the first), level names, the scheduled-run limit. |
| `Unit/ComposerTests` | composer.json, composer.lock and the difference between two locks, `composer outdated` and `composer audit` JSON (with and without advisories), thresholds, restricted packages, Major constraint rewrites, violations, package names, test suite detection. |
| `Unit/PhpTests` | `releases.json` (fixture taken from windows.php.net, plus an unsafe path that must be ignored), the target of each level, support status, probe output, compiler, PE header, managers, search folders, IIS FastCGI, folder merge. |
| `Unit/SettingsAndRunsTests` | `settings.json` defaults, invalid values and partial saves, data folders, initiator from GitHub Actions / GitLab / Azure / a person / a scheduled task, run records in JSON. |
| `Unit/TranslationTests` | Every text of the code (window, CLI, logs, records) and every text chosen at run time has its Spanish entry with the same placeholders; the console table is ASCII; the version in `AppInfo` matches `Directory.Build.props`. |
| `Unit/CliTests` | Arguments, exit codes, `--yes` without a console, scheduled Major refused (exit 3), the GitHub job summary. |
| `Operations/PhpUpdaterTests` | Update of a PHP folder with fake download, check and processes: Patch with backup keeping php.ini and extensions, Minor with branch / compiler / third-party extension warnings, rollback when the new php does not start, no backup, processes in use, up to date, bad download, removal with and without backup. |
| `Integration/DependencyUpdateTests` | The whole dependency pipeline against **real Composer** with a local artifact repository (`ComposerFixture`: packages `acme/alpha`, `acme/beta`, `acme/gamma` in several versions, a 2.0.0 that breaks the project's test). Patch, Minor below 1.0, Major discarded by a failing test and Major applied, None, dry run, scheduled refusal, operator cancel, critical advisory, threshold, stale lock, missing / custom / slow test suite, repository outside the project, Git commit with trailers. |

The integration tests need `php` and `composer` on the PATH (they are skipped otherwise; as root set
`COMPOSER_ALLOW_SUPERUSER=1`). Packagist is disabled in the fixture, so they do not use the network. The window
(`PHPatcher.App`) is not covered by automated tests: it only calls Core and Operations.
