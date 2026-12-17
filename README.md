# PHPatcher

Windows desktop tool (and command line for pipelines) that updates PHP on demand, in a controlled way:

- the **Composer dependencies** of a PHP project, choosing how far the versions may move, validating the result
  in an isolated copy and applying it only if every check passes;
- the **PHP installations** of the machine (php.exe from windows.php.net), choosing which ones, keeping a backup of
  the previous version or deleting it for good.

The interface is available in English and Spanish.

| Section | What it does |
|---|---|
| Dependencies | Choose the project and the level (**None**, **Patch** 0.0.X, **Minor** 0.X.0, **Major** X.0.0; Patch by default). "Review (dry run)" lists every package that would change (current -> target) and the newest versions of any level. "Update" resolves in an isolated copy, checks the level policy, installs, checks composer.json/composer.lock consistency, runs the security audit and the test suite, and only then copies composer.json and composer.lock to the project. Optional commit, push and pull request. |
| PHP installations | Finds every PHP of the machine (PATH, C:\php*, Program Files, XAMPP, WampServer, Laragon, MAMP, Scoop, Chocolatey, Laravel Herd, IIS FastCGI, IIS Express, registry) with its version, build and support status. Updates the checked ones at the chosen level with the official zip (SHA-256 checked), keeping php.ini and the extensions, or removes them. Backup by default; "no backup" deletes the old version for good (security). |
| History | Every run with its level, result, changes and who started it, with its record. |
| Settings | Language (English / Spanish). Everything else is set in `Settings\settings.json`. |

### The levels

| Level | May change | How it is enforced |
|---|---|---|
| None | nothing | `composer install` from the lock, then the validations. |
| Patch (default) | 0.0.**X** | Each locked package is resolved inside `>=current,<X.(Y+1).0`; every change is classified again afterwards and anything above patch discards the run. |
| Minor | 0.**X**.0 | Each locked package inside `>=current,<(X+1).0.0` (also below 1.0); anything above minor discards the run. |
| Major | **X**.0.0 | The constraints of the direct dependencies are raised in composer.json (`^X.Y` of the newest version) before resolving. Asks for confirmation. |

Branch versions (`dev-*`) stay frozen at Patch and Minor. **Scheduled (unattended) runs are limited to Patch**:
`--scheduled` or a schedule trigger of GitHub Actions, GitLab CI or Azure Pipelines refuses Minor and Major.

### What makes a run fail (and leaves the project untouched)

A conflict in the resolution, a change outside the level, composer.lock not matching composer.json or what was
installed, platform requirements not met, a security advisory at or above the threshold (high by default), a
failing or missing test suite (unless the operator skips it on purpose, which is recorded), or a time limit.
Composer and the tests never run in the project itself: a copy with a new empty Composer cache (or a Docker
container) is used and deleted at the end.

## Quick start

Download `PHPatcher-<version>-win-x64.zip` from the latest release, unzip it into a folder of its own and run
`PHPatcher.exe` (Windows x64). It does not need .NET installed. It is not signed yet: SmartScreen asks once
("More info" > "Run anyway"). The dependency updates need PHP and Composer (PATH, `settings.json`, or the
"Download composer.phar" button); updating PHP folders under Program Files or used by IIS needs administrator
rights.

Everything it generates is saved in subfolders next to `PHPatcher.exe`, or in `DataFolder` from `settings.json`:

```
Settings\settings.json                       language, default level, tools, thresholds, time limits
Runs\RUN_<date>_<project>_<level>\           log.txt, plan.txt, before\, candidate\, commands\, report.html/.md, summary.json
PhpUpdates\PHPUPDATE_<folder>_<date>\        log.txt, verify.txt, report.html, summary.json (also PHPREMOVE_...)
PhpBackups\PHP_<folder>_<version>_<date>.zip backup of each PHP folder before replacing or removing it
Downloads\                                   official PHP zips (SHA-256 checked)
Workspaces\                                  isolated copies while a run lasts
Tools\composer.phar                          composer.phar downloaded by PHPatcher (SHA-256 checked)
```

## Command line and pipelines

`phpatcher-cli` (Windows and Linux, one self-contained file) runs the same updates without a window:

```
phpatcher-cli deps --project <folder> --level patch --dry-run
phpatcher-cli deps --project <folder> --level minor --yes --commit branch --push --pr
phpatcher-cli deps --project <folder> --scheduled --yes            # unattended: patch at most
phpatcher-cli php list --check --level patch
phpatcher-cli php update --folder C:\php --level patch --yes [--no-backup] [--stop-processes]
phpatcher-cli php remove --folder C:\php74 --no-backup --yes
```

Exit codes: 0 OK (applied, up to date or review), 1 failed (changes discarded), 2 invalid arguments, 3 refused
by the policy, 4 cancelled. In GitHub Actions the steps are grouped in the log and the report is added to the job
summary. Ready-made templates:

- `templates/github-actions/php-dependencies.yml`: manual run with the level as a choice (patch by default) and a
  weekly scheduled run that is always patch; uploads the record as an artifact.
- `templates/windows/register-scheduled-task.ps1`: a Windows scheduled task that runs a patch update every week.

`phpatcher-cli --help` lists every option.

## Building

With the .NET 10 SDK (Windows, Linux or macOS). The integration tests need `php` and `composer` on the PATH and
are skipped without them.

```
dotnet test PHPatcher.slnx
dotnet publish src/PHPatcher.App -c Release -o publish
dotnet publish src/PHPatcher.Cli -c Release -r win-x64 -o publish
dotnet publish src/PHPatcher.Cli -c Release -r linux-x64 -o publish-linux
```

`publish/PHPatcher.exe` and `publish/phpatcher-cli.exe` are single self-contained files. To sign them (Windows
SDK):

```
signtool sign /fd SHA256 /td SHA256 /tr http://timestamp.digicert.com /sha1 <thumbprint> publish\PHPatcher.exe
```

The code is described in `docs/ARCHITECTURE.md`, the requirements and where each one is met in
`docs/REQUIREMENTS.md`, and the tests in `tests/README.md`.

## Trademarks

PHP is a trademark of The PHP Group. Windows and IIS are trademarks of Microsoft Corporation. GitHub is a
trademark of GitHub, Inc. This project is independent: it is not affiliated with, sponsored or endorsed by The
PHP Group, the Composer project, Microsoft or GitHub. The names are mentioned only to indicate compatibility.
PHP builds and composer.phar are downloaded from their official sites and are not redistributed with PHPatcher.

## Support

support@martorell.mx

## Author

Jose Martorell.

## License

Copyright (C) 2026 Jose Martorell.

PHPatcher is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
License version 3 (GPL-3.0) as published by the Free Software Foundation. It is distributed WITHOUT ANY
WARRANTY; see [LICENSE](LICENSE) for the full text. Review the plan and keep backups before updating production
systems.

## Contributing

Bug reports and ideas are welcome as issues. Code contributions are accepted only with a contributor agreement
that lets the author also offer PHPatcher under other licenses; open an issue first to discuss it.
