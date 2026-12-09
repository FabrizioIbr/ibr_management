# Operación de `Vacations:BukLedger:Enabled`

Este documento describe el efecto exacto de habilitar el consumo Buk → Ledger V2. No autoriza
cambios en producción: el flag permanece apagado hasta completar las condiciones de la sección final.

## Opciones

| Clave | Efecto |
|---|---|
| `Vacations:BukLedger:Enabled` | Habilita el procesamiento automático de solicitudes Buk en el Ledger V2. |
| `Vacations:BukLedger:DryRun` | `true` (predeterminado) evalúa y reporta sin escribir. |
| `Vacations:BukLedger:MaxRequests` | Límite de solicitudes evaluadas por corrida (predeterminado 250). |
| `Vacations:BukLedger:OpeningRunId` | Corrida de apertura cuyos goces no se republican si Buk no cambió los días. |

Con `Enabled=false` el servicio devuelve `Enabled=false` y no evalúa solicitudes. Con
`Enabled=true` se ejecuta dentro de `VacationSyncService` (y del job de integración) después de la
evidencia y de los motores de truncas/cierre.

## Operaciones que comienzan a contabilizarse

Con `Enabled=true` y `DryRun=false`:

- **Solicitudes aprobadas con días efectivos** (`StartDate <= hoy` y días ejecutados): se registra
  un movimiento `Goce` negativo con asignaciones FIFO por bolsa/período. Si ya existía un goce
  vigente, se revierte y se republica en una transacción (trazabilidad por `ReversalOfMovementId`).
- **Solicitudes aprobadas futuras**: se registran como reserva (`Reserved`) sin goce efectivo.
- **Solicitudes que dejan de estar aprobadas/anuladas**: se revierte el goce vigente, liberando el
  consumo correspondiente. Rechazadas no consumen.
- **Solicitudes con asignación manual válida de Remuneraciones**: se conservan; la sincronización
  no las reemplaza por FIFO si los días efectivos no cambiaron.
- **Truncas actuales C3**: se registran por diferencia. Este comportamiento depende de la ruta de
  sincronización y no del flag BukLedger.

No se escriben saldos C4 directamente: todo pasa por movimientos, asignaciones y la proyección
oficial.

## Casos que quedan en revisión (no se contabilizan automáticamente)

- Identidad/vínculo o período no resoluble.
- Incidencia concreta: movimiento vigente en `Revision` (las revisiones heredadas por confianza
  `Baja` de la apertura ya no bloquean).
- Solicitud que cruza el corte de apertura.
- `CalendarDays` distinto del rango inclusivo, solapamiento o falta real de saldo sin adelanto
  permitido.
- Solicitud marcada para auditoría o con mapeo temporal.
- Propuesta FIFO en revisión.

## Condiciones previas para habilitar

1. Dry-run productivo revisado y sin diferencias inexplicadas en la cohorte.
2. `OpeningRunId` configurado si aplica, para no republicar goces ya incluidos en la apertura.
3. Confirmar que `Vacations:BukLedger:DryRun=false` es la decisión buscada; el valor predeterminado
   es solo evaluación.
4. Validar la proyección C4 y las asignaciones de una muestra antes de ampliar la corrida.
5. Ventana de operación y respaldo/rollback definidos con el responsable de Remuneraciones.
6. Pruebas SQL Server certificadas en una base aislada.

## Rollback

Volver `Enabled=false` detiene nuevas publicaciones de solicitudes, pero no borra movimientos ya
registrados. La corrección de datos debe hacerse con reversos o regularizaciones autorizadas, nunca
con actualización directa de C4.
