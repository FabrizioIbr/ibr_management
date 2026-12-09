# Certificación diferida del staging de apertura histórica

Las pruebas `VacationOpeningStagingWriterAzureTests.Escritor_Temp_Azure_valida_fixtures_concurrencia_idempotencia_conflicto_y_rollback` y `VacationOpeningStagingWriterAzureTests.Escritor_Temp_transiciona_846_a_847_y_persiste_ac_vn_y_suspense_una_vez` quedan diferidas hasta que se programe una reconstrucción o promoción histórica de apertura.

Ambas prueban el staging temporal de una corrida histórica: serialización/idempotencia, conflictos de identidad, rollback y transición de fixtures 846→847 con asientos de apertura. No prueban el procesamiento diario de solicitudes Buk ni la reserva/goce del Ledger V2.

El código diario de `VacationSyncService` publica solicitudes con `BukVacationLedgerPostingService` y persiste truncas/cierres. `IVacationOpeningStagingWriter` solo tiene implementación y registro DI; no tiene consumidor en ese flujo. Por eso, la indisponibilidad de `IBR_OPENING_AZURE_TEST_CONNECTION` no bloquea la certificación del despliegue diario de Ledger V2.

Antes de ejecutar una nueva apertura histórica, estas dos pruebas deberán correrse contra una base Azure SQL aislada con el esquema de staging requerido. La certificación diferida no autoriza reconstruir ni promover una apertura histórica ni alterar el ledger oficial.
