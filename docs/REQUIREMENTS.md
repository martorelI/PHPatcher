# Requisitos y trazabilidad

Análisis de requisitos: **Módulo de Actualización Controlada de Dependencias PHP en Builds**. Para cada requisito:
dónde se cumple en el código y qué prueba lo comprueba.

## Requisitos funcionales

| ID | Requisito | Dónde se cumple | Pruebas |
|---|---|---|---|
| RF-01 | Selección del nivel None / Patch / Minor / Major, con valor seguro por defecto. | `Core/Versioning/UpdateLevel.cs` (`SafeDefault = Patch`); ventana: `App/Ui/Controls.cs` (`LevelPicker`, Patch marcado ★); CLI: `--level`; `settings.json`: `DefaultLevel` solo admite `none` o `patch`. | `VersioningTests.Levels_parse`, `Unknown_level_falls_back_to_the_safe_default`, `SettingsAndRunsTests.Invalid_values_fall_back_to_defaults_with_a_warning` |
| RF-02 | Simulación (dry-run) antes de aplicar: qué paquetes tienen actualización en el nivel, versión actual y destino. | `DependencyUpdate` pasos "Available updates" (`composer outdated --locked`) y "Resolution" (`--no-install`); `RunReports.ChangesTable` / `AvailableTable`; ventana: botón "Revisar (simulación)", pestañas Plan y Versiones disponibles; CLI: `--dry-run`. | `DependencyUpdateTests.Dry_run_lists_current_and_target_versions_and_applies_nothing`, `ComposerTests.Reads_composer_outdated` |
| RF-03 | Patch nunca cambia el 1.º/2.º número; Minor nunca el 1.º; Major actualiza las restricciones declaradas antes de resolver. | Doble barrera: `Ranges.For` + `UpdatePlanner.RestrictedPackages` (rango temporal de cada paquete, incluidos los transitivos) y `LevelPolicy` + `UpdatePlanner.Violations` (reclasificación del lock nuevo; cualquier cambio fuera del nivel descarta la ejecución). Major: `UpdatePlanner.MajorRewrites` + `composer require --no-update` antes de `update --with-all-dependencies`. | `VersioningTests.Level_policy`, `Every_level_and_kind_has_a_decision`, `Ranges_keep_the_package_inside_the_level`; `ComposerTests.Restricted_packages_for_patch_and_minor`, `Major_rewrites_only_direct_packages_that_need_it`; `DependencyUpdateTests.Patch_changes_only_the_third_number_and_applies_it`, `Minor_never_changes_the_first_number_even_below_1_0`, `Major_raises_the_declared_constraints_and_applies_when_the_tests_pass` |
| RF-04 | Tras actualizar: consistencia lock/definición, auditoría de vulnerabilidades y suite de pruebas. | Pasos "Consistency of composer.json and composer.lock" (`composer validate`, installed.json = lock, `check-platform-reqs`), "Security audit" (`composer audit`, umbral `AuditFailOn`), "Tests" (script `test`, Pest, PHPUnit, Codeception o comando dado). | `DependencyUpdateTests.Stale_lock_stops_before_resolving`, `A_critical_advisory_fails_the_build_and_discards_the_update`, `Advisory_below_the_threshold_only_warns`, `Missing_test_suite_fails_unless_skipped_on_purpose`, `Custom_test_command_that_fails_discards_the_update`; `ComposerTests.Reads_composer_audit_with_and_without_advisories`, `Test_command_detection` |
| RF-05 | Ante conflicto, fallo crítico de auditoría o fallo de pruebas: el build falla y se descartan los cambios en los archivos de dependencias. | Todo se resuelve, instala y prueba en una copia aislada (`Workspace`); el proyecto solo recibe composer.json/composer.lock al final. Bloque `finally` de `DependencyUpdate.Run`: si la ejecución no terminó bien, compara los bytes con el respaldo y los restaura. Si falla el `composer install` final en el proyecto, se restauran. Código de salida 1 en la CLI. | `DependencyUpdateTests.Major_that_breaks_a_test_is_discarded_and_the_project_is_untouched`, `Operator_who_does_not_confirm_cancels_without_changes`, `Test_suite_over_its_time_limit_is_stopped` |
| RF-06 | Si hubo actualizaciones: artefacto/reporte o commit/PR con paquetes, nivel y quién o qué proceso lo disparó. | `Runs/RUN_*`: `report.html`, `report.md`, `summary.json` (paquetes antes/después, nivel, `Initiator`: usuario o actor del pipeline y disparador). `GitPublisher`: commit en la rama actual o nueva con trailers `PHPatcher-Level`, `PHPatcher-Triggered-By`, `PHPatcher-Run`; push y pull request (`gh`). En GitHub Actions, el reporte va al resumen del job y la plantilla sube el registro como artefacto. | `DependencyUpdateTests.Git_commit_on_a_new_branch_records_level_and_initiator`; `SettingsAndRunsTests.Initiator_*`, `Run_records_round_trip_as_json_with_readable_enums`; `CliTests.Github_step_summary_gets_the_markdown_report` |

