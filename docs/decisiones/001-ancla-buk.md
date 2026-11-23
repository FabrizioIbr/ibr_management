# Decisión: ancla de Buk por `Portals.Code`

Los portales se anclan por `Portals.Code` (`control-vacaciones`, `remuneraciones`, `gestion-maestros`),
no por rutas. Fallback: `portal-{id}`. Motivo: las rutas cambian; el código es estable y único.
Script: `db/migrations/` (bloque 3A).