## Requisitos no funcionales

| ID | Requisito | Dónde se cumple | Pruebas |
|---|---|---|---|
| RNF-01 | Ejecuciones programadas: por defecto Patch (o None), nunca Minor ni Major. | `UpdateLevels.RefuseForScheduled`, aplicado en `DependencyUpdate` y en `phpatcher-cli php update`. Programada = `--scheduled` o disparador `schedule` de GitHub Actions / GitLab CI / Azure Pipelines (`Initiator.Detect`). `DefaultLevel` solo admite none/patch. Plantillas: GitHub Actions (el cron siempre usa patch) y tarea programada de Windows. | `VersioningTests.Scheduled_runs_are_limited_to_patch`, `DependencyUpdateTests.Scheduled_run_above_patch_is_refused`, `CliTests.Scheduled_major_is_refused` |
| RNF-02 | Entorno limpio o contenerizado (sin caché corrupta). | Copia aislada del proyecto sin `vendor`; caché de Composer nueva y vacía por ejecución (`COMPOSER_CACHE_DIR`), activada por defecto; opción Docker (`composer:2`). La copia se borra al final. | Todas las pruebas de integración usan la copia y la caché limpia; `Repository_outside_the_project_is_resolved_from_a_copy_at_the_same_depth` |
| RNF-03 | Tiempos límite para no bloquear el pipeline. | `ProcessRunner` (mata el árbol de procesos al vencer): `ResolveTimeoutMinutes` (15) para cada comando de Composer, `TestTimeoutMinutes` (30) para las pruebas, límites fijos para descargas y verificaciones. | `DependencyUpdateTests.Test_suite_over_its_time_limit_is_stopped` |
| RNF-04 | Logs legibles y resumidos. | `OperationLog`: un encabezado por paso, `[OK]` / `[WARN]` / `[ERROR]`, tablas de cambios y solo las últimas líneas de un comando que falla (la salida completa queda en `commands/`). En GitHub Actions, grupos plegables y `::error::`. Resumen final de una pantalla. | Revisado en las pruebas de integración (log de cada ejecución en la carpeta temporal) |
| RNF-05 | Detectar todas las instalaciones de PHP para actualizar solo las elegidas; respaldo opcional (por defecto sí) o eliminación definitiva por ciberseguridad. | `PhpLocations` + `PhpScanner` (PATH, carpetas habituales, XAMPP, WampServer, Laragon, MAMP, Scoop, Chocolatey, Herd, IIS FastCGI, IIS Express, registro); `PhpUpdater.Update` / `Remove` con `BackupPolicy.Backup` (zip verificado, por defecto) o `NoBackup` (borrado definitivo; lo que está en uso se borra al reiniciar). Ventana: lista con casillas y opciones de respaldo; CLI: `php list/update/remove`, `--no-backup`. | `PhpTests.*`, `PhpUpdaterTests.*` (respaldo, sin respaldo, reversión si el nuevo PHP no arranca, procesos en uso, eliminación) |

## Definition of Done

| Criterio | Cómo se cumple |
|---|---|
| Seleccionar el nivel visualmente o por parámetro. | Mosaicos de nivel en la ventana (Dependencias e Instalaciones de PHP); `--level` en la CLI; `inputs.level` en la plantilla de GitHub Actions. |
| Patch nunca sube minor ni major. | Rango temporal por paquete + reclasificación del lock (`Level policy`); prueba de integración Patch y prueba de política para todas las combinaciones. |
| Minor nunca sube major. | Igual, con `<(X+1).0.0`; prueba de integración Minor (también por debajo de 1.0). |
| Una prueba unitaria que falla detiene el build y no se guarda nada. | Prueba de integración Major con una prueba rota: estado FALLÓ, código 1, composer.json y composer.lock idénticos byte a byte. |
| Registro claro de los cambios de versión en cada ejecución. | `report.html` / `report.md` / `summary.json` en `Runs/`, historial en la ventana, trailers del commit y resumen del job. |

## Pendiente / límites conocidos

- La ventana y la actualización de carpetas de PHP en Windows (IIS, Apache, Program Files, archivos en uso) se
  probaron con dobles de prueba y en Linux; falta la validación en un Windows real antes de usarlo en producción.
- Los ejecutables no están firmados (SmartScreen avisa la primera vez).
- La actualización de PHP en Linux/macOS no reemplaza archivos: allí se indica usar el gestor de paquetes.
